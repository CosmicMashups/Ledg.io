-- S4: drafts (create, edit), preflight, correction, maker-checker, external references.
-- Rules and tests: docs/delivery/S4_RULE_MATRIX.md.

-- The hash input changes below; existing posted journals would stop verifying. No deployment has posted data yet.
DO $$ BEGIN
  IF EXISTS (SELECT 1 FROM gl.journal WHERE status = 'posted') THEN
    RAISE EXCEPTION 'posted journals exist: 0014 changes the hash format and needs a re-chaining plan';
  END IF;
END $$;

ALTER TABLE gl.legal_entity ADD COLUMN maker_checker boolean NOT NULL DEFAULT false;
GRANT UPDATE (maker_checker) ON gl.legal_entity TO ledg_app;

ALTER TABLE gl.journal
  ADD COLUMN created_by text,
  ADD COLUMN edited_by text[] NOT NULL DEFAULT '{}',
  ADD COLUMN version int NOT NULL DEFAULT 1,
  ADD COLUMN corrects_journal_id uuid REFERENCES gl.journal (id);

-- "Relates to" an outside record. Never affects duplicate control (that is the source key). The label stays readable offline.
CREATE TABLE gl.journal_reference (
  legal_entity_id uuid NOT NULL,
  journal_id uuid NOT NULL,
  system text NOT NULL CHECK (btrim(system) <> ''),
  external_id text NOT NULL CHECK (btrim(external_id) <> ''),
  label text NOT NULL CHECK (btrim(label) <> ''),
  PRIMARY KEY (journal_id, system, external_id),
  FOREIGN KEY (legal_entity_id, journal_id) REFERENCES gl.journal (legal_entity_id, id)
);
GRANT SELECT ON gl.journal_reference TO ledg_app;
CREATE TRIGGER reference_immutable BEFORE INSERT OR UPDATE OR DELETE ON gl.journal_reference
  FOR EACH ROW EXECUTE FUNCTION gl.trg_block_posted_line();
CREATE TRIGGER reference_no_truncate BEFORE TRUNCATE ON gl.journal_reference
  FOR EACH STATEMENT EXECUTE FUNCTION gl.trg_block_truncate();

-- Who made a journal comes from the transaction's actor, never from the caller.
CREATE FUNCTION gl.trg_journal_authorship() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  NEW.created_by := nullif(current_setting('ledg.actor', true), '');
  NEW.edited_by := '{}';
  NEW.version := 1;
  IF NEW.corrects_journal_id IS NOT NULL
     AND current_user <> (SELECT pg_get_userbyid(proowner) FROM pg_proc WHERE oid = 'gl.reverse_journal(uuid,date)'::regprocedure) THEN
    RAISE EXCEPTION 'corrections are created only by gl.correct_journal' USING ERRCODE = 'P0004';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER journal_authorship BEFORE INSERT ON gl.journal FOR EACH ROW EXECUTE FUNCTION gl.trg_journal_authorship();

-- Maker-checker. Fails closed when the actor or author is unknown. Reversals are exempt: they add no new content.
CREATE FUNCTION gl.trg_maker_checker() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE actor text := nullif(current_setting('ledg.actor', true), '');
BEGIN
  IF OLD.status = 'draft' AND NEW.status = 'posted' AND NEW.reverses_journal_id IS NULL
     AND (SELECT maker_checker FROM gl.legal_entity WHERE id = NEW.legal_entity_id)
     AND (actor IS NULL OR OLD.created_by IS NULL OR actor = OLD.created_by OR actor = ANY (OLD.edited_by)) THEN
    RAISE EXCEPTION 'a journal must be posted by someone who did not prepare it' USING ERRCODE = 'P0009';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER journal_maker_checker BEFORE UPDATE OF status ON gl.journal FOR EACH ROW EXECUTE FUNCTION gl.trg_maker_checker();

-- The hash also covers authorship, the correction link and the references.
CREATE OR REPLACE FUNCTION gl.journal_hash(j gl.journal, p_prev bytea) RETURNS bytea
LANGUAGE plpgsql STABLE AS $$
DECLARE body text; lines text; refs text;
BEGIN
  body := jsonb_build_array(j.id, j.legal_entity_id, j.ledger_id, j.period_id, j.series, j.journal_number,
            j.accounting_date, j.description, j.source_type, j.source_system, j.source_id, j.event_type,
            j.reverses_journal_id, (extract(epoch from j.posted_at) * 1000000)::bigint,
            j.created_by, j.edited_by, j.corrects_journal_id)::text;
  SELECT jsonb_agg(jsonb_build_array(line_no, account_id, txn_currency, txn_debit, txn_credit, rate, func_debit, func_credit, is_rounding) ORDER BY line_no)::text
    INTO lines FROM gl.journal_line WHERE journal_id = j.id;
  SELECT jsonb_agg(jsonb_build_array(system, external_id, label) ORDER BY system, external_id)::text
    INTO refs FROM gl.journal_reference WHERE journal_id = j.id;
  RETURN sha256(convert_to(encode(coalesce(p_prev, '\x00'::bytea), 'hex') || '#' || body || '#' || coalesce(lines, '') || '#' || coalesce(refs, ''), 'UTF8'));
END $$;

-- Unbalanced gets its own error code.
CREATE OR REPLACE FUNCTION gl.trg_check_balance() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE d numeric; c numeric; n int; bad record;
BEGIN
  IF NEW.status <> 'posted' THEN RETURN NULL; END IF;
  SELECT COALESCE(sum(func_debit),0), COALESCE(sum(func_credit),0), count(*) INTO d, c, n
    FROM gl.journal_line WHERE journal_id = NEW.id;
  IF n < 2 THEN RAISE EXCEPTION 'journal % needs at least 2 lines', NEW.id USING ERRCODE = 'P0010'; END IF;
  IF d <> c THEN RAISE EXCEPTION 'journal % unbalanced in functional currency: debit % credit %', NEW.id, d, c USING ERRCODE = 'P0010'; END IF;
  IF NEW.source_type <> 'fx_revaluation' THEN
    SELECT txn_currency, sum(txn_debit) AS td, sum(txn_credit) AS tc INTO bad
      FROM gl.journal_line WHERE journal_id = NEW.id AND NOT is_rounding
      GROUP BY txn_currency HAVING sum(txn_debit) <> sum(txn_credit) LIMIT 1;
    IF FOUND THEN
      RAISE EXCEPTION 'journal % unbalanced in %: debit % credit %', NEW.id, bad.txn_currency, bad.td, bad.tc USING ERRCODE = 'P0010';
    END IF;
  END IF;
  RETURN NULL;
END $$;

-- Create (p_journal null) or replace a draft: one path, audited with its full content as the last step, so the
-- audit chain lock is never held while waiting for another lock.
CREATE FUNCTION gl.save_draft(p_journal uuid, p_entity uuid, p_version int, p_date date, p_description text,
  p_source_system text, p_source_id text, p_event_type text, p_lines jsonb, p_refs jsonb) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE j gl.journal; per gl.accounting_period; jid uuid := coalesce(p_journal, gen_random_uuid()); fc char(3);
BEGIN
  IF p_journal IS NOT NULL THEN
    SELECT * INTO j FROM gl.journal WHERE id = p_journal AND legal_entity_id = p_entity FOR UPDATE;
    IF j.status IS DISTINCT FROM 'draft' THEN RAISE EXCEPTION 'only a draft can be edited' USING ERRCODE = 'P0001'; END IF;
    IF j.version IS DISTINCT FROM p_version THEN
      RAISE EXCEPTION 'the draft changed (it is at version %): read it again', j.version USING ERRCODE = 'P0011';
    END IF;
  END IF;
  SELECT p.* INTO per FROM gl.accounting_period p JOIN gl.ledger l ON l.id = p.ledger_id
    WHERE p.legal_entity_id = p_entity AND l.is_leading AND p_date BETWEEN p.start_date AND p.end_date FOR SHARE OF p;
  IF NOT FOUND THEN RAISE EXCEPTION 'no accounting period contains %', p_date USING ERRCODE = 'P0012'; END IF;
  IF per.status <> 'open' THEN RAISE EXCEPTION 'the period containing % is %', p_date, per.status USING ERRCODE = 'P0002'; END IF;
  SELECT functional_currency INTO fc FROM gl.legal_entity WHERE id = p_entity;

  IF p_journal IS NULL THEN
    INSERT INTO gl.journal (id, legal_entity_id, ledger_id, period_id, accounting_date, description, source_type, source_system, source_id, event_type)
      VALUES (jid, p_entity, per.ledger_id, per.id, p_date, p_description,
              CASE WHEN p_source_id IS NULL THEN 'manual' ELSE 'external' END, p_source_system, p_source_id, p_event_type);
  ELSE
    DELETE FROM gl.journal_line WHERE journal_id = jid;
    DELETE FROM gl.journal_reference WHERE journal_id = jid;
    UPDATE gl.journal SET period_id = per.id, accounting_date = p_date, description = p_description, version = version + 1,
           edited_by = CASE WHEN current_setting('ledg.actor', true) = ANY (edited_by) THEN edited_by
                            ELSE array_append(edited_by, nullif(current_setting('ledg.actor', true), '')) END
     WHERE id = jid;
  END IF;

  INSERT INTO gl.journal_line (legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, txn_credit, rate, func_debit, func_credit, is_rounding)
    SELECT p_entity, jid, n, (e->>'accountId')::uuid, coalesce(e->>'currency', fc), (e->>'txnDebit')::numeric, (e->>'txnCredit')::numeric,
           (e->>'rate')::numeric, (e->>'funcDebit')::numeric, (e->>'funcCredit')::numeric, (e->>'isRounding')::boolean
      FROM jsonb_array_elements(p_lines) WITH ORDINALITY AS t(e, n);
  INSERT INTO gl.journal_reference (legal_entity_id, journal_id, system, external_id, label)
    SELECT p_entity, jid, e->>'system', e->>'id', e->>'label' FROM jsonb_array_elements(p_refs) AS t(e);

  INSERT INTO gl.audit_event (action, journal_id, detail)
    VALUES (CASE WHEN p_journal IS NULL THEN 'create_draft' ELSE 'edit_draft' END, jid,
            jsonb_build_object('entity', p_entity, 'date', p_date, 'description', p_description, 'lines', p_lines, 'references', p_refs));
  RETURN jid;
END $$;

CREATE OR REPLACE FUNCTION gl.discard_draft(p_journal_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE j gl.journal;
BEGIN
  SELECT * INTO j FROM gl.journal WHERE id = p_journal_id FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'journal not found'; END IF;
  IF j.status <> 'draft' THEN RAISE EXCEPTION 'posted journal % is immutable', j.id USING ERRCODE = 'P0001'; END IF;
  DELETE FROM gl.journal_line WHERE journal_id = j.id;
  DELETE FROM gl.journal_reference WHERE journal_id = j.id;
  DELETE FROM gl.journal WHERE id = j.id;
  INSERT INTO gl.audit_event (action, journal_id, detail)
    VALUES ('discard_draft', j.id, jsonb_build_object('entity', j.legal_entity_id, 'source_system', j.source_system, 'source_id', j.source_id));
END $$;

-- Post only the version the approver reviewed.
CREATE FUNCTION gl.post_journal(p_journal_id uuid, p_version int) RETURNS bigint
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE v int;
BEGIN
  SELECT version INTO v FROM gl.journal WHERE id = p_journal_id FOR UPDATE;
  IF v IS DISTINCT FROM p_version THEN
    RAISE EXCEPTION 'the draft changed (it is at version %): read it again', v USING ERRCODE = 'P0011';
  END IF;
  RETURN gl.post_journal(p_journal_id);
END $$;

-- Reverse, then open a prefilled replacement draft, in one transaction. The source key stays with the original.
CREATE FUNCTION gl.correct_journal(p_journal_id uuid, p_date date) RETURNS TABLE (reversal_id uuid, draft_id uuid)
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE o gl.journal; r gl.journal; nid uuid := gen_random_uuid(); rid uuid;
BEGIN
  rid := gl.reverse_journal(p_journal_id, p_date);
  SELECT * INTO o FROM gl.journal WHERE id = p_journal_id;
  SELECT * INTO r FROM gl.journal WHERE id = rid;
  INSERT INTO gl.journal (id, legal_entity_id, ledger_id, period_id, series, accounting_date, description, source_type, corrects_journal_id)
    VALUES (nid, o.legal_entity_id, o.ledger_id, r.period_id, o.series, r.accounting_date, o.description, 'manual', o.id);
  INSERT INTO gl.journal_line (legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, txn_credit, rate, func_debit, func_credit, is_rounding)
    SELECT legal_entity_id, nid, line_no, account_id, txn_currency, txn_debit, txn_credit, rate, func_debit, func_credit, is_rounding
      FROM gl.journal_line WHERE journal_id = o.id;
  INSERT INTO gl.journal_reference (legal_entity_id, journal_id, system, external_id, label)
    SELECT legal_entity_id, nid, system, external_id, label FROM gl.journal_reference WHERE journal_id = o.id;
  INSERT INTO gl.audit_event (action, journal_id, detail)
    VALUES ('correct_journal', nid, jsonb_build_object('entity', o.legal_entity_id, 'corrects', o.id, 'reversal', rid));
  RETURN QUERY SELECT rid, nid;
END $$;

-- Every reason this draft would be refused by gl.post_journal, as the current actor. Reads only.
-- Mirrors the posting triggers: change both together.
CREATE FUNCTION gl.preflight_journal(p_journal_id uuid) RETURNS TABLE (code text, message text)
LANGUAGE sql STABLE SET search_path = gl, pg_catalog AS $$
  WITH j AS (SELECT * FROM gl.journal WHERE id = p_journal_id AND status = 'draft'),
       l AS (SELECT l.* FROM gl.journal_line l JOIN j ON j.id = l.journal_id),
       e AS (SELECT e.* FROM gl.legal_entity e JOIN j ON j.legal_entity_id = e.id)
  SELECT 'too_few_lines', 'A journal needs at least 2 lines.' FROM j WHERE (SELECT count(*) FROM l) < 2
  UNION ALL
  SELECT 'unbalanced', format('Debits %s do not equal credits %s.', sum(func_debit), sum(func_credit))
    FROM l HAVING sum(func_debit) <> sum(func_credit)
  UNION ALL
  SELECT 'currency_unbalanced', format('%s debits %s do not equal credits %s.', txn_currency, sum(txn_debit), sum(txn_credit))
    FROM l WHERE NOT is_rounding GROUP BY txn_currency HAVING sum(txn_debit) <> sum(txn_credit)
  UNION ALL
  SELECT 'rounding_tolerance', 'Rounding lines exceed the tolerance.' FROM l WHERE is_rounding HAVING sum(func_debit + func_credit) > 1.00
  UNION ALL
  SELECT 'functional_rate', format('Line %s is in the functional currency, so its rate must be 1.', l.line_no)
    FROM l, e WHERE NOT l.is_rounding AND l.txn_currency = e.functional_currency AND l.rate <> 1
  UNION ALL
  SELECT 'period_not_open', format('The period is %s.', p.status) FROM gl.accounting_period p JOIN j ON j.period_id = p.id WHERE p.status <> 'open'
  UNION ALL
  SELECT 'date_outside_period', 'The accounting date is outside the period.' FROM gl.accounting_period p JOIN j ON j.period_id = p.id
   WHERE j.accounting_date NOT BETWEEN p.start_date AND p.end_date
  UNION ALL
  SELECT 'inactive_account', format('Account %s is inactive.', a.code) FROM gl.account a WHERE a.id IN (SELECT account_id FROM l) AND NOT a.is_active
  UNION ALL
  SELECT 'parent_account', format('Account %s has child accounts.', a.code) FROM gl.account a
   WHERE a.id IN (SELECT account_id FROM l) AND EXISTS (SELECT 1 FROM gl.account c WHERE c.parent_id = a.id)
  UNION ALL
  SELECT 'maker_checker', 'Someone who did not prepare this journal must post it.' FROM j, e
   WHERE e.maker_checker AND (nullif(current_setting('ledg.actor', true), '') IS NULL OR j.created_by IS NULL
         OR current_setting('ledg.actor', true) = j.created_by OR current_setting('ledg.actor', true) = ANY (j.edited_by))
$$;

REVOKE EXECUTE ON FUNCTION gl.trg_journal_authorship(), gl.trg_maker_checker(),
  gl.save_draft(uuid,uuid,int,date,text,text,text,text,jsonb,jsonb), gl.post_journal(uuid,int),
  gl.correct_journal(uuid,date), gl.preflight_journal(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION gl.save_draft(uuid,uuid,int,date,text,text,text,text,jsonb,jsonb), gl.post_journal(uuid,int),
  gl.correct_journal(uuid,date), gl.preflight_journal(uuid) TO ledg_app;

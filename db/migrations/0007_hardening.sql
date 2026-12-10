-- Closes weaknesses found by code review. Tolerances are PLACEHOLDER pending CPA approval.

-- The hash input changes below; existing posted journals would stop verifying. No deployment has posted data yet.
DO $$ BEGIN
  IF EXISTS (SELECT 1 FROM gl.journal WHERE status = 'posted') THEN
    RAISE EXCEPTION 'posted journals exist: 0007 changes the hash format and needs a re-chaining plan';
  END IF;
END $$;

-- 1. Periods of one ledger cannot overlap.
CREATE EXTENSION IF NOT EXISTS btree_gist;
ALTER TABLE gl.accounting_period ADD CONSTRAINT ex_period_no_overlap
  EXCLUDE USING gist (ledger_id WITH =, daterange(start_date, end_date, '[]') WITH &&);

-- 2. Rounding lines carry no transaction amount; revaluation is not available until the feature exists.
ALTER TABLE gl.journal_line ADD CONSTRAINT chk_rounding_no_txn CHECK (NOT is_rounding OR (txn_debit = 0 AND txn_credit = 0));
ALTER TABLE gl.journal ADD CONSTRAINT chk_no_fx_revaluation CHECK (source_type <> 'fx_revaluation');

-- Rounding must also be immaterial (PLACEHOLDER: 1.00 functional currency per journal).
CREATE FUNCTION gl.trg_check_rounding() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.status = 'posted' AND (SELECT COALESCE(sum(func_debit + func_credit), 0) FROM gl.journal_line
                                 WHERE journal_id = NEW.id AND is_rounding) > 1.00 THEN
    RAISE EXCEPTION 'journal %: rounding lines exceed tolerance', NEW.id;
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER journal_rounding AFTER UPDATE OF status ON gl.journal
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION gl.trg_check_rounding();

-- 3. Only gl.reverse_journal (running as its owner) may create reversals.
CREATE OR REPLACE FUNCTION gl.trg_journal_insert_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.status <> 'draft' OR NEW.journal_number IS NOT NULL OR NEW.posted_at IS NOT NULL
     OR NEW.chain_seq IS NOT NULL OR NEW.prev_hash IS NOT NULL OR NEW.row_hash IS NOT NULL THEN
    RAISE EXCEPTION 'journals must be inserted as plain drafts; posting columns are set only by gl.post_journal' USING ERRCODE = 'P0004';
  END IF;
  IF (NEW.reverses_journal_id IS NOT NULL OR NEW.source_type = 'reversal')
     AND current_user <> (SELECT pg_get_userbyid(proowner) FROM pg_proc WHERE oid = 'gl.reverse_journal(uuid,date)'::regprocedure) THEN
    RAISE EXCEPTION 'reversals are created only by gl.reverse_journal' USING ERRCODE = 'P0004';
  END IF;
  RETURN NEW;
END $$;

-- 4. Audit rows: actor (set by the API with SET LOCAL ledg.actor) and no changes.
ALTER TABLE gl.audit_event ADD COLUMN actor text;
ALTER TABLE gl.audit_event ALTER COLUMN actor SET DEFAULT nullif(current_setting('ledg.actor', true), '');
CREATE FUNCTION gl.trg_block_audit_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RAISE EXCEPTION 'audit events are append-only' USING ERRCODE = 'P0001'; END $$;
CREATE TRIGGER audit_append_only BEFORE UPDATE OR DELETE ON gl.audit_event
  FOR EACH ROW EXECUTE FUNCTION gl.trg_block_audit_change();
CREATE TRIGGER audit_no_truncate BEFORE TRUNCATE ON gl.audit_event
  FOR EACH STATEMENT EXECUTE FUNCTION gl.trg_block_audit_change();

-- 5. Hash covers the description; jsonb arrays make field boundaries unambiguous.
CREATE OR REPLACE FUNCTION gl.journal_hash(j gl.journal, p_prev bytea) RETURNS bytea
LANGUAGE plpgsql STABLE AS $$
DECLARE body text; lines text;
BEGIN
  body := jsonb_build_array(j.id, j.legal_entity_id, j.ledger_id, j.period_id, j.series, j.journal_number,
            j.accounting_date, j.description, j.source_type, j.source_system, j.source_id, j.event_type,
            j.reverses_journal_id, (extract(epoch from j.posted_at) * 1000000)::bigint)::text;
  SELECT jsonb_agg(jsonb_build_array(line_no, account_id, txn_currency, txn_debit, txn_credit, rate, func_debit, func_credit, is_rounding) ORDER BY line_no)::text
    INTO lines FROM gl.journal_line WHERE journal_id = j.id;
  RETURN sha256(convert_to(encode(coalesce(p_prev, '\x00'::bytea), 'hex') || '#' || body || '#' || coalesce(lines, ''), 'UTF8'));
END $$;

-- 6. Inactive accounts cannot receive new postings (reversals of earlier postings still can).
CREATE FUNCTION gl.trg_check_active_accounts() RETURNS trigger LANGUAGE plpgsql SET search_path = gl, pg_catalog AS $$
BEGIN
  IF OLD.status = 'draft' AND NEW.status = 'posted' AND NEW.reverses_journal_id IS NULL
     AND EXISTS (SELECT 1 FROM gl.journal_line l JOIN gl.account a ON a.id = l.account_id
                  WHERE l.journal_id = NEW.id AND NOT a.is_active) THEN
    RAISE EXCEPTION 'journal % uses an inactive account', NEW.id USING ERRCODE = 'P0007';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER journal_active_accounts BEFORE UPDATE OF status ON gl.journal
  FOR EACH ROW EXECUTE FUNCTION gl.trg_check_active_accounts();

-- 7. Discarding a draft (editing a draft = discard and insert again).
CREATE FUNCTION gl.discard_draft(p_journal_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE j gl.journal;
BEGIN
  SELECT * INTO j FROM gl.journal WHERE id = p_journal_id FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'journal not found'; END IF;
  IF j.status <> 'draft' THEN RAISE EXCEPTION 'posted journal % is immutable', j.id USING ERRCODE = 'P0001'; END IF;
  DELETE FROM gl.journal_line WHERE journal_id = j.id;
  DELETE FROM gl.journal WHERE id = j.id;
  INSERT INTO gl.audit_event (action, journal_id, detail)
    VALUES ('discard_draft', j.id, jsonb_build_object('entity', j.legal_entity_id, 'source_system', j.source_system, 'source_id', j.source_id));
END $$;
REVOKE EXECUTE ON FUNCTION gl.discard_draft(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION gl.discard_draft(uuid) TO ledg_app;

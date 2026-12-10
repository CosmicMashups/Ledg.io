-- Second code review.

-- 1. Drafts only in open periods. FOR SHARE makes close_period wait for an in-flight draft, so it cannot be orphaned.
--    SECURITY DEFINER because row locks need a privilege the application role deliberately lacks.
CREATE FUNCTION gl.trg_journal_period_open() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE st text;
BEGIN
  SELECT status INTO st FROM gl.accounting_period WHERE id = NEW.period_id FOR SHARE;
  IF st IS DISTINCT FROM 'open' THEN RAISE EXCEPTION 'period % is not open', NEW.period_id USING ERRCODE = 'P0002'; END IF;
  RETURN NEW;
END $$;
REVOKE EXECUTE ON FUNCTION gl.trg_journal_period_open() FROM PUBLIC;
CREATE TRIGGER journal_period_open BEFORE INSERT ON gl.journal FOR EACH ROW EXECUTE FUNCTION gl.trg_journal_period_open();

-- 2. A reversal cannot precede its original; closing an unknown period is an error (and writes no audit row).
CREATE OR REPLACE FUNCTION gl.reverse_journal(p_journal_id uuid, p_date date) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE o gl.journal; per gl.accounting_period; nid uuid := gen_random_uuid(); d date := p_date;
BEGIN
  SELECT * INTO o FROM gl.journal WHERE id = p_journal_id;
  IF o.status IS DISTINCT FROM 'posted' THEN RAISE EXCEPTION 'only posted journals can be reversed'; END IF;
  IF d < o.accounting_date THEN RAISE EXCEPTION 'reversal date % is before the original date %', d, o.accounting_date; END IF;
  SELECT * INTO per FROM gl.accounting_period
    WHERE legal_entity_id = o.legal_entity_id AND ledger_id = o.ledger_id AND d BETWEEN start_date AND end_date;
  IF NOT FOUND OR per.status <> 'open' THEN
    SELECT * INTO per FROM gl.accounting_period
      WHERE legal_entity_id = o.legal_entity_id AND ledger_id = o.ledger_id
        AND status = 'open' AND start_date >= d ORDER BY start_date LIMIT 1;
    IF NOT FOUND THEN RAISE EXCEPTION 'no open period for reversal'; END IF;
    d := per.start_date;
  END IF;
  INSERT INTO gl.journal (id, legal_entity_id, ledger_id, period_id, series, accounting_date, description, source_type, reverses_journal_id)
    VALUES (nid, o.legal_entity_id, o.ledger_id, per.id, o.series, d, 'Reversal of ' || o.id, 'reversal', o.id);
  INSERT INTO gl.journal_line (legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, txn_credit, rate, func_debit, func_credit, is_rounding)
    SELECT legal_entity_id, nid, line_no, account_id, txn_currency, txn_credit, txn_debit, rate, func_credit, func_debit, is_rounding
    FROM gl.journal_line WHERE journal_id = o.id;
  PERFORM gl.post_journal(nid);
  RETURN nid;
END $$;

CREATE OR REPLACE FUNCTION gl.close_period(p_period_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE per gl.accounting_period;
BEGIN
  SELECT * INTO per FROM gl.accounting_period WHERE id = p_period_id FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'period % not found', p_period_id; END IF;
  IF per.status = 'closed' THEN RETURN; END IF;
  IF EXISTS (SELECT 1 FROM gl.journal WHERE period_id = p_period_id AND status = 'draft') THEN
    RAISE EXCEPTION 'draft journals exist in period' USING ERRCODE = 'P0003';
  END IF;
  UPDATE gl.accounting_period SET status = 'closed', closed_at = clock_timestamp() WHERE id = p_period_id;
  INSERT INTO gl.audit_event (action, detail) VALUES ('close_period', jsonb_build_object('period', p_period_id));
END $$;

-- 3. Currency codes are upper case; an amount already in the functional currency is not translated.
ALTER TABLE gl.legal_entity ADD CONSTRAINT chk_functional_currency_code CHECK (functional_currency ~ '^[A-Z]{3}$');
ALTER TABLE gl.journal_line ADD CONSTRAINT chk_txn_currency_code CHECK (txn_currency ~ '^[A-Z]{3}$');

CREATE FUNCTION gl.trg_check_functional_rate() RETURNS trigger LANGUAGE plpgsql SET search_path = gl, pg_catalog AS $$
BEGIN
  IF NEW.status = 'posted' AND EXISTS (
       SELECT 1 FROM gl.journal_line l JOIN gl.legal_entity e ON e.id = l.legal_entity_id
        WHERE l.journal_id = NEW.id AND NOT l.is_rounding AND l.txn_currency = e.functional_currency AND l.rate <> 1) THEN
    RAISE EXCEPTION 'journal %: a line in the functional currency must have rate 1', NEW.id;
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER journal_functional_rate AFTER UPDATE OF status ON gl.journal
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION gl.trg_check_functional_rate();

-- 4. verify_chain skipped posted rows that have no chain position; report them.
ALTER FUNCTION gl.verify_chain(uuid, bigint, bytea) RENAME TO verify_chain_links;
CREATE FUNCTION gl.verify_chain(p_ledger uuid, p_expected_seq bigint DEFAULT NULL, p_expected_hash bytea DEFAULT NULL) RETURNS text
LANGUAGE sql STABLE SET search_path = gl, pg_catalog AS $$
  SELECT coalesce(
    (SELECT format('UNCHAINED posted journal %s', id) FROM gl.journal
      WHERE ledger_id = p_ledger AND status = 'posted' AND chain_seq IS NULL LIMIT 1),
    gl.verify_chain_links(p_ledger, p_expected_seq, p_expected_hash))
$$;
REVOKE EXECUTE ON FUNCTION gl.verify_chain(uuid, bigint, bytea) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION gl.verify_chain(uuid, bigint, bytea) TO ledg_app;

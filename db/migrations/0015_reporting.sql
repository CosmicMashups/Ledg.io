-- S5: reports. Rules and tests: docs/delivery/S5_RULE_MATRIX.md.

-- A line carries its journal's chain sequence once posted: NULL = draft, otherwise the report's as-of cut.
ALTER TABLE gl.journal_line ADD COLUMN chain_seq bigint;

ALTER TABLE gl.journal_line DISABLE TRIGGER line_immutable;
UPDATE gl.journal_line l SET chain_seq = j.chain_seq FROM gl.journal j WHERE j.id = l.journal_id AND j.chain_seq IS NOT NULL;
ALTER TABLE gl.journal_line ENABLE TRIGGER line_immutable;

CREATE OR REPLACE FUNCTION gl.trg_line_fill() RETURNS trigger LANGUAGE plpgsql SET search_path = gl, pg_catalog AS $$
DECLARE j gl.journal;
BEGIN
  SELECT * INTO j FROM gl.journal WHERE id = NEW.journal_id AND legal_entity_id = NEW.legal_entity_id;
  IF NOT FOUND THEN RAISE EXCEPTION 'journal % not found for entity', NEW.journal_id USING ERRCODE = '23503'; END IF;
  IF (NEW.ledger_id IS NOT NULL AND NEW.ledger_id <> j.ledger_id)
     OR (NEW.accounting_date IS NOT NULL AND NEW.accounting_date <> j.accounting_date) THEN
    RAISE EXCEPTION 'line ledger/date must equal its journal''s' USING ERRCODE = 'P0005';
  END IF;
  NEW.ledger_id := j.ledger_id; NEW.accounting_date := j.accounting_date;
  NEW.chain_seq := NULL;   -- only posting sets it: a caller-supplied value would put a draft into reports
  RETURN NEW;
END $$;

DROP INDEX gl.idx_line_report;
CREATE INDEX idx_line_report ON gl.journal_line (legal_entity_id, ledger_id, account_id, accounting_date)
  INCLUDE (func_debit, func_credit, chain_seq) WHERE chain_seq IS NOT NULL;
CREATE INDEX idx_line_journal_date ON gl.journal_line (legal_entity_id, ledger_id, accounting_date, chain_seq) WHERE chain_seq IS NOT NULL;

CREATE OR REPLACE FUNCTION gl.post_journal(p_journal_id uuid) RETURNS bigint
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE j gl.journal; per gl.accounting_period; num bigint; ch gl.ledger_chain; ts timestamptz; h bytea;
BEGIN
  SELECT * INTO j FROM gl.journal WHERE id = p_journal_id FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'journal not found'; END IF;
  IF j.status = 'posted' THEN RETURN j.journal_number; END IF;
  SELECT * INTO per FROM gl.accounting_period WHERE id = j.period_id FOR SHARE;
  IF per.status <> 'open' THEN RAISE EXCEPTION 'period % is %', per.id, per.status USING ERRCODE = 'P0002'; END IF;
  IF j.accounting_date < per.start_date OR j.accounting_date > per.end_date THEN
    RAISE EXCEPTION 'accounting date outside period';
  END IF;
  INSERT INTO gl.number_counter (legal_entity_id, ledger_id, series, fiscal_year, last_number)
    VALUES (j.legal_entity_id, j.ledger_id, j.series, per.fiscal_year, 1)
    ON CONFLICT (legal_entity_id, ledger_id, series, fiscal_year)
    DO UPDATE SET last_number = gl.number_counter.last_number + 1
    RETURNING last_number INTO num;
  -- chain head lock (lock order: journal, period, counter, chain)
  INSERT INTO gl.ledger_chain (ledger_id, legal_entity_id) VALUES (j.ledger_id, j.legal_entity_id) ON CONFLICT DO NOTHING;
  SELECT * INTO ch FROM gl.ledger_chain WHERE ledger_id = j.ledger_id FOR UPDATE;
  ts := clock_timestamp();
  j.journal_number := num; j.posted_at := ts;
  h := gl.journal_hash(j, ch.head_hash);
  UPDATE gl.journal_line SET chain_seq = ch.head_seq + 1 WHERE journal_id = j.id;   -- while still a draft
  UPDATE gl.journal SET status = 'posted', journal_number = num, posted_at = ts,
         chain_seq = ch.head_seq + 1, prev_hash = ch.head_hash, row_hash = h
   WHERE id = j.id;
  UPDATE gl.ledger_chain SET head_seq = ch.head_seq + 1, head_hash = h WHERE ledger_id = j.ledger_id;
  INSERT INTO gl.audit_event (action, journal_id, detail) VALUES ('post', j.id, jsonb_build_object('number', num, 'chain_seq', ch.head_seq + 1));
  RETURN num;
END $$;

-- The line's sequence, date and ledger are not in the journal hash, so verification compares them with the journal's.
CREATE OR REPLACE FUNCTION gl.verify_chain_links(p_ledger uuid, p_expected_seq bigint DEFAULT NULL, p_expected_hash bytea DEFAULT NULL) RETURNS text
LANGUAGE plpgsql STABLE AS $$
DECLARE r gl.journal; prev bytea := NULL; seq bigint := 0; ch gl.ledger_chain; h bytea; known bytea;
BEGIN
  FOR r IN SELECT * FROM gl.journal WHERE ledger_id = p_ledger AND status = 'posted' AND chain_seq IS NOT NULL ORDER BY chain_seq LOOP
    IF r.chain_seq <> seq + 1 THEN RETURN format('GAP before chain_seq %s (journal %s)', r.chain_seq, r.id); END IF;
    IF r.prev_hash IS DISTINCT FROM prev THEN RETURN format('PREV_HASH_MISMATCH at chain_seq %s (journal %s)', r.chain_seq, r.id); END IF;
    h := gl.journal_hash(r, prev);
    IF h <> r.row_hash THEN RETURN format('ROW_MODIFIED at chain_seq %s (journal %s)', r.chain_seq, r.id); END IF;
    IF EXISTS (SELECT 1 FROM gl.journal_line WHERE journal_id = r.id AND chain_seq IS DISTINCT FROM r.chain_seq) THEN
      RETURN format('LINE_SEQ_MISMATCH at chain_seq %s (journal %s)', r.chain_seq, r.id);
    END IF;
    IF EXISTS (SELECT 1 FROM gl.journal_line WHERE journal_id = r.id AND (accounting_date IS DISTINCT FROM r.accounting_date
         OR ledger_id IS DISTINCT FROM r.ledger_id OR legal_entity_id IS DISTINCT FROM r.legal_entity_id)) THEN
      RETURN format('LINE_MISMATCH at chain_seq %s (journal %s)', r.chain_seq, r.id);
    END IF;
    prev := r.row_hash; seq := r.chain_seq;
  END LOOP;
  SELECT j.* INTO r FROM gl.journal j JOIN gl.journal_line l ON l.journal_id = j.id
   WHERE j.ledger_id = p_ledger AND j.status <> 'posted' AND l.chain_seq IS NOT NULL LIMIT 1;
  IF FOUND THEN RETURN format('DRAFT_LINE_IN_REPORTS (journal %s)', r.id); END IF;
  SELECT * INTO ch FROM gl.ledger_chain WHERE ledger_id = p_ledger;
  IF FOUND AND (ch.head_seq <> seq OR ch.head_hash IS DISTINCT FROM prev) THEN
    RETURN format('HEAD_MISMATCH: chain head %s vs journals %s', ch.head_seq, seq);
  END IF;
  IF p_expected_seq IS NOT NULL THEN
    SELECT row_hash INTO known FROM gl.journal WHERE ledger_id = p_ledger AND chain_seq = p_expected_seq;
    IF known IS NULL OR known IS DISTINCT FROM p_expected_hash THEN
      RETURN format('DIGEST_MISMATCH: external digest at seq %s not reproduced', p_expected_seq);
    END IF;
  END IF;
  RETURN 'OK';
END $$;

-- Where the ledger stood at each close, for "changes since the last close". Periods closed before 0015 have no row.
CREATE TABLE gl.period_close (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  legal_entity_id uuid NOT NULL,
  ledger_id uuid NOT NULL,
  period_id uuid NOT NULL,
  ledger_seq bigint NOT NULL,
  closed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
  FOREIGN KEY (legal_entity_id, ledger_id, period_id) REFERENCES gl.accounting_period (legal_entity_id, ledger_id, id)
);
GRANT SELECT ON gl.period_close TO ledg_app;
CREATE FUNCTION gl.trg_period_close_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RAISE EXCEPTION 'period close records are append-only' USING ERRCODE = 'P0001'; END $$;
CREATE TRIGGER period_close_append_only BEFORE UPDATE OR DELETE ON gl.period_close
  FOR EACH ROW EXECUTE FUNCTION gl.trg_period_close_append_only();
CREATE TRIGGER period_close_no_truncate BEFORE TRUNCATE ON gl.period_close
  FOR EACH STATEMENT EXECUTE FUNCTION gl.trg_block_truncate();

CREATE OR REPLACE FUNCTION gl.close_period(p_period_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE per gl.accounting_period; seq bigint;
BEGIN
  SELECT * INTO per FROM gl.accounting_period WHERE id = p_period_id FOR UPDATE;
  IF per.status = 'closed' THEN RETURN; END IF;
  IF EXISTS (SELECT 1 FROM gl.journal WHERE period_id = p_period_id AND status = 'draft') THEN
    RAISE EXCEPTION 'draft journals exist in period' USING ERRCODE = 'P0003';
  END IF;
  UPDATE gl.accounting_period SET status = 'closed', closed_at = clock_timestamp() WHERE id = p_period_id;
  -- a committed head is a clean cut: anything posted later gets a higher sequence
  seq := coalesce((SELECT head_seq FROM gl.ledger_chain WHERE ledger_id = per.ledger_id), 0);
  INSERT INTO gl.period_close (legal_entity_id, ledger_id, period_id, ledger_seq)
    VALUES (per.legal_entity_id, per.ledger_id, per.id, seq);
  INSERT INTO gl.audit_event (action, detail) VALUES ('close_period', jsonb_build_object('period', p_period_id, 'ledger_seq', seq));
END $$;

REVOKE EXECUTE ON FUNCTION gl.trg_period_close_append_only() FROM PUBLIC;

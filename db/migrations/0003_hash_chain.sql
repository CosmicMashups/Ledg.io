-- POC-1c: per-ledger hash chain for tamper evidence (AR-010, NFR-SEC-X003).
-- Detects modification/removal of posted journals even by the owner role with triggers disabled.
-- Tail truncation additionally needs an EXTERNAL digest (gl.ledger_digest) stored outside the database.

ALTER TABLE gl.journal ADD COLUMN chain_seq bigint, ADD COLUMN prev_hash bytea, ADD COLUMN row_hash bytea;
CREATE UNIQUE INDEX uq_journal_chain_seq ON gl.journal (ledger_id, chain_seq) WHERE chain_seq IS NOT NULL;

CREATE TABLE gl.ledger_chain (
  ledger_id uuid PRIMARY KEY REFERENCES gl.ledger(id),
  legal_entity_id uuid NOT NULL,
  head_seq bigint NOT NULL DEFAULT 0,
  head_hash bytea
);
GRANT SELECT ON gl.ledger_chain TO ledg_app;

-- Canonical hash over previous hash + journal header + ordered lines. Takes the journal as a record so it can be
-- computed before the posting UPDATE (immutability triggers forbid a second update).
CREATE FUNCTION gl.journal_hash(j gl.journal, p_prev bytea) RETURNS bytea
LANGUAGE plpgsql STABLE AS $$
DECLARE body text; lines text;
BEGIN
  body := concat_ws('|', j.id, j.legal_entity_id, j.ledger_id, j.period_id, j.series, j.journal_number,
            j.accounting_date, j.source_type, coalesce(j.source_system,''), coalesce(j.source_id,''),
            coalesce(j.event_type,''), coalesce(j.reverses_journal_id::text,''),
            (extract(epoch from j.posted_at) * 1000000)::bigint);
  SELECT string_agg(concat_ws(',', line_no, account_id, txn_currency, txn_debit, txn_credit, rate, func_debit, func_credit, is_rounding), ';' ORDER BY line_no)
    INTO lines FROM gl.journal_line WHERE journal_id = j.id;
  RETURN sha256(convert_to(encode(coalesce(p_prev, '\x00'::bytea), 'hex') || '#' || body || '#' || coalesce(lines, ''), 'UTF8'));
END $$;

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
  UPDATE gl.journal SET status = 'posted', journal_number = num, posted_at = ts,
         chain_seq = ch.head_seq + 1, prev_hash = ch.head_hash, row_hash = h
   WHERE id = j.id;
  UPDATE gl.ledger_chain SET head_seq = ch.head_seq + 1, head_hash = h WHERE ledger_id = j.ledger_id;
  INSERT INTO gl.audit_event (action, journal_id, detail) VALUES ('post', j.id, jsonb_build_object('number', num, 'chain_seq', ch.head_seq + 1));
  RETURN num;
END $$;

-- Export this (seq, hash) pair to storage OUTSIDE the primary database (e.g. at every period close).
CREATE FUNCTION gl.ledger_digest(p_ledger uuid) RETURNS TABLE(head_seq bigint, head_hash bytea)
LANGUAGE sql STABLE AS $$ SELECT head_seq, head_hash FROM gl.ledger_chain WHERE ledger_id = p_ledger $$;

-- Returns 'OK' or a description of the first inconsistency found.
CREATE FUNCTION gl.verify_chain(p_ledger uuid, p_expected_seq bigint DEFAULT NULL, p_expected_hash bytea DEFAULT NULL) RETURNS text
LANGUAGE plpgsql STABLE AS $$
DECLARE r gl.journal; prev bytea := NULL; seq bigint := 0; ch gl.ledger_chain; h bytea; known bytea;
BEGIN
  FOR r IN SELECT * FROM gl.journal WHERE ledger_id = p_ledger AND status = 'posted' AND chain_seq IS NOT NULL ORDER BY chain_seq LOOP
    IF r.chain_seq <> seq + 1 THEN RETURN format('GAP before chain_seq %s (journal %s)', r.chain_seq, r.id); END IF;
    IF r.prev_hash IS DISTINCT FROM prev THEN RETURN format('PREV_HASH_MISMATCH at chain_seq %s (journal %s)', r.chain_seq, r.id); END IF;
    h := gl.journal_hash(r, prev);
    IF h <> r.row_hash THEN RETURN format('ROW_MODIFIED at chain_seq %s (journal %s)', r.chain_seq, r.id); END IF;
    prev := r.row_hash; seq := r.chain_seq;
  END LOOP;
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

GRANT EXECUTE ON FUNCTION gl.ledger_digest(uuid), gl.verify_chain(uuid, bigint, bytea) TO ledg_app;

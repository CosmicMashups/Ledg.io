-- Ledg baseline (from POC-1). Placeholder policies are marked PLACEHOLDER and need CPA approval before real books go live.
-- The application role is created here WITHOUT login or password; provisioning (ops) enables login and sets the password from a secret.

DO $$ BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'ledg_app') THEN
    CREATE ROLE ledg_app NOLOGIN;
  END IF;
END $$;

CREATE SCHEMA gl;
REVOKE ALL ON SCHEMA gl FROM PUBLIC;
GRANT USAGE ON SCHEMA gl TO ledg_app;

CREATE TABLE gl.legal_entity (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  name text NOT NULL,
  functional_currency char(3) NOT NULL
);

CREATE TABLE gl.ledger (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  legal_entity_id uuid NOT NULL REFERENCES gl.legal_entity(id),
  name text NOT NULL,
  is_leading boolean NOT NULL DEFAULT false,
  UNIQUE (legal_entity_id, id)
);
-- FR-GL-X001: exactly one leading ledger per entity
CREATE UNIQUE INDEX uq_one_leading_ledger ON gl.ledger (legal_entity_id) WHERE is_leading;

CREATE TABLE gl.account (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  legal_entity_id uuid NOT NULL REFERENCES gl.legal_entity(id),
  code text NOT NULL,
  name text NOT NULL,
  is_active boolean NOT NULL DEFAULT true,
  UNIQUE (legal_entity_id, id),        -- target of composite FKs (FR-ORG-X001)
  UNIQUE (legal_entity_id, code)
);

CREATE TABLE gl.accounting_period (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  legal_entity_id uuid NOT NULL,
  ledger_id uuid NOT NULL,
  fiscal_year int NOT NULL,
  start_date date NOT NULL,
  end_date date NOT NULL,
  status text NOT NULL DEFAULT 'open' CHECK (status IN ('open','soft_closed','closed')),
  closed_at timestamptz,
  FOREIGN KEY (legal_entity_id, ledger_id) REFERENCES gl.ledger (legal_entity_id, id),
  CHECK (end_date >= start_date),
  UNIQUE (legal_entity_id, ledger_id, id)
);

CREATE TABLE gl.number_counter (
  legal_entity_id uuid NOT NULL,
  ledger_id uuid NOT NULL,
  series text NOT NULL,
  fiscal_year int NOT NULL,
  last_number bigint NOT NULL DEFAULT 0,
  PRIMARY KEY (legal_entity_id, ledger_id, series, fiscal_year),
  FOREIGN KEY (legal_entity_id, ledger_id) REFERENCES gl.ledger (legal_entity_id, id)
);

CREATE TABLE gl.journal (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  legal_entity_id uuid NOT NULL,
  ledger_id uuid NOT NULL,
  period_id uuid NOT NULL,
  series text NOT NULL DEFAULT 'GJ',
  journal_number bigint,
  accounting_date date NOT NULL,
  description text,
  status text NOT NULL DEFAULT 'draft' CHECK (status IN ('draft','posted')),
  source_type text NOT NULL,                       -- FR-GL-X003
  source_system text,
  source_id text,
  event_type text,
  reverses_journal_id uuid,
  posted_at timestamptz,
  FOREIGN KEY (legal_entity_id, ledger_id) REFERENCES gl.ledger (legal_entity_id, id),
  FOREIGN KEY (legal_entity_id, ledger_id, period_id) REFERENCES gl.accounting_period (legal_entity_id, ledger_id, id),
  FOREIGN KEY (reverses_journal_id) REFERENCES gl.journal (id),
  UNIQUE (legal_entity_id, id),
  CHECK ((source_id IS NULL) = (source_system IS NULL))
);
-- FR-INT-X001: one active posting per source key (policy version is NOT part of the key)
CREATE UNIQUE INDEX uq_journal_source_key ON gl.journal (legal_entity_id, source_system, source_id, event_type)
  WHERE source_id IS NOT NULL AND reverses_journal_id IS NULL;
-- FR-GL-X010: at most one reversal per journal
CREATE UNIQUE INDEX uq_one_reversal ON gl.journal (reverses_journal_id) WHERE reverses_journal_id IS NOT NULL;

CREATE TABLE gl.journal_line (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  legal_entity_id uuid NOT NULL,
  journal_id uuid NOT NULL,
  line_no int NOT NULL,
  account_id uuid NOT NULL,
  txn_currency char(3) NOT NULL,
  txn_debit numeric(19,4) NOT NULL DEFAULT 0,
  txn_credit numeric(19,4) NOT NULL DEFAULT 0,
  rate numeric(19,8) NOT NULL DEFAULT 1,
  func_debit numeric(19,4) NOT NULL DEFAULT 0,
  func_credit numeric(19,4) NOT NULL DEFAULT 0,
  is_rounding boolean NOT NULL DEFAULT false,
  FOREIGN KEY (legal_entity_id, journal_id) REFERENCES gl.journal (legal_entity_id, id),
  FOREIGN KEY (legal_entity_id, account_id) REFERENCES gl.account (legal_entity_id, id),  -- wrong-entity account impossible
  UNIQUE (journal_id, line_no),
  CHECK (txn_debit >= 0 AND txn_credit >= 0 AND func_debit >= 0 AND func_credit >= 0),
  CHECK ((func_debit = 0) <> (func_credit = 0))          -- exactly one side, no zero lines
);

CREATE TABLE gl.audit_event (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  at timestamptz NOT NULL DEFAULT now(),
  action text NOT NULL,
  journal_id uuid,
  detail jsonb
);

-- ===== Immutability backstops =====
CREATE FUNCTION gl.trg_block_posted_journal() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status = 'posted' THEN
    RAISE EXCEPTION 'posted journal % is immutable', OLD.id USING ERRCODE = 'P0001';
  END IF;
  IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER journal_immutable BEFORE UPDATE OR DELETE ON gl.journal
  FOR EACH ROW EXECUTE FUNCTION gl.trg_block_posted_journal();

CREATE FUNCTION gl.trg_block_posted_line() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE st text; jid uuid;
BEGIN
  jid := CASE WHEN TG_OP = 'INSERT' THEN NEW.journal_id ELSE OLD.journal_id END;
  SELECT status INTO st FROM gl.journal WHERE id = jid;
  IF st = 'posted' THEN
    RAISE EXCEPTION 'lines of posted journal % are immutable', jid USING ERRCODE = 'P0001';
  END IF;
  IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER line_immutable BEFORE INSERT OR UPDATE OR DELETE ON gl.journal_line
  FOR EACH ROW EXECUTE FUNCTION gl.trg_block_posted_line();

CREATE FUNCTION gl.trg_block_truncate() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RAISE EXCEPTION 'TRUNCATE not allowed on %', TG_TABLE_NAME; END $$;
CREATE TRIGGER journal_no_truncate BEFORE TRUNCATE ON gl.journal FOR EACH STATEMENT EXECUTE FUNCTION gl.trg_block_truncate();
CREATE TRIGGER line_no_truncate BEFORE TRUNCATE ON gl.journal_line FOR EACH STATEMENT EXECUTE FUNCTION gl.trg_block_truncate();

-- ===== Balance backstop: deferred constraint trigger fires at COMMIT when journal becomes posted =====
CREATE FUNCTION gl.trg_check_balance() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE d numeric; c numeric; n int;
BEGIN
  IF NEW.status <> 'posted' THEN RETURN NULL; END IF;
  SELECT COALESCE(sum(func_debit),0), COALESCE(sum(func_credit),0), count(*) INTO d, c, n
    FROM gl.journal_line WHERE journal_id = NEW.id;
  IF n < 2 THEN RAISE EXCEPTION 'journal % needs at least 2 lines', NEW.id; END IF;
  IF d <> c THEN RAISE EXCEPTION 'journal % unbalanced: debit % credit %', NEW.id, d, c; END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER journal_balanced AFTER INSERT OR UPDATE OF status ON gl.journal
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION gl.trg_check_balance();

-- ===== Posting path =====
-- Single write path to posted state. SECURITY DEFINER; app role has no UPDATE on journal.
CREATE FUNCTION gl.post_journal(p_journal_id uuid) RETURNS bigint
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE j gl.journal; per gl.accounting_period; num bigint;
BEGIN
  SELECT * INTO j FROM gl.journal WHERE id = p_journal_id FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'journal not found'; END IF;
  IF j.status = 'posted' THEN RETURN j.journal_number; END IF;     -- idempotent replay
  -- block close_period while posting; re-validate (FR-GL-X005)
  SELECT * INTO per FROM gl.accounting_period WHERE id = j.period_id FOR SHARE;
  IF per.status <> 'open' THEN RAISE EXCEPTION 'period % is %', per.id, per.status USING ERRCODE = 'P0002'; END IF;
  IF j.accounting_date < per.start_date OR j.accounting_date > per.end_date THEN
    RAISE EXCEPTION 'accounting date outside period';
  END IF;
  -- gapless-per-series counter: row lock serialises posters per (entity, ledger, series, year)
  INSERT INTO gl.number_counter (legal_entity_id, ledger_id, series, fiscal_year, last_number)
    VALUES (j.legal_entity_id, j.ledger_id, j.series, per.fiscal_year, 1)
    ON CONFLICT (legal_entity_id, ledger_id, series, fiscal_year)
    DO UPDATE SET last_number = gl.number_counter.last_number + 1
    RETURNING last_number INTO num;
  UPDATE gl.journal SET status = 'posted', journal_number = num, posted_at = clock_timestamp() WHERE id = j.id;
  INSERT INTO gl.audit_event (action, journal_id, detail) VALUES ('post', j.id, jsonb_build_object('number', num));
  RETURN num;
END $$;

CREATE FUNCTION gl.close_period(p_period_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE per gl.accounting_period;
BEGIN
  SELECT * INTO per FROM gl.accounting_period WHERE id = p_period_id FOR UPDATE;
  IF per.status = 'closed' THEN RETURN; END IF;
  IF EXISTS (SELECT 1 FROM gl.journal WHERE period_id = p_period_id AND status = 'draft') THEN
    RAISE EXCEPTION 'draft journals exist in period' USING ERRCODE = 'P0003';
  END IF;
  UPDATE gl.accounting_period SET status = 'closed', closed_at = clock_timestamp() WHERE id = p_period_id;
  INSERT INTO gl.audit_event (action, detail) VALUES ('close_period', jsonb_build_object('period', p_period_id));
END $$;

-- Reversal: copies original amounts (swapped sides); falls back to next open period if the original's period is closed.
CREATE FUNCTION gl.reverse_journal(p_journal_id uuid, p_date date) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE o gl.journal; per gl.accounting_period; nid uuid := gen_random_uuid(); d date := p_date;
BEGIN
  SELECT * INTO o FROM gl.journal WHERE id = p_journal_id;
  IF o.status <> 'posted' THEN RAISE EXCEPTION 'only posted journals can be reversed'; END IF;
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

-- ===== Grants: app can insert drafts, read, and call the three functions. No UPDATE/DELETE/TRUNCATE anywhere. =====
REVOKE ALL ON ALL TABLES IN SCHEMA gl FROM PUBLIC;
GRANT SELECT ON ALL TABLES IN SCHEMA gl TO ledg_app;
GRANT INSERT ON gl.journal, gl.journal_line TO ledg_app;
REVOKE ALL ON FUNCTION gl.post_journal(uuid), gl.close_period(uuid), gl.reverse_journal(uuid, date) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION gl.post_journal(uuid), gl.close_period(uuid), gl.reverse_journal(uuid, date) TO ledg_app;

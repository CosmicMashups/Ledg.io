-- POC-3 decision (ADR-012): journal_line carries ledger_id + accounting_date so reports use one covering index
-- (trial balance 0.4-0.7 s vs 1.8-4.4 s via join on 3.3M lines/entity). Consistency is enforced by the database:
-- a BEFORE INSERT trigger fills the values from the journal, and a composite FK makes disagreement impossible.
ALTER TABLE gl.journal_line ADD COLUMN ledger_id uuid, ADD COLUMN accounting_date date;

CREATE FUNCTION gl.trg_line_fill() RETURNS trigger LANGUAGE plpgsql SET search_path = gl, pg_catalog AS $$
DECLARE j gl.journal;
BEGIN
  SELECT * INTO j FROM gl.journal WHERE id = NEW.journal_id AND legal_entity_id = NEW.legal_entity_id;
  IF NOT FOUND THEN RAISE EXCEPTION 'journal % not found for entity', NEW.journal_id USING ERRCODE = '23503'; END IF;
  IF (NEW.ledger_id IS NOT NULL AND NEW.ledger_id <> j.ledger_id)
     OR (NEW.accounting_date IS NOT NULL AND NEW.accounting_date <> j.accounting_date) THEN
    RAISE EXCEPTION 'line ledger/date must equal its journal''s' USING ERRCODE = 'P0005';
  END IF;
  NEW.ledger_id := j.ledger_id; NEW.accounting_date := j.accounting_date;
  RETURN NEW;
END $$;
CREATE TRIGGER line_fill BEFORE INSERT ON gl.journal_line FOR EACH ROW EXECUTE FUNCTION gl.trg_line_fill();

-- Backfill (POC has no data to backfill; a real migration would batch this), then enforce.
UPDATE gl.journal_line l SET ledger_id = j.ledger_id, accounting_date = j.accounting_date FROM gl.journal j WHERE j.id = l.journal_id;
ALTER TABLE gl.journal_line ALTER COLUMN ledger_id SET NOT NULL, ALTER COLUMN accounting_date SET NOT NULL;

ALTER TABLE gl.journal ADD CONSTRAINT uq_journal_line_target UNIQUE (legal_entity_id, id, ledger_id, accounting_date);
ALTER TABLE gl.journal_line ADD CONSTRAINT fk_line_journal_consistent
  FOREIGN KEY (legal_entity_id, journal_id, ledger_id, accounting_date) REFERENCES gl.journal (legal_entity_id, id, ledger_id, accounting_date);

-- A journal's ledger/date cannot change once it has lines (drafts included).
CREATE FUNCTION gl.trg_journal_keep_lines_consistent() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF (NEW.ledger_id <> OLD.ledger_id OR NEW.accounting_date <> OLD.accounting_date)
     AND EXISTS (SELECT 1 FROM gl.journal_line WHERE journal_id = OLD.id) THEN
    RAISE EXCEPTION 'cannot change ledger/date of a journal that has lines' USING ERRCODE = 'P0006';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER journal_keep_lines BEFORE UPDATE OF ledger_id, accounting_date ON gl.journal FOR EACH ROW EXECUTE FUNCTION gl.trg_journal_keep_lines_consistent();

CREATE INDEX idx_line_report ON gl.journal_line (legal_entity_id, ledger_id, account_id, accounting_date) INCLUDE (func_debit, func_credit);

-- Correction to 0005: ALTER DEFAULT PRIVILEGES ... IN SCHEMA cannot remove the global PUBLIC EXECUTE default.
-- Revoke it for functions this role creates from now on, and for the two created above.
ALTER DEFAULT PRIVILEGES REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION gl.trg_line_fill(), gl.trg_journal_keep_lines_consistent() FROM PUBLIC;

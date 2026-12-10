-- POC-1b: per-transaction-currency balancing, rate sanity, explicit rounding lines (FR-GL-X004).
-- PLACEHOLDER policy: tolerance and rounding account semantics need CPA approval.

ALTER TABLE gl.journal_line ADD CONSTRAINT chk_rate_positive CHECK (rate > 0);
-- Non-rounding lines: functional amount must equal txn amount * rate within half a minor unit of the functional currency (PLACEHOLDER 0.005 = PHP 2dp).
ALTER TABLE gl.journal_line ADD CONSTRAINT chk_translation_consistent CHECK (
  is_rounding
  OR (abs(func_debit  - txn_debit  * rate) <= 0.005
  AND abs(func_credit - txn_credit * rate) <= 0.005)
);

CREATE OR REPLACE FUNCTION gl.trg_check_balance() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE d numeric; c numeric; n int; fc char(3); bad record;
BEGIN
  IF NEW.status <> 'posted' THEN RETURN NULL; END IF;
  SELECT COALESCE(sum(func_debit),0), COALESCE(sum(func_credit),0), count(*) INTO d, c, n
    FROM gl.journal_line WHERE journal_id = NEW.id;
  IF n < 2 THEN RAISE EXCEPTION 'journal % needs at least 2 lines', NEW.id; END IF;
  IF d <> c THEN RAISE EXCEPTION 'journal % unbalanced in functional currency: debit % credit %', NEW.id, d, c; END IF;

  -- each transaction-currency group must balance in its own currency, except FX revaluation journals
  IF NEW.source_type <> 'fx_revaluation' THEN
    SELECT functional_currency INTO fc FROM gl.legal_entity WHERE id = NEW.legal_entity_id;
    SELECT txn_currency, sum(txn_debit) AS td, sum(txn_credit) AS tc INTO bad
      FROM gl.journal_line
      WHERE journal_id = NEW.id AND NOT is_rounding
      GROUP BY txn_currency HAVING sum(txn_debit) <> sum(txn_credit) LIMIT 1;
    IF FOUND THEN
      RAISE EXCEPTION 'journal % unbalanced in %: debit % credit %', NEW.id, bad.txn_currency, bad.td, bad.tc;
    END IF;
  END IF;
  RETURN NULL;
END $$;

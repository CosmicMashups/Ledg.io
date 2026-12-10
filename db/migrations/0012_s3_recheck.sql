-- Gaps found re-checking S3 (tests C9-C17).

-- An active account never sits under an inactive one.
CREATE FUNCTION gl.trg_account_active_tree() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
BEGIN
  -- same per-entity serialisation as account_rules, which fires after this one alphabetically
  PERFORM 1 FROM gl.legal_entity WHERE id = NEW.legal_entity_id FOR UPDATE;
  IF NEW.parent_id IS NOT NULL THEN
    -- locks the parent so a posting to it and this change cannot pass each other
    PERFORM 1 FROM gl.account WHERE id = NEW.parent_id FOR UPDATE;
    IF NEW.is_active AND EXISTS (SELECT 1 FROM gl.account WHERE id = NEW.parent_id AND NOT is_active) THEN
      RAISE EXCEPTION 'an active account cannot sit under an inactive parent' USING ERRCODE = 'P0008';
    END IF;
  END IF;
  IF NOT NEW.is_active AND EXISTS (SELECT 1 FROM gl.account WHERE parent_id = NEW.id AND is_active) THEN
    RAISE EXCEPTION 'account % has active child accounts', NEW.code USING ERRCODE = 'P0008';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER account_active_tree BEFORE INSERT OR UPDATE ON gl.account FOR EACH ROW EXECUTE FUNCTION gl.trg_account_active_tree();

-- Posting locks its accounts first; the check then sees any change that was committing at the same time.
CREATE OR REPLACE FUNCTION gl.trg_check_active_accounts() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
BEGIN
  IF OLD.status = 'draft' AND NEW.status = 'posted' AND NEW.reverses_journal_id IS NULL THEN
    PERFORM 1 FROM gl.account WHERE id IN (SELECT account_id FROM gl.journal_line WHERE journal_id = NEW.id) ORDER BY id FOR SHARE;
    IF EXISTS (SELECT 1 FROM gl.journal_line l JOIN gl.account a ON a.id = l.account_id
                WHERE l.journal_id = NEW.id
                  AND (NOT a.is_active OR EXISTS (SELECT 1 FROM gl.account c WHERE c.parent_id = a.id))) THEN
      RAISE EXCEPTION 'journal % uses an inactive account or a parent account', NEW.id USING ERRCODE = 'P0007';
    END IF;
  END IF;
  RETURN NEW;
END $$;

-- Fiscal years of a ledger form one unbroken calendar.
CREATE FUNCTION gl.trg_period_contiguous() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
BEGIN
  IF EXISTS (SELECT 1 FROM (
        SELECT start_date, lag(end_date) OVER (ORDER BY start_date) AS prev_end
          FROM gl.accounting_period WHERE ledger_id = NEW.ledger_id) g
      WHERE prev_end IS NOT NULL AND start_date <> prev_end + 1) THEN
    RAISE EXCEPTION 'accounting periods must be contiguous: add the adjoining fiscal year first' USING ERRCODE = 'P0008';
  END IF;
  RETURN NULL;
END $$;
-- deferred: the twelve periods of a year arrive in one statement and are judged together at commit
CREATE CONSTRAINT TRIGGER period_contiguous AFTER INSERT ON gl.accounting_period
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION gl.trg_period_contiguous();

REVOKE EXECUTE ON FUNCTION gl.trg_account_active_tree(), gl.trg_period_contiguous() FROM PUBLIC;

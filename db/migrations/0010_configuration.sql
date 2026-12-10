-- S3: organisation, chart of accounts, fiscal years, user and role management. Rules: docs/delivery/S3_RULE_MATRIX.md.

ALTER TABLE gl.legal_entity
  ADD COLUMN trade_name text,
  ADD COLUMN registration_no text,
  ADD CONSTRAINT chk_entity_name CHECK (btrim(name) <> '');

-- account_type has no default on purpose: a guessed type would be silently wrong. No deployment has accounts yet.
ALTER TABLE gl.account
  ADD COLUMN account_type text NOT NULL CHECK (account_type IN ('asset','liability','equity','revenue','expense')),
  ADD COLUMN is_contra boolean NOT NULL DEFAULT false,
  ADD COLUMN description text,
  ADD COLUMN parent_id uuid,
  ADD COLUMN normal_balance text GENERATED ALWAYS AS (
    CASE WHEN (account_type IN ('asset','expense')) <> is_contra THEN 'debit' ELSE 'credit' END) STORED,
  ADD CONSTRAINT chk_account_text CHECK (code = btrim(code) AND code <> '' AND btrim(name) <> ''),
  ADD CONSTRAINT fk_account_parent FOREIGN KEY (legal_entity_id, parent_id) REFERENCES gl.account (legal_entity_id, id);
CREATE UNIQUE INDEX uq_account_code_ci ON gl.account (legal_entity_id, lower(code));

CREATE FUNCTION gl.trg_account_rules() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE p gl.account; cursor_id uuid;
BEGIN
  -- serialise hierarchy changes per entity so two concurrent re-parents cannot form a cycle
  PERFORM 1 FROM gl.legal_entity WHERE id = NEW.legal_entity_id FOR UPDATE;
  IF TG_OP = 'UPDATE' THEN
    IF (NEW.account_type <> OLD.account_type OR NEW.is_contra <> OLD.is_contra OR NEW.code <> OLD.code)
       AND (EXISTS (SELECT 1 FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id WHERE l.account_id = OLD.id AND j.status = 'posted') OR EXISTS (SELECT 1 FROM gl.account WHERE parent_id = OLD.id)) THEN
      RAISE EXCEPTION 'account % is in use: code and type cannot change', OLD.code USING ERRCODE = 'P0008';
    END IF;
  END IF;
  IF NEW.parent_id IS NOT NULL AND (TG_OP = 'INSERT' OR NEW.parent_id IS DISTINCT FROM OLD.parent_id) THEN
    SELECT * INTO p FROM gl.account WHERE id = NEW.parent_id AND legal_entity_id = NEW.legal_entity_id;
    IF NOT FOUND THEN RAISE EXCEPTION 'parent account not found in this entity' USING ERRCODE = 'P0008'; END IF;
    IF p.account_type <> NEW.account_type THEN RAISE EXCEPTION 'a child account must have its parent''s type' USING ERRCODE = 'P0008'; END IF;
    IF EXISTS (SELECT 1 FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id WHERE l.account_id = p.id AND j.status = 'posted') THEN
      RAISE EXCEPTION 'account % has entries and cannot become a parent', p.code USING ERRCODE = 'P0008';
    END IF;
    cursor_id := p.id;
    WHILE cursor_id IS NOT NULL LOOP
      IF cursor_id = NEW.id THEN RAISE EXCEPTION 'account hierarchy cannot contain a cycle' USING ERRCODE = 'P0008'; END IF;
      SELECT parent_id INTO cursor_id FROM gl.account WHERE id = cursor_id;
    END LOOP;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER account_rules BEFORE INSERT OR UPDATE ON gl.account FOR EACH ROW EXECUTE FUNCTION gl.trg_account_rules();

-- Drafts do not lock an account: the posting check below catches a draft that no longer qualifies.
-- Posting only to active accounts that have no children (reversals of earlier postings exempt).
CREATE OR REPLACE FUNCTION gl.trg_check_active_accounts() RETURNS trigger LANGUAGE plpgsql SET search_path = gl, pg_catalog AS $$
BEGIN
  IF OLD.status = 'draft' AND NEW.status = 'posted' AND NEW.reverses_journal_id IS NULL
     AND EXISTS (SELECT 1 FROM gl.journal_line l JOIN gl.account a ON a.id = l.account_id
                  WHERE l.journal_id = NEW.id
                    AND (NOT a.is_active OR EXISTS (SELECT 1 FROM gl.account c WHERE c.parent_id = a.id))) THEN
    RAISE EXCEPTION 'journal % uses an inactive account or a parent account', NEW.id USING ERRCODE = 'P0007';
  END IF;
  RETURN NEW;
END $$;

CREATE FUNCTION gl.create_entity(p_name text, p_currency text, p_trade_name text, p_registration_no text) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE eid uuid;
BEGIN
  INSERT INTO gl.legal_entity (name, functional_currency, trade_name, registration_no)
    VALUES (btrim(p_name), p_currency, p_trade_name, p_registration_no) RETURNING id INTO eid;
  INSERT INTO gl.ledger (legal_entity_id, name, is_leading) VALUES (eid, 'Leading', true);
  RETURN eid;
END $$;

-- Twelve calendar months from the first day of a month, for the leading ledger.
CREATE FUNCTION gl.create_fiscal_year(p_entity uuid, p_year int, p_start date) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE lid uuid;
BEGIN
  IF p_start IS NULL OR extract(day FROM p_start) <> 1 THEN
    RAISE EXCEPTION 'a fiscal year starts on the first day of a month' USING ERRCODE = 'P0008';
  END IF;
  IF p_year IS NULL OR p_year NOT IN (extract(year FROM p_start), extract(year FROM p_start + interval '11 months')) THEN
    RAISE EXCEPTION 'the fiscal year label must be the calendar year it starts or ends in' USING ERRCODE = 'P0008';
  END IF;
  PERFORM 1 FROM gl.legal_entity WHERE id = p_entity FOR UPDATE;
  SELECT id INTO lid FROM gl.ledger WHERE legal_entity_id = p_entity AND is_leading;
  IF lid IS NULL THEN RAISE EXCEPTION 'entity not found' USING ERRCODE = 'P0008'; END IF;
  IF EXISTS (SELECT 1 FROM gl.accounting_period WHERE ledger_id = lid AND fiscal_year = p_year) THEN
    RAISE EXCEPTION 'fiscal year % already exists', p_year USING ERRCODE = 'P0008';
  END IF;
  INSERT INTO gl.accounting_period (legal_entity_id, ledger_id, fiscal_year, start_date, end_date)
    SELECT p_entity, lid, p_year, (p_start + make_interval(months => m))::date,
           (p_start + make_interval(months => m + 1))::date - 1
      FROM generate_series(0, 11) AS m;
END $$;

CREATE FUNCTION gl.reopen_period(p_period_id uuid, p_reason text) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE per gl.accounting_period;
BEGIN
  IF coalesce(btrim(p_reason), '') = '' THEN RAISE EXCEPTION 'a reason is required to reopen a period' USING ERRCODE = 'P0008'; END IF;
  SELECT * INTO per FROM gl.accounting_period WHERE id = p_period_id FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'period % not found', p_period_id USING ERRCODE = 'P0008'; END IF;
  IF per.status <> 'closed' THEN RAISE EXCEPTION 'only a closed period can be reopened' USING ERRCODE = 'P0008'; END IF;
  UPDATE gl.accounting_period SET status = 'open', closed_at = NULL WHERE id = p_period_id;
  INSERT INTO gl.audit_event (action, detail) VALUES ('reopen_period', jsonb_build_object('period', p_period_id, 'reason', btrim(p_reason)));
END $$;

-- Every configuration and access change is audited, whichever path made it.
CREATE FUNCTION gl.trg_audit_row() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
BEGIN
  INSERT INTO gl.audit_event (action, detail)
    VALUES (TG_TABLE_NAME || '_' || lower(TG_OP),
            CASE WHEN TG_OP = 'DELETE' THEN to_jsonb(OLD) ELSE to_jsonb(NEW) END);
  RETURN NULL;
END $$;
CREATE TRIGGER audit_entity AFTER INSERT OR UPDATE OR DELETE ON gl.legal_entity FOR EACH ROW EXECUTE FUNCTION gl.trg_audit_row();
CREATE TRIGGER audit_account AFTER INSERT OR UPDATE OR DELETE ON gl.account FOR EACH ROW EXECUTE FUNCTION gl.trg_audit_row();
CREATE TRIGGER audit_period AFTER INSERT OR DELETE ON gl.accounting_period FOR EACH ROW EXECUTE FUNCTION gl.trg_audit_row();
CREATE TRIGGER audit_user AFTER INSERT OR UPDATE OR DELETE ON iam.app_user FOR EACH ROW EXECUTE FUNCTION gl.trg_audit_row();
CREATE TRIGGER audit_membership AFTER INSERT OR UPDATE OR DELETE ON iam.membership FOR EACH ROW EXECUTE FUNCTION gl.trg_audit_row();

REVOKE EXECUTE ON FUNCTION gl.trg_account_rules(), gl.trg_audit_row(), gl.create_entity(text,text,text,text),
  gl.create_fiscal_year(uuid,int,date), gl.reopen_period(uuid,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION gl.create_entity(text,text,text,text), gl.create_fiscal_year(uuid,int,date), gl.reopen_period(uuid,text) TO ledg_app;

-- Least privilege: the application cannot change an account's code or type, delete accounts or users, or make administrators.
GRANT INSERT (legal_entity_id, code, name, description, account_type, is_contra, parent_id) ON gl.account TO ledg_app;
GRANT UPDATE (name, description, is_active, parent_id) ON gl.account TO ledg_app;
GRANT INSERT (issuer, subject, email), UPDATE (is_disabled) ON iam.app_user TO ledg_app;
GRANT INSERT, DELETE ON iam.membership TO ledg_app;

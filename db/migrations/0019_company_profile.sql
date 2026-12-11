-- Dated company profile, stage 1. Design: docs/superpowers/specs/2026-12-11-company-profile-design.md.
-- Settings and yearly figures are never edited or deleted: a wrong one is withdrawn with a reason.
-- Which settings and values are allowed is the API's rule, not the database's.
ALTER TABLE gl.legal_entity
  ADD COLUMN registered_on date,
  ADD COLUMN operations_began_on date,
  ADD COLUMN closed_on date;
GRANT UPDATE (registered_on, operations_began_on, closed_on) ON gl.legal_entity TO ledg_app;
-- VAT status now lives in the profile; the old column stays because migrations are forward-only
REVOKE UPDATE (vat_registered) ON gl.legal_entity FROM ledg_app;

CREATE TABLE gl.profile_entry (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  seq bigint GENERATED ALWAYS AS IDENTITY,
  legal_entity_id uuid NOT NULL REFERENCES gl.legal_entity (id),
  setting text NOT NULL CHECK (btrim(setting) <> ''),
  effective_from date NOT NULL,
  value text NOT NULL CHECK (btrim(value) <> '' AND length(value) <= 200),
  note text CHECK (length(note) <= 500),
  saved_by text,
  saved_at timestamptz NOT NULL DEFAULT clock_timestamp(),
  withdrawn_at timestamptz,
  withdrawn_by text,
  withdraw_reason text CHECK (length(withdraw_reason) <= 500)
);
CREATE INDEX idx_profile_entry ON gl.profile_entry (legal_entity_id, setting, effective_from DESC, seq DESC);

CREATE TABLE gl.yearly_figures (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  seq bigint GENERATED ALWAYS AS IDENTITY,
  legal_entity_id uuid NOT NULL REFERENCES gl.legal_entity (id),
  fiscal_year int NOT NULL CHECK (fiscal_year BETWEEN 1900 AND 2999),
  total_assets numeric(20,2) CHECK (total_assets >= 0),
  total_liabilities numeric(20,2) CHECK (total_liabilities >= 0),
  land_amount numeric(20,2) CHECK (land_amount >= 0),
  gross_sales numeric(20,2) CHECK (gross_sales >= 0),
  net_taxable_income numeric(20,2),
  is_final boolean NOT NULL,
  note text CHECK (length(note) <= 500),
  saved_by text,
  saved_at timestamptz NOT NULL DEFAULT clock_timestamp(),
  withdrawn_at timestamptz,
  withdrawn_by text,
  withdraw_reason text CHECK (length(withdraw_reason) <= 500)
);
CREATE INDEX idx_yearly_figures ON gl.yearly_figures (legal_entity_id, fiscal_year DESC, seq DESC);

CREATE TABLE gl.location (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  legal_entity_id uuid NOT NULL REFERENCES gl.legal_entity (id),
  name text NOT NULL CHECK (btrim(name) <> '' AND length(name) <= 200),
  city text NOT NULL CHECK (btrim(city) <> '' AND length(city) <= 200),
  is_head_office boolean NOT NULL DEFAULT false,
  opened_on date,
  closed_on date,
  CHECK (closed_on >= opened_on)
);
CREATE INDEX idx_location_entity ON gl.location (legal_entity_id);

-- the one change an entry allows: being withdrawn, once
CREATE FUNCTION gl.trg_withdraw_only() RETURNS trigger LANGUAGE plpgsql SET search_path = gl, pg_catalog AS $$
BEGIN
  IF TG_OP = 'DELETE' OR OLD.withdrawn_at IS NOT NULL OR NEW.withdrawn_at IS NULL
     OR (to_jsonb(NEW) - 'withdrawn_at' - 'withdrawn_by' - 'withdraw_reason')
        <> (to_jsonb(OLD) - 'withdrawn_at' - 'withdrawn_by' - 'withdraw_reason') THEN
    RAISE EXCEPTION 'a profile entry can only be withdrawn, once' USING ERRCODE = 'P0008';
  END IF;
  RETURN NEW;
END $$;
REVOKE EXECUTE ON FUNCTION gl.trg_withdraw_only() FROM PUBLIC;
CREATE TRIGGER withdraw_only BEFORE UPDATE OR DELETE ON gl.profile_entry FOR EACH ROW EXECUTE FUNCTION gl.trg_withdraw_only();
CREATE TRIGGER withdraw_only BEFORE UPDATE OR DELETE ON gl.yearly_figures FOR EACH ROW EXECUTE FUNCTION gl.trg_withdraw_only();

CREATE TRIGGER audit_profile AFTER INSERT OR UPDATE ON gl.profile_entry FOR EACH ROW EXECUTE FUNCTION gl.trg_audit_row();
CREATE TRIGGER audit_figures AFTER INSERT OR UPDATE ON gl.yearly_figures FOR EACH ROW EXECUTE FUNCTION gl.trg_audit_row();
CREATE TRIGGER audit_location AFTER INSERT OR UPDATE ON gl.location FOR EACH ROW EXECUTE FUNCTION gl.trg_audit_row();

GRANT SELECT, INSERT ON gl.profile_entry, gl.yearly_figures TO ledg_app;
GRANT UPDATE (withdrawn_at, withdrawn_by, withdraw_reason) ON gl.profile_entry, gl.yearly_figures TO ledg_app;
GRANT SELECT, INSERT, UPDATE ON gl.location TO ledg_app;

-- "not VAT" does not say whether percentage tax applies, so it is kept as exactly that
INSERT INTO gl.profile_entry (legal_entity_id, setting, effective_from, value, note)
  SELECT id, 'business_tax', DATE '1900-01-01', CASE WHEN vat_registered THEN 'vat' ELSE 'non_vat' END, 'Carried over from the VAT setting'
    FROM gl.legal_entity WHERE vat_registered IS NOT NULL;

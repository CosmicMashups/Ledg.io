-- Header details BIR requires on system-generated books and reports (RMC 5-2021, Annex B, item 4).
-- Nullable: an entity created earlier has none yet, and its reports say "(not set)".
ALTER TABLE gl.legal_entity
  ADD COLUMN registered_address text CHECK (btrim(registered_address) <> ''),
  ADD COLUMN tin text CHECK (tin ~ '^[0-9]{3}-[0-9]{3}-[0-9]{3}-[0-9]{4,5}$'),   -- 9 digits and a 4 or 5 digit branch code
  ADD COLUMN vat_registered boolean;
GRANT UPDATE (registered_address, tin, vat_registered) ON gl.legal_entity TO ledg_app;

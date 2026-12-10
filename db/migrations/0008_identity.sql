-- S2: Ledg's own users and roles. The identity provider only proves who someone is (issuer + subject).
-- PLACEHOLDER role model: preparer drafts, approver posts. Confirm segregation of duties with the CPA.
CREATE SCHEMA iam;
REVOKE ALL ON SCHEMA iam FROM PUBLIC;
GRANT USAGE ON SCHEMA iam TO ledg_app;

CREATE TABLE iam.app_user (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  issuer text NOT NULL,
  subject text NOT NULL,
  email text,
  is_admin boolean NOT NULL DEFAULT false,      -- deployment administration; grants no posting rights
  is_disabled boolean NOT NULL DEFAULT false,
  created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
  UNIQUE (issuer, subject)
);

CREATE TABLE iam.membership (
  user_id uuid NOT NULL REFERENCES iam.app_user(id),
  legal_entity_id uuid NOT NULL REFERENCES gl.legal_entity(id),
  role text NOT NULL CHECK (role IN ('viewer','preparer','approver')),
  PRIMARY KEY (user_id, legal_entity_id, role)
);

-- The application only reads; users are provisioned with the migrator credentials until a user-management feature exists.
GRANT SELECT ON ALL TABLES IN SCHEMA iam TO ledg_app;

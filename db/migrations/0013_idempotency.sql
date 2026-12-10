-- Retry safety: a request key is stored in the same transaction as the change it made, so both commit or neither does.
CREATE TABLE iam.idempotency_key (
  actor uuid NOT NULL,
  key text NOT NULL CHECK (length(key) BETWEEN 1 AND 200),
  request_hash text NOT NULL,
  status int,
  response text,
  created_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (actor, key)
);
GRANT SELECT, INSERT, UPDATE ON iam.idempotency_key TO ledg_app;

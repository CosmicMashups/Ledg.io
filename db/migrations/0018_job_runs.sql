-- S8: what scheduled and background jobs did. One row per job and key: a succeeded key is never run again,
-- which is what makes a message "send once". Rules and tests: docs/delivery/S8_RULE_MATRIX.md.
CREATE SCHEMA ops;
GRANT USAGE ON SCHEMA ops TO ledg_app;
CREATE TABLE ops.job_run (
  job text NOT NULL CHECK (btrim(job) <> ''),
  run_key text NOT NULL CHECK (btrim(run_key) <> ''),
  status text NOT NULL DEFAULT 'running' CHECK (status IN ('running', 'succeeded', 'failed')),
  attempts int NOT NULL DEFAULT 1,
  started_at timestamptz NOT NULL DEFAULT clock_timestamp(),
  finished_at timestamptz,
  detail text,
  PRIMARY KEY (job, run_key)
);
CREATE INDEX idx_job_run_recent ON ops.job_run (job, started_at DESC);
GRANT SELECT, INSERT, UPDATE ON ops.job_run TO ledg_app;

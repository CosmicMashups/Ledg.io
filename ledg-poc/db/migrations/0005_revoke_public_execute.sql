-- POC-2 finding: PostgreSQL grants EXECUTE on new functions to PUBLIC. Schema USAGE already blocks API roles,
-- but defend in depth: no function in gl is callable except by explicitly granted roles.
REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA gl FROM PUBLIC;
ALTER DEFAULT PRIVILEGES IN SCHEMA gl REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;
GRANT EXECUTE ON FUNCTION gl.post_journal(uuid), gl.close_period(uuid), gl.reverse_journal(uuid, date),
  gl.ledger_digest(uuid), gl.verify_chain(uuid, bigint, bytea) TO ledg_app;
GRANT EXECUTE ON FUNCTION gl.journal_hash(gl.journal, bytea) TO ledg_app;  -- called by invoker-rights verify_chain

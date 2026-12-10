\set ON_ERROR_STOP on
\timing on
SET max_parallel_maintenance_workers = 0;
VACUUM (ANALYZE, PARALLEL 0) gl.journal; VACUUM (ANALYZE, PARALLEL 0) gl.journal_line;
-- Variant A2: normalized + account index on lines (for account-ledger queries)
CREATE INDEX idx_line_account ON gl.journal_line (account_id) INCLUDE (journal_id, func_debit, func_credit);
-- Variant B: denormalized report table = lines carrying ledger_id + accounting_date, with the plan's covering index
CREATE TABLE gl.line_b AS
  SELECT l.id, l.legal_entity_id, j.ledger_id, l.account_id, j.accounting_date, l.journal_id, l.func_debit, l.func_credit
  FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id;
CREATE INDEX idx_line_b ON gl.line_b (legal_entity_id, ledger_id, account_id, accounting_date) INCLUDE (func_debit, func_credit);
VACUUM (ANALYZE, PARALLEL 0) gl.line_b;
SELECT pg_size_pretty(pg_relation_size('gl.journal_line')) heap, pg_size_pretty(pg_relation_size('gl.idx_line_account')) idx_account,
       pg_size_pretty(pg_relation_size('gl.idx_line_journal_cover')) idx_cover, pg_size_pretty(pg_relation_size('gl.idx_line_b')) idx_b;

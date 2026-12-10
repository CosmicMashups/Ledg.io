\set ON_ERROR_STOP on
\timing off
SET session_replication_role = origin;
-- Variant A: normalized (as in migration 0001), plus the index a report on journal would need.
CREATE INDEX idx_journal_report ON gl.journal (legal_entity_id, ledger_id, accounting_date) INCLUDE (id) WHERE status = 'posted';
CREATE INDEX idx_line_journal_cover ON gl.journal_line (journal_id) INCLUDE (account_id, func_debit, func_credit);
VACUUM ANALYZE gl.journal; VACUUM ANALYZE gl.journal_line;
SELECT pg_size_pretty(pg_total_relation_size('gl.journal')) AS journal_size, pg_size_pretty(pg_total_relation_size('gl.journal_line')) AS line_size;
SELECT entity_id AS e, ledger_id AS l FROM (SELECT l.legal_entity_id AS entity_id, l.id AS ledger_id FROM gl.ledger l ORDER BY l.name, l.legal_entity_id LIMIT 1) t \gset

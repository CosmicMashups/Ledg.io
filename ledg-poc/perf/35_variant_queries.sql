\pset pager off
SELECT l.legal_entity_id AS e, l.id AS l FROM gl.ledger l ORDER BY l.legal_entity_id LIMIT 1 \gset
SELECT a.id AS acct FROM gl.account a WHERE a.legal_entity_id = :'e' AND a.code = '0001' \gset
\echo '== A2 Q2 account ledger hot acct, one month, top 100 (normalized + account index)'
EXPLAIN (ANALYZE, SUMMARY) SELECT j.accounting_date, j.journal_number, l.func_debit, l.func_credit
 FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id
 WHERE l.account_id = :'acct' AND j.accounting_date BETWEEN '2025-06-01' AND '2025-06-30'
 ORDER BY j.accounting_date, j.journal_number LIMIT 100;
\echo '== A2 Q1 trial balance 2025 (normalized, cover indexes, vacuumed)'
EXPLAIN (ANALYZE, SUMMARY) SELECT l.account_id, sum(l.func_debit), sum(l.func_credit)
 FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id
 WHERE j.legal_entity_id = :'e' AND j.ledger_id = :'l' AND j.status='posted' AND j.accounting_date BETWEEN '2025-01-01' AND '2025-12-31' GROUP BY l.account_id;
\echo '== B Q1 trial balance 2025 (denormalized covering index)'
EXPLAIN (ANALYZE, SUMMARY) SELECT account_id, sum(func_debit), sum(func_credit) FROM gl.line_b
 WHERE legal_entity_id = :'e' AND ledger_id = :'l' AND accounting_date BETWEEN '2025-01-01' AND '2025-12-31' GROUP BY account_id;
\echo '== B Q1b trial balance all time'
EXPLAIN (ANALYZE, SUMMARY) SELECT account_id, sum(func_debit), sum(func_credit) FROM gl.line_b
 WHERE legal_entity_id = :'e' AND ledger_id = :'l' AND accounting_date <= '2026-12-31' GROUP BY account_id;
\echo '== B Q2 account ledger hot acct one month top 100'
EXPLAIN (ANALYZE, SUMMARY) SELECT accounting_date, func_debit, func_credit FROM gl.line_b
 WHERE legal_entity_id = :'e' AND ledger_id = :'l' AND account_id = :'acct' AND accounting_date BETWEEN '2025-06-01' AND '2025-06-30'
 ORDER BY accounting_date LIMIT 100;

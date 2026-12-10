\set ON_ERROR_STOP on
\pset pager off
SELECT l.legal_entity_id AS e, l.id AS l FROM gl.ledger l ORDER BY l.legal_entity_id LIMIT 1 \gset
SELECT a.id AS acct FROM gl.account a WHERE a.legal_entity_id = :'e' AND a.code = '0001' \gset
SELECT a.id AS acct_cold FROM gl.account a WHERE a.legal_entity_id = :'e' AND a.code = '0090' \gset
SELECT count(*) AS lines_for_entity FROM gl.journal_line WHERE legal_entity_id = :'e';
SELECT count(*) AS lines_hot_acct FROM gl.journal_line WHERE account_id = :'acct';

\echo '== Q1 trial balance, full year 2025 (variant A: join journal)'
EXPLAIN (ANALYZE, BUFFERS, SUMMARY) SELECT l.account_id, sum(l.func_debit) d, sum(l.func_credit) c
 FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id
 WHERE j.legal_entity_id = :'e' AND j.ledger_id = :'l' AND j.status = 'posted' AND j.accounting_date BETWEEN '2025-01-01' AND '2025-12-31'
 GROUP BY l.account_id;
\echo '== Q1b trial balance, ALL TIME as of today (opening balances included)'
EXPLAIN (ANALYZE, SUMMARY) SELECT l.account_id, sum(l.func_debit) d, sum(l.func_credit) c
 FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id
 WHERE j.legal_entity_id = :'e' AND j.ledger_id = :'l' AND j.status = 'posted' AND j.accounting_date <= '2026-12-31'
 GROUP BY l.account_id;
\echo '== Q2 account ledger, hot account, one month, ordered, first 100 rows'
EXPLAIN (ANALYZE, SUMMARY) SELECT j.accounting_date, j.journal_number, l.func_debit, l.func_credit
 FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id
 WHERE l.account_id = :'acct' AND j.accounting_date BETWEEN '2025-06-01' AND '2025-06-30'
 ORDER BY j.accounting_date, j.journal_number LIMIT 100;
\echo '== Q2b account ledger, hot account, full year (no limit) = worst case export'
EXPLAIN (ANALYZE, SUMMARY) SELECT j.accounting_date, j.journal_number, l.func_debit, l.func_credit
 FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id
 WHERE l.account_id = :'acct' AND j.accounting_date BETWEEN '2025-01-01' AND '2025-12-31'
 ORDER BY j.accounting_date, j.journal_number;
\echo '== Q3 drill-down: one journal with lines'
EXPLAIN (ANALYZE, SUMMARY) SELECT * FROM gl.journal_line WHERE journal_id = (SELECT id FROM gl.journal WHERE legal_entity_id=:'e' LIMIT 1 OFFSET 1000);

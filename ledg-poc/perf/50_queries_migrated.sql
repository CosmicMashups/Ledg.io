\pset pager off
SELECT l.legal_entity_id AS e, l.id AS l FROM gl.ledger l ORDER BY l.legal_entity_id LIMIT 1 \gset
SELECT a.id AS acct FROM gl.account a WHERE a.legal_entity_id = :'e' AND a.code = '0001' \gset
\echo '== TB 2025'
EXPLAIN (ANALYZE, SUMMARY) SELECT account_id, sum(func_debit), sum(func_credit) FROM gl.journal_line
 WHERE legal_entity_id=:'e' AND ledger_id=:'l' AND accounting_date BETWEEN '2025-01-01' AND '2025-12-31' GROUP BY account_id;
\echo '== TB all time'
EXPLAIN (ANALYZE, SUMMARY) SELECT account_id, sum(func_debit), sum(func_credit) FROM gl.journal_line
 WHERE legal_entity_id=:'e' AND ledger_id=:'l' AND accounting_date <= '2026-12-31' GROUP BY account_id;
\echo '== Account ledger hot acct 1 month top 100'
EXPLAIN (ANALYZE, SUMMARY) SELECT accounting_date, func_debit, func_credit FROM gl.journal_line
 WHERE legal_entity_id=:'e' AND ledger_id=:'l' AND account_id=:'acct' AND accounting_date BETWEEN '2025-06-01' AND '2025-06-30' ORDER BY accounting_date LIMIT 100;
\echo '== Account ledger hot acct full year'
EXPLAIN (ANALYZE, SUMMARY) SELECT accounting_date, func_debit, func_credit FROM gl.journal_line
 WHERE legal_entity_id=:'e' AND ledger_id=:'l' AND account_id=:'acct' AND accounting_date BETWEEN '2025-01-01' AND '2025-12-31' ORDER BY accounting_date;

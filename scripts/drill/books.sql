-- Test books for the restore drill, written as the application role through the same functions the API calls.
-- Variables: :path_file receives the stored document's path.
SELECT gl.create_entity('Drill Company', 'PHP', NULL, NULL) AS entity \gset
SELECT gl.create_fiscal_year(:'entity', 2026, DATE '2026-01-01');
INSERT INTO gl.account(legal_entity_id, code, name, account_type) VALUES (:'entity', '1000', 'Cash', 'asset'), (:'entity', '4000', 'Sales', 'revenue');
SELECT id AS ledger FROM gl.ledger WHERE legal_entity_id = :'entity' \gset
SELECT id AS period FROM gl.accounting_period WHERE ledger_id = :'ledger' AND start_date = DATE '2026-01-01' \gset
SELECT id AS cash FROM gl.account WHERE legal_entity_id = :'entity' AND code = '1000' \gset
SELECT id AS sales FROM gl.account WHERE legal_entity_id = :'entity' AND code = '4000' \gset

BEGIN;
SELECT gen_random_uuid() AS j1 \gset
INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type, description)
  VALUES (:'j1', :'entity', :'ledger', :'period', DATE '2026-01-15', 'manual', 'first sale, "quoted", two
lines');
INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit, txn_credit, func_credit) VALUES
  (:'entity', :'j1', 1, :'cash', 'PHP', 1250.75, 1250.75, 0, 0), (:'entity', :'j1', 2, :'sales', 'PHP', 0, 0, 1250.75, 1250.75);
COMMIT;
SELECT gl.add_attachment(:'entity', :'j1', 'receipt.txt', 'text/plain', 14, sha256(convert_to('drill receipt' || chr(10), 'UTF8'))) AS att \gset
SELECT gl.complete_attachment(:'att');
SELECT gl.post_journal(:'j1');
SELECT gl.close_period(:'period');
SELECT object_path FROM gl.attachment WHERE id = :'att' \gset
\echo PATH=:object_path

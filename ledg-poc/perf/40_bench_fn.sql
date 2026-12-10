CREATE OR REPLACE FUNCTION public.bench_post(p_k int) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE e uuid; l uuid; p uuid; a1 uuid; a2 uuid; j uuid := gen_random_uuid(); amt numeric := 100 + (random()*1000)::int;
BEGIN
  SELECT legal_entity_id, id INTO e, l FROM gl.ledger ORDER BY legal_entity_id OFFSET (p_k % 3) LIMIT 1;
  SELECT id INTO p FROM gl.accounting_period WHERE ledger_id = l AND start_date = '2026-06-01';
  SELECT id INTO a1 FROM gl.account WHERE legal_entity_id = e AND code = '0001';
  SELECT id INTO a2 FROM gl.account WHERE legal_entity_id = e AND code = '0002';
  INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type) VALUES (j, e, l, p, '2026-06-15', 'bench');
  INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit) VALUES (e, j, 1, a1, 'PHP', amt, amt);
  INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_credit, func_credit) VALUES (e, j, 2, a2, 'PHP', amt, amt);
  RETURN gl.post_journal(j);
END $$;

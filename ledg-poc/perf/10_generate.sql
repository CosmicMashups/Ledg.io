-- POC-3 data generation: 3 entities, 7 years (2020-2026), 100 accounts/entity with skew, 5M journals x 2 lines = 10M lines.
-- Loaded as superuser with triggers/FKs bypassed (session_replication_role=replica) - loading speed only; posting under load uses the real post_journal later.
\set ON_ERROR_STOP on
\timing on
SET session_replication_role = replica;
SET synchronous_commit = off;
SET maintenance_work_mem = '512MB';

INSERT INTO gl.legal_entity(id, name, functional_currency)
  SELECT gen_random_uuid(), 'Entity ' || n, 'PHP' FROM generate_series(1,3) n;
INSERT INTO gl.ledger(legal_entity_id, name, is_leading) SELECT id, 'Leading', true FROM gl.legal_entity;
CREATE TEMP TABLE ent AS SELECT row_number() OVER (ORDER BY e.name) - 1 AS k, e.id AS entity_id, l.id AS ledger_id
  FROM gl.legal_entity e JOIN gl.ledger l ON l.legal_entity_id = e.id;
INSERT INTO gl.account(legal_entity_id, code, name)
  SELECT entity_id, lpad(n::text, 4, '0'), 'Acct ' || n FROM ent, generate_series(1,100) n;
CREATE TEMP TABLE acct AS SELECT legal_entity_id AS entity_id, (code::int - 1) AS n, id FROM gl.account;
CREATE UNIQUE INDEX ON acct(entity_id, n);

INSERT INTO gl.accounting_period(legal_entity_id, ledger_id, fiscal_year, start_date, end_date, status)
  SELECT entity_id, ledger_id, extract(year FROM m)::int, m::date, (m + interval '1 month - 1 day')::date,
         CASE WHEN m >= '2026-01-01' THEN 'open' ELSE 'closed' END
  FROM ent, generate_series('2020-01-01'::date, '2026-12-01'::date, interval '1 month') m;
CREATE TEMP TABLE per AS SELECT id, legal_entity_id, start_date FROM gl.accounting_period;
CREATE INDEX ON per(legal_entity_id, start_date);

CREATE TEMP TABLE jn AS
  SELECT g AS no, (g % 3)::int AS k,
         ('2020-01-01'::date + (random() * 2555)::int) AS d
  FROM generate_series(1, 5000000) g;

INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, series, journal_number, accounting_date, status, source_type, posted_at)
  SELECT gen_random_uuid(), e.entity_id, e.ledger_id, p.id, 'GJ', (j.no / 3)::bigint + 1, j.d, 'posted', 'manual', j.d::timestamptz
  FROM jn j JOIN ent e ON e.k = j.k
  JOIN per p ON p.legal_entity_id = e.entity_id AND p.start_date = date_trunc('month', j.d)::date;
SELECT count(*) AS journals FROM gl.journal;

-- Each journal: debit one skewed account, credit another. Amount deterministic from the journal number.
-- (journal_number is not unique here; join on a rank instead)
CREATE TEMP TABLE jr AS SELECT id, legal_entity_id, ledger_id, accounting_date, row_number() OVER () AS rn FROM gl.journal;
INSERT INTO gl.journal_line(legal_entity_id, ledger_id, accounting_date, journal_id, line_no, account_id, txn_currency, txn_debit, txn_credit, rate, func_debit, func_credit)
  SELECT j.legal_entity_id, j.ledger_id, j.accounting_date, j.id, s.line_no, a.id, 'PHP',
         CASE s.line_no WHEN 1 THEN amt ELSE 0 END, CASE s.line_no WHEN 2 THEN amt ELSE 0 END, 1,
         CASE s.line_no WHEN 1 THEN amt ELSE 0 END, CASE s.line_no WHEN 2 THEN amt ELSE 0 END
  FROM jr j
  CROSS JOIN LATERAL (SELECT (1 + (j.rn * 7919) % 100000) / 100.0 AS amt, floor(100 * power(random(), 3))::int AS skew) x
  CROSS JOIN (VALUES (1),(2)) s(line_no)
  JOIN acct a ON a.entity_id = j.legal_entity_id AND a.n = ((x.skew + (s.line_no - 1) * 37) % 100);
SELECT count(*) AS lines FROM gl.journal_line;

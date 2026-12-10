# POC-1 results (partial) — 2026-12-09

Environment: PostgreSQL 16 (Docker, local), .NET 8, Npgsql 8, direct connection, no pooler.
Run: `LEDG_POC_PG=... LEDG_POC_RACE_ITERATIONS=500 dotnet test` — 3 consecutive runs, 8/8 passed each.

| Test | Result | Notes |
|---|---|---|
| 1.1 balanced posts, numbered | PASS | |
| 1.2 unbalanced rejected | PASS | by deferred constraint trigger; journal stays draft |
| 1.4 immutability | PASS | app role: 42501 on UPDATE/DELETE/TRUNCATE; owner: blocked by triggers (P0001) incl. TRUNCATE |
| 1.5 reversal | PASS | original unchanged, 2nd reversal -> 23505, closed period -> next open period |
| 1.6 idempotency | PASS | 100 concurrent, exactly 1 journal (unique source key, no policy version) |
| 1.7 numbering | PASS | 50 concurrent posters, contiguous 1..50 |
| 1.8 close-vs-post race | PASS (500 iterations x 3) | First run failed due to test artefact: `now()` is transaction-start time; fixed with `clock_timestamp()`. Plan target is 10,000 iterations - NOT yet met |
| 1.9 wrong-entity account | PASS | 23503 FK violation |

Not yet done: 1.3 fault injection, 1.10 kill -9, POC-1b (multi-currency + per-currency balance rule), POC-1c (hash chain), 10k race iterations.
Known limits: owner role can still disable triggers (accepted; tamper evidence is POC-1c). Single-statement-per-connection tests, no pooler (that is POC-2). Numbering policy is a PLACEHOLDER pending CPA.

## Update — 1.3, 1.10, POC-1b (same day)
Run: 14 tests, 3 consecutive runs (race iterations 1000), 14/14 passed each.

| Test | Result | Notes |
|---|---|---|
| 1.3 fault injection | PASS | backend killed after each of 4 statements of a posting transaction: zero journal/line rows, counter unchanged |
| 1.10 kill storm | PASS | 150 posters retrying while ledg_app backends were terminated at random: 150 posted, numbers 1..150 contiguous, counter = 150, exactly one audit row per post. Simulates a killed API process as a dropped connection; a real process kill was not exercised |
| 1b.1 in-memory property | PASS | 100,000 random journals (USD/JPY/EUR, 1-2 currency groups, 8-dp rates): functional balanced, each currency group balanced, residual <= 0.005 x lines. Seeded (12345) |
| 1b.2 allocation | PASS | 100,000 largest-remainder splits sum exactly |
| 1b.3 db | PASS | 2,000 random multi-currency journals post; all balance in functional basis |
| 1b.4 db | PASS | balanced-in-PHP-but-not-USD journal rejected ("unbalanced in USD") |

Test-harness defects found and fixed (not ledger defects): `now()` vs `clock_timestamp()` (1.8); killed pooled connections leaking across tests (needs ClearAllPools); assertions scoped to the whole shared database.
Schema addition: migration 0002 (per-currency balance in deferred trigger, rate > 0, translation-consistency CHECK with PLACEHOLDER 0.005 tolerance, rounding lines excluded from per-currency groups).

Still open: POC-1c hash chain; 10,000-iteration race (1,000 done); currency scale enforcement per currency in DB (JPY 0 dp is only respected by the generator); CPA approval of rounding account/tolerance and numbering.

## Update — POC-1c hash chain
Migration 0003: per-ledger chain (`chain_seq`, `prev_hash`, `row_hash`, `gl.ledger_chain` head row), computed inside `post_journal` (sha256 over previous hash + header + ordered lines; lock order journal, period, counter, chain), `gl.verify_chain`, `gl.ledger_digest`.
Full suite: 20 tests, 2 consecutive runs.

| Test | Result | Notes |
|---|---|---|
| 1c.1 untouched chain + reversal | PASS | |
| 1c.2 owner edits a line (triggers disabled) | PASS | detected `ROW_MODIFIED` at the exact seq |
| 1c.3 owner edits journal header | PASS | detected |
| 1c.4 owner deletes a middle journal | PASS | detected `GAP` |
| 1c.5 owner truncates the tail AND rewrites the chain head | PASS | internal verify says OK (as expected); the **external digest** detects it -> the exported (seq, hash) pair is mandatory, not optional |
| 1c.6 60 concurrent posters, two series | PASS | one contiguous chain, verifies |

Findings: (1) the chain only gives tamper *evidence*; it does not stop an owner. (2) Tail truncation is invisible without an externally stored digest — digest export at every period close must be a requirement (NFR-SEC-X003). (3) The chain serialises posting per ledger (already serialised per series); throughput cost not yet measured — measure in POC-3. (4) The hash covers header + lines, not `description`/audit rows; deciding the covered field set is a design decision for the ADR. Not tested: verifier runtime on 10M rows; hash-input stability across PostgreSQL major versions (numeric/timestamp text formats) — must be covered by a golden-vector test before production.

## POC-2 (local part) — 2026-12-09
Migrations 0000 (emulated Supabase roles, POC only) and 0004 (insert guard). Full suite 27/27, two runs. Docker Postgres restarted with max_connections=400 (test 1.6 opens 100 connections; default 100 caused a 53300 flake, a harness limit not a ledger defect).

| Test | Result | Notes |
|---|---|---|
| 2.1a privilege audit | PASS | anon/authenticated/service_role/PUBLIC: no USAGE on gl, no table privileges |
| 2.1b public-schema hazard | PASS | a table in `public` IS readable by anon (demonstrated); gl is not (42501) |
| 2.2a ledg_app cannot DDL / disable triggers / set replication_role / replace post_journal | PASS | self-GRANT is a no-op (2.2a2) |
| 2.2b / 2.2c | FOUND + FIXED | ledg_app (INSERT on gl.journal) could insert a journal directly as 'posted' or forge chain/hash columns, bypassing numbering/period/chain. Fixed by migration 0004 insert-guard trigger; now rejected |
| 2.4 session-state leak | PASS | Npgsql default reset: no leak; NoResetOnClose: plain SET leaks to next borrower; set_config(...,true) (SET LOCAL) never leaks -> rule: tenant/entity context only via transaction-local settings |

NOT done (need a real Supabase project): 2.1 against the real Data API, 2.3 pooler modes (transaction mode vs prepared statements/advisory locks/SET LOCAL), 2.5 pooled-connection limits, 2.6 verify the believed default grants. The emulated roles are an assumption.

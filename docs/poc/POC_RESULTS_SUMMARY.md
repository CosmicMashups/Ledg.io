# POC results summary (2026-12-09)
Detail lives in `ledg-poc/results/` (POC-1.md, POC-3.md, POC-4.md, POC-5.md (private), POC-6.md, POC-2-supabase.md). All code is throw-away spike code in `ledg-poc/`. 38 automated tests pass (PostgreSQL 16 in Docker, plus one run against a real Supabase project).

| POC | Verdict | What it proved | What it did not prove |
|---|---|---|---|
| 1 / 1b / 1c ledger core, multi-currency, hash chain | **Pass** (local) | Balance, immutability, idempotent posting, gapless numbering, period-close race (1,000 iterations x 3), fault injection, 100,000 random multi-currency journals, tamper evidence | 10,000-iteration race (1,000 run); real OS process kill; hash stability across PostgreSQL versions; verifier at 10M rows; all policies (rounding, numbering, tolerance) are placeholders pending a CPA |
| 2 isolation, roles, pooling | **Pass with 3 fixes** | Real Supabase: new `public` tables not granted to API roles but new `public` functions are; `gl` schema unreachable; transaction pooler leaks plain `SET`; session pooler does not. Fixed: direct-insert bypass (0004), PUBLIC EXECUTE on functions (0005/0006) | Data API over HTTP; pooler under load; pool limits (free tier max 60 connections); full suite on Supabase |
| 3 volume | **Pass after a schema change** | At 10M lines a join-based trial balance took 1.8-4.4 s (misses 2 s target); lines carrying ledger and date with a covering index: 0.4-0.8 s; no balance table needed at launch; ~300-800 posts/s | Target hosting tier, cold cache, concurrent read load, p95; workload model is an assumption |
| 4 worker, inbox/outbox | **Pass, 2 gaps** | 10,000 deliveries, 1,675 injected crashes: zero lost, zero duplicated effects, gapless numbers, at-least-once outbox with exactly-once effect | Real host, DB restart, real kill -9; gaps: out-of-order delivery, no way to discard a draft journal |
| 5 source contracts | **Pass at SQL level** | Content-hash snapshot-diff detects every real change once and ignores no-ops; `updated_at` fails both ways; payment signal = request `paid`; HRIS recreated period = new run id; both apps share one database | C# adapter, volume cost, RLS/frontend write paths; results are per migrations, not production |
| 6 hosting | **Paper only** | API as container function and worker as Daemon both appear possible on Vercel Pro, both beta | 7-day soak, cost per customer, Philippines latency, Daemon static IPs |

## Decisions the evidence supports (apply to PLAN/ARCHITECTURE at G1)
1. Denormalize `ledger_id` and `accounting_date` onto journal lines with a composite FK guard (ADR-012); no balance table at launch.
2. Ledger in a non-exposed schema, no functions in `public`, all privileges explicit; entity context only via transaction-local settings (ADR-007).
3. Hash chain plus a mandatory external digest at each period close (NFR-SEC-X003).
4. Inbox/outbox with leases, idempotency by source key and content hash (ADR-013); draft-discard state and source sequence number to be added.
5. Content-hash snapshot-diff with full-id-set comparison for deletes (ADR-019); payment from request status, recognition from PO approval pending CPA.
6. Supabase via the IPv4 shared pooler from Vercel; direct-to-storage uploads (ADR-015 stays validation-required).

## Open gates (need people, not code)
CPA and tax practitioner (D10); Vercel Pro soak and cost; real production schema dump and the non-PHP usage count (DEC-024); Supabase Data API and pooler-load checks; rerun performance on the target tier.

## Honest caveats
Seven harness defects were found and fixed along the way (none in the ledger logic), but passing tests were written by the same author as the SQL. Perf numbers are single local runs. Several fixes were found only because tests existed (e.g. PUBLIC EXECUTE), which suggests further holes remain: an independent review of the SQL is advisable before Gate G1.

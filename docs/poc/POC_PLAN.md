# Ledg.io Proof-of-Concept Plan (Gate G1/G2 evidence)

**Status:** PROPOSED · v0.1 · 2026-12-09 · Inputs: `DECISIONS_G0.md`, `reviews/pre-implementation/ARCHITECTURE_REVIEW.md` §AR-027, `IMPLEMENTATION_READINESS.md` §7.2.
**Purpose:** produce written evidence that unblocks ADR acceptance. POCs are **throw-away spikes** in a separate repo/folder (`ledg-poc/`), never the production schema. Nothing here needs a CPA except where marked; use *placeholder* policies (clearly labelled) so no accounting treatment is invented.
**Constraint:** solo developer. Durations are assumptions (INFERENCE), not estimates from evidence; treat as time-boxes, stop and report when exceeded.

## 1. Order and dependencies

```
POC-6 hosting check (docs only, 0.5 d)  ─┐
POC-1 ledger core ──► POC-1b multi-currency ──► POC-3 volume
POC-2 isolation & roles (needs DB platform choice)
POC-4 worker/inbox (needs POC-1 posting path)
POC-5 source contracts (needs prod schema export, DEC-023)
```
Start with **POC-6 (paper) and POC-1 in parallel**; POC-2 as soon as a Supabase project exists. POC-5 waits on source access.

## 2. Shared setup (day 0, ≤ 1 day)

| Item | Decision |
|---|---|
| Stack | .NET (LTS), Npgsql, EF Core for mapping only, xUnit, Testcontainers for PostgreSQL, FsCheck (property tests), DbUp or Flyway for SQL-first migrations |
| Database | Local PostgreSQL via Testcontainers for POC-1/3/4; a **real throw-away Supabase project** for POC-2/6 (own project, ADR-030) |
| Roles from day 0 | `ledg_owner` (migrations), `ledg_app`, `ledg_worker`, `ledg_report`; create `anon`/`authenticated` equivalents in test DB |
| Schema namespace | `gl`, `integ`, `audit` (non-public) |
| Evidence output | One markdown report per POC in `ledg-poc/results/POC-n.md`: setup, commands, raw numbers, pass/fail table, decision it supports |

## 3. POC-1 — Ledger core (≈ 5–7 days) → unblocks ADR-010, 012, 022a, 024

**Question:** Can PostgreSQL + a single posting path guarantee balance, immutability, idempotency, numbering and period control under concurrency?

Minimal schema: `legal_entity`, `ledger` (leading), `account` (composite FK to entity), `accounting_period`, `journal`, `journal_line` (with `legal_entity_id`, `ledger_id`, transaction currency, amount, rate, functional amount), `number_counter`, `audit_event`, `source_posting` (unique active source key).

| # | Test | Pass criterion |
|---|---|---|
| 1.1 | Balanced journal posts | Header + lines committed, number assigned |
| 1.2 | Unbalanced rejected | Rejected by C# and by the DB constraint trigger when C# is bypassed |
| 1.3 | Atomicity | Fault injected after each statement leaves no partial rows (loop all injection points) |
| 1.4 | Immutability | `ledg_app` UPDATE/DELETE/TRUNCATE on posted rows fails; owner-disabled-trigger attempt documented (accepted risk → hash chain POC-1c) |
| 1.5 | Reversal | Original row bytes unchanged; one reversal max; reversal in closed period lands in next open period |
| 1.6 | Idempotency | 100 concurrent posts of one source key → exactly 1 journal; replay with a *different policy version* → no second active posting (FR-INT-X001) |
| 1.7 | Numbering | 50 concurrent posters → unique, strictly ordered numbers per (entity, ledger, series, year); gap behaviour after rollback documented for both modes |
| 1.8 | Period race | ≥ 10,000 interleaved close-vs-post runs; zero journals posted into a closed period |
| 1.9 | Entity integrity | Line referencing another entity's account fails with FK violation |
| 1.10 | Recovery | `kill -9` of the API during posting and DB restart: no partial state, retry succeeds once |

**POC-1b — multi-currency (≈ 3 days; *required now* because multi-currency is a launch decision):**
- Property test (≥ 100,000 random cases) over amounts/rates/scales (PHP 2 dp, JPY 0 dp, USD 2 dp, rate scale 8 dp): every committed journal balances in functional currency **and** per transaction-currency group; residual lands on an explicit rounding line.
- Allocation test: splitting an amount N ways always sums exactly.
- Uses a **placeholder rounding policy** (half-up, designated account); the real policy needs the CPA.

**POC-1c — tamper evidence (≈ 1 day, optional):** hash chain per ledger plus verifier; modifying a row as owner is detected.

**Decisions it informs:** posting path (DB function vs single transaction), `NUMERIC(19,4)`/`(19,8)` scale, counter-row numbering throughput, whether `SECURITY DEFINER` posting function is needed.

## 4. POC-2 — Isolation, roles and pooling (≈ 3 days) → unblocks ADR-007, 011, 017, 026

Run against the **real Supabase project** with the intended connection string(s).

| # | Test | Pass criterion |
|---|---|---|
| 2.1 | Exposure | Using the public anon key against the project's Data API: zero ledger tables readable/writable; `anon`/`authenticated` hold zero privileges on `gl`/`integ`/`audit` (SQL privilege audit query saved as a CI check) |
| 2.2 | Role separation | App runtime credentials cannot DDL, disable triggers, or UPDATE/DELETE/TRUNCATE journals; owner credentials absent from app config |
| 2.3 | Pooler modes | Run POC-1 tests 1.6–1.8 over each available mode (direct, session pooler, transaction pooler); record which break (session advisory locks, prepared statements, `SET`) |
| 2.4 | Session-state leak (only if RLS is trialled) | 1,000 interleaved requests with per-request `SET LOCAL` show no leakage; plain `SET` demonstrated unsafe |
| 2.5 | Connection budget | Pool max × instances ≤ platform limit with headroom; documented formula |
| 2.6 | Platform facts | Written answers: PITR availability and tier, regions (incl. nearest to the Philippines), role attributes of the default owner role, backup coverage of Storage |

**Decision it informs:** accept or reject Supabase (ADR-007); direct vs pooled connection; whether RLS is worth adding.

## 5. POC-3 — Volume and reporting (≈ 2 days) → ADR-012 projections, NFR-PERF

- Generate 10 M journal lines (1–5 entities, 7 years, realistic account skew) via `COPY`.
- Measure: trial balance for a year, account ledger with date range, drill-down, and a posting insert under load, with the covering index `(legal_entity_id, ledger_id, account_id, accounting_date) INCLUDE (debit, credit)`.
- **Pass:** results recorded against a *proposed* workload model (`NFR-PERF-X001`: seed assumption 1–5 entities, ≤ 25 users, ≤ 20k lines/month/entity). If the TB exceeds the interactive target (assumed 2 s p95), test in-transaction `period_account_balance` upsert and record the contention cost on a hot account.
- **Decision:** whether any balance table is needed at launch.

## 6. POC-4 — Worker and inbox/outbox (≈ 3 days) → ADR-013

- Tables: `inbox_event` with state machine, `outbox_event`, `job_lease`.
- Tests: duplicate delivery; lease expiry; `kill -9` mid-processing; DB restart; max attempts → dead-letter; draft left pending approval across a redeploy; source change while draft pending (supersede).
- **Pass:** zero lost, zero duplicated accounting effects over 10,000 injected events with random faults.
- **Placement:** run the worker in the intended host (see POC-6); if it cannot run durably there, record that.

## 7. POC-5 — Source contracts (≈ 5 days, needs source access) → ADR-019, 028

Prerequisite: a **schema-only dump with RLS policies, grants and triggers** from production Expens.io and HRIS (`pg_dump --schema-only`), loaded into a local copy (no production data).

| # | Mutation via the app's own code paths | Expected |
|---|---|---|
| 5.1 | Approve PO | One expense-event set per PO item, once |
| 5.2 | Edit PO item after approval (`apply_po_item_correction`) | New version detected via content hash; correction item raised |
| 5.3 | Delete draft / cancel payment request | Tombstone candidate exception |
| 5.4 | Pay request / batch release | Payment event once; cascade to all batch items |
| 5.5 | HRIS post → release → void → recreate period | Three state events; new run id reconciled by period |
| 5.6 | Update on `expenses`, `purchase_orders`, `client_invoices` | Record whether `updated_at` moves (answers the trigger-gap finding) |

Also answer from the migrations: collections via PMR payment functions (DEC-020), `payment_requests.expense_id` meaning (DEC-021), non-PHP usage counts (DEC-024, needs a count query on production, no data export).
**Pass:** each mutation yields the expected inbox events exactly once under snapshot-diff with content-hash `source_version`.

## 8. POC-6 — Hosting verification (≈ 0.5 day paper + 2 days soak) → ADR-015

Because Vercel is the owner's working choice, this is a **gate, not a formality**. Answer in writing, citing current vendor documentation and terms (attach dated copies):

| # | Question |
|---|---|
| 6.1 | Can a long-running .NET container (not a function) be hosted? Under which product/plan? |
| 6.2 | Commercial-use eligibility of the plan; cost per customer deployment |
| 6.3 | Maximum request duration, memory/CPU, concurrency, scaling and instance-termination behaviour |
| 6.4 | Can a continuously running worker (or equivalent scheduled execution) run with durability guarantees? Cron granularity and failure semantics |
| 6.5 | Secrets management; network egress/IP stability for DB and source-system allow-lists; IPv4/IPv6 reachability of the chosen DB connection mode |
| 6.6 | Upload/body limits for evidence documents |
| 6.7 | Region proximity to the DB and to the Philippines |
| 6.8 | Soak: run the POC-4 worker ≥ 7 days; count missed leases, restarts, lost work |

**Outcome table:** *API and worker both fit* → keep; *API fits, worker doesn't* → worker on a container host (second vendor); *neither* → move API+worker to a container platform, keep SPA static.

## 9. Deliverables and gate mapping

| Deliverable | Unblocks | Gate |
|---|---|---|
| POC-1/1b/1c report | ADR-010, 012, 022a, 024, 025 | G1 |
| POC-2 report | ADR-007, 011, 017, 026 | G1 + G2 |
| POC-3 report | NFR-PERF-X001 targets, projection decision | G1 |
| POC-4 report | ADR-013 | G3 |
| POC-5 report | ADR-019, 028; DEC-020/021/022/023/024 | G3 |
| POC-6 note + soak | ADR-015 | G4 (and worker placement earlier) |

**Cannot be completed without third parties:** accepting rounding/numbering/FX policy (CPA — not engaged, D10); POC-5 needs source-repo access; POC-2 needs a Supabase project (account owner); POC-6 depends on vendor documentation current at execution time.

## 10. Suggested week plan (assumption, solo)

| Week | Work |
|---|---|
| 0 | Shared setup; POC-6 paper answers; engage CPA/tax practitioner in parallel |
| 1 | POC-1 (1.1–1.10) |
| 2 | POC-1b (multi-currency) and POC-1c; start POC-2 (Supabase project) |
| 3 | Finish POC-2; POC-3 volume |
| 4 | POC-4 worker; start POC-6 soak; request source schema exports |
| 5 | POC-5 source contracts; consolidate reports; update ADRs and PLAN/ARCH batches |

**Stop rule:** if POC-1 fails a *safety* test (1.2, 1.3, 1.6, 1.8, 1.9) the design is revisited before any other work; if POC-2 shows the chosen platform cannot meet 2.1/2.2, ADR-007 falls back to standard managed PostgreSQL.

# POC-4 results — worker and inbox/outbox (2026-12-09)
Environment: local Docker PostgreSQL 16; worker is a throw-away C# simulation (8 concurrent tasks as `ledg_app`, one non-pooled connection per step). NOT run in the intended host (POC-6). Migration 0007; code `WorkerSim.cs`, `InboxOutboxTests.cs`.

| Test | Result | Notes |
|---|---|---|
| 4.1 duplicate delivery | PASS | 50 concurrent deliveries of one snapshot -> 1 row |
| 4.2 source change | PASS | unprocessed old version superseded; after accounting effect -> `needs_review`, no second journal |
| 4.3 lease expiry / dead-letter | PASS | abandoned claims reclaimed after lease; poison -> dead after max attempts |
| 4.4 soak: 10,000 deliveries (8,600 distinct), 8 workers, 6% fault per injection point | PASS | 1,675 crashes/kills injected (crash after claim, mid-transaction, backend killed before commit). Result: 7,900 posted journals = 7,900 posted inbox events, 0 orphans/drafts/duplicates per source key, numbers 1..7,900 gapless, debits = credits, 100 poison dead-lettered, 600 superseded, 300 drafts left pending approval were posted by a fresh worker generation ("redeploy"). Outbox 7,900 rows, all delivered; raw deliveries 8,733 (at-least-once) but consumer effect exactly 7,900 |
| 4.5 out-of-order delivery | KNOWN GAP | characterization test: the last-arrived version wins, not the newest |

## Findings
1. Crashed attempts consume `attempts`; a crash-looping event is a poison pill and dead-letters (intended), but retry budget and crash tolerance must be tuned together (soak needed max_attempts=12 at 17% per-attempt crash rate; 3 dead-lettered good events otherwise).
2. **Out-of-order delivery is unsafe**: needs a source sequence / `updated_at` in the contract and "ignore older than applied" logic (FR-INT-016, ADR-019).
3. **No mechanism to discard a draft journal.** A superseded event that already created a draft leaves an orphan draft holding the source key; need a `discarded` journal state or an owner-only void function (not tested here: supersede was only applied to unprocessed events).
4. Source change after posting or while pending approval -> `needs_review` (human decision: reversal + repost), as designed.
5. Dispatcher redelivers after a fault between send and mark; consumers must be idempotent by outbox id (demonstrated).

## Not tested
DB restart / failover mid-run; `kill -9` of a real OS process (simulated with `pg_terminate_backend` and abandoned claims); worker in Vercel or any production host (POC-6); throughput limits; lease clock skew (uses DB clock only); multi-entity/ledger contention; approval workflow beyond a single status.

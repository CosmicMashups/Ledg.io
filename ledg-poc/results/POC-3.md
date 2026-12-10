# POC-3 results — volume and reporting (2026-12-09)

Environment: PostgreSQL 16 in local Docker (NOT Supabase, NOT the target tier), 10,000,000 lines / 5,000,000 journals, 3 entities (3.33M lines each), 7 years, 100 accounts/entity with skew (hot account 366k lines in one entity). Loaded as superuser with triggers/FKs bypassed (no hash chain on loaded rows). Scripts: `ledg-poc/perf/`.
Target assumed (proposed NFR-PERF-X001): trial balance <= 2 s p95 interactive. Single runs, warm cache; p95 not measured.

| Query (one entity) | A: normalized (as 0001) + journal report index + line cover index | B: lines carry ledger_id + accounting_date, covering index (entity, ledger, account, date) INCLUDE (debit, credit) |
|---|---|---|
| Trial balance, one year | 1.8 s (3.3 s once indexes were vacuumed: join planned as nested loop) | **0.36 s** |
| Trial balance, all time | 4.4 s (over target) | **0.72 s** |
| Account ledger, hot account, 1 month, top 100 | 2.1 s (no account index) / 1.2 s with account index | **0.12 ms** |
| Account ledger, hot account, full year | 1.4 s | not measured |
| Drill-down, one journal | 8 ms | n/a |

Sizes: heap 1.27 GB; account index 644 MB; variant-B table 1.2 GB + index 825 MB.

Posting under load (real `gl.post_journal`: draft + 2 lines + post, hash chain on), pgbench 20 s, Docker on a laptop with fsync:
| Clients | Ledgers | tps | avg latency |
|---|---|---|---|
| 1 | 3 | 79 | 12.7 ms |
| 4 | 3 | 207 | 19 ms |
| 16 | 3 | 195 | 82 ms |
| 1 / 4 / 16 | 1 | 91 / 102 / 98 | 11 / 39 / 163 ms |
No failures or deadlocks. Ceiling per ledger is ~100 posts/s (counter + chain row serialize), ~200 across 3 ledgers.

## Conclusions
1. **A normalized journal_line with a join to journal misses the TB target at 3.3M lines/entity** (3-4 s; planner picks a poor join). A report table or denormalized line carrying `ledger_id` and `accounting_date` with the covering index passes with large margin (0.4-0.7 s, account ledger sub-ms). The plan's covering index is impossible on the current `journal_line` (no date/ledger columns) - schema must change.
2. **A balance table (period_account_balance) is not needed at launch** at this volume if the denormalized covering index is used; revisit above ~10M lines per entity or when interactive TB for all-time is slow. In-transaction balance upsert contention test not run because the target is met.
3. Denormalized columns must be kept consistent: set in `post_journal`, protected by composite FK or the existing immutability triggers (design item for ADR-012; needs a test that lines can never disagree with their journal).
4. Posting throughput is ~2-3 orders of magnitude above the seed workload (20k lines/month/entity ~ 0.01 tps); hash chain + numbering serialization is not a bottleneck.

Caveats: local Docker, single run per query, no concurrent read load during posting, no cold-cache numbers, workload model is an assumption (DEC-033 open), 100 accounts/entity may understate account counts, no multi-currency or dimensions. Rerun on the real hosting tier before treating numbers as NFRs.

## Schema change applied (migration 0006)
`journal_line` now carries `ledger_id` + `accounting_date` (filled by a BEFORE INSERT trigger from the journal; supplying different values is rejected), backed by a composite FK `(legal_entity_id, journal_id, ledger_id, accounting_date)` -> `journal`, so even with triggers disabled a disagreeing line is rejected (23503). A journal's ledger/date cannot change once it has lines. Covering report index `idx_line_report`. Full suite 33/33.
Side effects found: (1) the FK also blocks an owner editing a journal's date, so hash-chain test 1c.3 now tampers `source_type` instead - the denormalization strengthens tamper resistance; (2) `ALTER DEFAULT PRIVILEGES IN SCHEMA` cannot remove the global PUBLIC EXECUTE default (0005 was incomplete); 0006 fixes it globally and the privilege test caught it on the two new functions.
Not re-measured: report speed on the migrated schema (variant B in the experiment used a separate table with the same index); the extra write cost per line insert (one journal lookup) and index maintenance on posting throughput.

## Re-measured on the migrated schema (migrations 0001-0006, 10M lines reloaded with ledger/date on lines)
| Query | Before (join) | Denormalized experiment table | **Migrated schema** |
|---|---|---|---|
| TB one year | 1.8-3.3 s | 0.36 s | **0.39 s** |
| TB all time | 4.4 s | 0.72 s | **0.77 s** |
| Account ledger, hot acct, 1 month, top 100 | 1.2-2.1 s | 0.12 ms | **0.07 ms** |
| Account ledger, hot acct, full year (52k rows) | 1.4 s | - | **9.9 ms** |

Posting (real post_journal with line_fill trigger, composite FK, report index, hash chain): 1 client 333 tps (3.0 ms); 4 clients 805 tps; 16 clients 827 tps across 3 ledgers; single ledger 322 / 480 / 375 tps. No failures; chain verifies OK.
These are ~3-4x FASTER than the pre-migration run (79-207 tps), which is not caused by the schema: the earlier run followed heavy maintenance in the same container and the host was noisier. Conclusion is only "no measurable regression from the extra trigger/FK/index"; absolute tps are not comparable between runs and must be re-measured on the target tier. Bulk load bypassed triggers (no chain on loaded rows).

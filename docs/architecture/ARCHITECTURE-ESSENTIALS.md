# Ledg.io — Architecture Essentials

> **Purpose:** Concise, implementation-facing summary of the current architectural baseline.  
> **Status:** Working baseline, 2026-12-09.  
> **Full reference:** [`ARCHITECTURE.md`](./ARCHITECTURE.md)

## 1. The system in one sentence

Ledg.io is a dedicated-deployment, multi-entity accounting system built as a modular monolith, with PostgreSQL as its relational system of record and one trusted accounting engine through which every native, manual, imported, and integrated transaction must pass.

## 2. Current technology direction

| Layer | Current direction | Status |
|---|---|---|
| Web application | React + TypeScript + Vite SPA | Confirmed (D6, ADR-005) |
| Backend API | ASP.NET Core / C# | Recommended |
| Data access | EF Core + Npgsql, with explicit PostgreSQL SQL where needed | Recommended |
| Database | PostgreSQL; Supabase-hosted PostgreSQL is the initial candidate | PostgreSQL confirmed; Supabase recommended, validate limits |
| API contract | Versioned REST | Proposed |
| Background work | Durable PostgreSQL-backed inbox/outbox + worker | Required direction; hosting TBD |
| Deployment | Dedicated customer environment; Vercel container is a candidate | Dedicated deployment confirmed; Vercel requires validation |
| Identity | Supabase Auth in Ledg's own project (login only); Ledg does authorisation | Confirmed 2026-12-10; validation required |
| Migrations | Gated release step; one authoritative migration history | Gated step recommended; SQL-first vs EF TBD |

Do not interpret recommended technologies as proof of production readiness. Verify hosting contracts, commercial terms, worker execution, connection pooling, and operational limits before committing.

## 3. Non-negotiable architecture rules

1. **One posting engine.** Native, manual, imported, and integrated transactions use the same accounting validation and posting pipeline.
2. **Ledger authority.** Only the trusted accounting service/database boundary may post to the GL. Integration adapters never write posted journals directly.
3. **Double-entry.** Every posted journal balances in the legal entity's functional currency.
4. **Atomic posting.** Journal header, lines, posting state, source link, and required audit/outbox records commit atomically.
5. **Immutability.** Posted journals cannot be edited or deleted through normal application operations. Correct with reversal or adjustment.
6. **Idempotency.** Duplicate commands/events cannot create duplicate accounting effects. Enforce with database uniqueness/locking, not only application checks.
7. **Period control.** Accounting date, period status, and authorization are checked server-side and protected at the database boundary where practical.
8. **Precision.** Use .NET `decimal` and PostgreSQL `NUMERIC`; never binary floating point for authoritative money. Serialize money as strings where JavaScript precision could be lost.
9. **Auditability.** Every posting is traceable to a stable source ID or documented manual origin. Audit history is append-only for normal app roles.
10. **Reconciliation.** Subledger control balances reconcile to GL; cached balances and reports are rebuildable from posted journal lines.
11. **Least privilege.** No service-role key or privileged DB credential in the browser. Scope access by organization and legal entity.
12. **Durable work.** No fire-and-forget financial tasks, process-local queues, or reliance on a request staying alive. Persist work before dispatch.

## 4. Canonical posting flow

```text
Receive command/event
  → authenticate and authorize entity scope
  → validate source identity and idempotency key
  → normalize data and resolve mappings
  → validate accounting date and open period
  → resolve policy, COA, tax, currency, and dimensions
  → build draft journal
  → validate balance, evidence, and domain rules
  → apply approval / segregation-of-duties controls
  → atomically post journal + source link + audit + outbox
  → asynchronously update projections and deliver events
```

No module or adapter may skip this flow to insert directly into posted journal tables.

## 5. Application boundaries

- **React SPA client:** UI, user input, convenience validation, API calls. No authoritative posting logic or privileged database access.
- **ASP.NET Core API/Application:** authentication, authorization, use cases, accounting orchestration, approvals, policy resolution, period checks, posting commands, stable API errors.
- **Domain:** accounting concepts, invariants, and state transitions; framework-independent.
- **Infrastructure:** EF Core/Npgsql, SQL, storage, and external adapters. Does not own accounting policy.
- **Worker:** durable inbox/outbox delivery, imports, exports, reconciliation, scheduled work; restart-safe and idempotent.
- **PostgreSQL:** authoritative persistence plus constraints, uniqueness, locking, grants, RLS, and immutability protections.

Start as a modular monolith. Do not introduce microservices without a concrete scaling, isolation, or ownership requirement.

## 6. Integration boundary

```text
Expens.io / HRIS / other source
  → scoped read-only view/RPC or approved source outbox
  → Ledg.io inbox
  → source adapter + mapping
  → canonical accounting command
  → posting engine
  → immutable journal + audit + result
```

- Delivery is at least once; idempotency provides one accounting effect.
- Preserve source UUIDs and immutable identifiers; document numbers can be reused.
- Store source version, payload snapshot/reference, receipt time, processing status, and errors.
- Support retry/backoff, dead-letter review, controlled replay, tombstones, reversals, and reconciliation.
- Never expose source-system service-role credentials in the browser.

### Expens.io facts and caveats

- Expens.io is an operational procurement/project-cost system, not a general ledger; it has no COA or double-entry ledger.
- PO approval creates expense rows before receipt/payment in the documented flow; receipt updates inventory/received quantities.
- `expense_categories` require mapping to Ledg.io GL accounts.
- Recognition timing, VAT/withholding treatment, project/cost-center mappings, master-data ownership, collections evidence, and reversal behavior are not approved yet.
- Prefer a dedicated read-only view/RPC or explicit outbox contract. Verify production schema, grants, RLS, triggers, and migration state first.

### HRIS facts and caveats

- Payroll calculations occur in the browser and are snapshotted; posted `hris_payroll_runs` and `hris_payroll_items` are the documented source of truth.
- `posted` is the liability-recognition candidate; `released` creates payslip notifications and does not prove bank payment.
- `voided` reverses HRIS-side effects; Ledg.io must create its own accounting reversal subject to period rules.
- Minimize employee-level detail and never transfer government identifiers unless strictly required.
- Payroll mappings, accrual timing, remittance ownership, and payment evidence require CPA/business approval.

## 7. Database and deployment guardrails

- PostgreSQL is confirmed; Supabase-hosted PostgreSQL is the current recommended platform.
- Use a non-bypass application DB role and meaningful organization/entity isolation. RLS is defence in depth, not the sole authorization layer.
- Do not repeat a `BYPASSRLS` role with no RLS policies.
- Use explicit SQL for PostgreSQL-specific constraints, advisory locks, row locks, partial unique indexes, triggers, and RLS where EF abstractions are insufficient.
- Choose one migration history. Run migrations as a gated deployment step, never automatically on every cold start.
- Npgsql pools are per process. Budget total connections across all API and worker instances; load-test against the actual Supabase pooler.
- Vercel container hosting is a candidate, not yet an approved production decision. Verify current runtime contract, plan/commercial eligibility, request lifecycle, limits, worker suitability, and costs.
- Do not rely on in-memory cache/queues for financial state or durable work.
- Define and test backup restoration, not just backup creation.

## 8. Required engineering tests

Critical database behavior must run against real PostgreSQL (Testcontainers or equivalent), not only mocks.

- Balanced journal accepted; unbalanced journal rejected.
- Header and lines post atomically; injected failure leaves no partial posting.
- Posted journal mutation/deletion rejected; reversal preserves original.
- Concurrent duplicate source events produce one accounting effect.
- Period close and entity authorization hold under concurrency.
- RLS/grants prevent cross-organization and cross-entity access using the real application role/pooler setup.
- Outbox delivery survives worker restart, lease expiry, retries, and duplicate delivery.
- Migrations succeed against a clean database and preserve required policies/triggers/constraints.
- Subledger totals reconcile to GL; projections rebuild from journal lines.

## 9. Decisions still open

| Topic | Status / next action |
|---|---|
| Identity provider and JWT validation | Decided: Supabase Auth, own project (ADR-003). Verify key rotation, MFA claim, revocation. |
| Vercel container hosting and worker execution | Validate current platform contract and operational limits. |
| Supabase production tier, pooler mode, connection budget | Validate and load-test. |
| EF migrations vs SQL-first migrations | Choose one authoritative migration history. |
| RLS/session context/database role model | Design and prove with real pooled connections. |
| Object storage provider and upload flow | TBD. |
| Expens.io source ownership, event delivery, recognition and mappings | TBD; verify source and obtain CPA approval. |
| HRIS payroll mapping, accrual timing and disbursement evidence | CPA/business validation required. |
| Multi-book, functional currency, FX, consolidation | TBD. |
| Physical schema, API routes, worker hosting, monitoring and recovery targets | TBD. |

## 10. Implementation order

1. Confirm accounting policies, recognition rules, and first customer/use case.
2. Build the PostgreSQL journal-posting proof of concept: balance, atomicity, immutability, reversal, idempotency, concurrency.
3. Prove organization/entity isolation with the intended DB role, RLS, grants, and pooler.
4. Establish the modular monolith, API contracts, migration pipeline, and real-PostgreSQL test harness.
5. Implement durable inbox/outbox processing and failure recovery.
6. Build core GL, periods, COA, approvals, and audit before broad subledger expansion.
7. Add AP/AR/cash and reporting with reconciliation controls.
8. Add Expens.io and HRIS adapters only after source contracts and accounting mappings are approved.
9. Add tax/compliance, fixed assets, inventory, multi-currency, consolidation, and industry extensions in governed phases.

---

For rationale, alternatives, system diagrams, integration details, and the full decision register, see [`ARCHITECTURE.md`](./ARCHITECTURE.md).

# Ledg.io — Architecture

> **Status:** Architecture baseline / working decision record  
> **Version:** 0.2 (G0 decisions applied; see `DECISIONS_G0.md`)  
> **Last updated:** 2026-12-09  
> **Scope:** Product architecture, application structure, data ownership, ledger integrity, integrations, security, deployment, and unresolved decisions.

This document describes the current architectural direction for Ledg.io. It is not a claim that the system has been implemented or that every proposed technology has been finally approved. Decisions are labelled so implementation work can distinguish established product constraints from recommendations and open questions.

## 1. Decision status and terminology

| Status | Meaning |
|---|---|
| **CONFIRMED** | Established product or architectural constraint. |
| **RECOMMENDED** | Current engineering recommendation; adopt unless a proof of concept or explicit decision changes it. |
| **PROPOSED** | Candidate design requiring approval or validation. |
| **TBD** | Not decided. |
| **VALIDATION REQUIRED** | Requires verification against platform behavior, source-system reality, CPA advice, legal requirements, or operational evidence. |

A recommendation is not an implementation fact. In particular, the current application/backend/database direction is recommended, while hosting details, identity integration, worker execution, and migration ownership remain subject to validation.

## 2. Product and system context

Ledg.io is a standalone, extensible accounting system intended initially for Philippine businesses. It must be usable without Expens.io or HRIS, while allowing controlled integrations with those and other operational systems.

### 2.1 System of record

Ledg.io is authoritative for:

- Chart of accounts and accounting dimensions.
- Accounting frameworks, accounting policies, and effective-dated posting rules.
- Journal entries and the general ledger.
- Accounting periods, close controls, adjustments, and reversals.
- Financial statements, accounting reports, and financial audit history.
- Accounting-side reconciliation and source-to-ledger traceability.

Operational systems may own operational workflows and originate transaction evidence. They must not directly create, update, or delete posted ledger records. Every native, manual, imported, or integrated transaction must pass through the same trusted accounting validation and posting engine.

### 2.2 Product boundaries

Ledg.io is not intended to replace:

- Expens.io procurement, inventory operations, project execution, or operational cost capture.
- HRIS employee administration and payroll operations.
- Banks, payment processors, or statutory filing intermediaries.

Ledg.io consumes approved source data and records its own accounting interpretation. It must not assume that an operational status automatically establishes an accounting recognition event.

### 2.3 Deployment and organization hierarchy

**CONFIRMED:** Dedicated customer deployment is the target isolation model. A deployment may contain an organization/group with multiple legal entities. Branches, departments, cost centers, projects, locations, and other dimensions are not automatically legal entities.

Conceptual hierarchy:

```text
Dedicated customer deployment
└── Organization / group
    ├── Legal entity A
    │   ├── Branches / locations
    │   ├── Departments / cost centers / projects
    │   ├── Chart of accounts and accounting policies
    │   └── Fiscal calendar, periods, and ledger
    └── Legal entity B
        └── Entity-specific accounting configuration and ledger
```

A dedicated deployment does not eliminate the need for organization- and legal-entity-level authorization inside the application. Cross-entity access and consolidation must be explicit.

## 3. Architecture decision summary

| Area | Current direction | Status | Notes |
|---|---|---|---|
| Overall architecture | Modular monolith; no initial microservices | **CONFIRMED** | Explicit module/domain boundaries despite shared deployment and database. |
| Relational database | PostgreSQL | **CONFIRMED** | Primary relational system of record. |
| Frontend | React + TypeScript + Vite SPA, typed OpenAPI client | **CONFIRMED (v0.2)** | Replaces the Next.js recommendation. No Node server; business logic stays in the API. |
| Backend | ASP.NET Core / C# Web API | **RECOMMENDED** | Application services own use cases and authoritative accounting orchestration. |
| Persistence | EF Core + Npgsql | **RECOMMENDED** | Use for ordinary persistence; PostgreSQL-specific operations may require explicit SQL. |
| Database platform | Supabase-hosted PostgreSQL, **own project per customer deployment** (never the Expens.io/HRIS project) | **CONFIRMED topology (v0.2); platform VALIDATION REQUIRED** | Acceptance conditions: PITR, region, roles, pooler POC, cost. Fallback: standard managed PostgreSQL. |
| API style | Versioned REST API | **PROPOSED** | Explicit contracts for browser and external clients. |
| Ledger invariants | Application/domain rules plus database-enforced backstops | **RECOMMENDED / P0** | The database must reject unbalanced or mutated posted ledger data even if an application defect occurs. |
| Integrations | Inbox → adapter/mapping → posting engine; transactional outbox for outbound delivery | **RECOMMENDED / P0** | At-least-once delivery with idempotent processing. |
| Background processing | Durable database-backed jobs and a worker/dispatcher | **PROPOSED / P0 for financial delivery** | A cron trigger may wake work; it is not itself a durable worker. Exact hosting remains TBD. |
| Tenant model | Dedicated customer deployment, organization and entity scopes | **CONFIRMED / PROPOSED details** | Deployment isolation confirmed; detailed DB role and RLS implementation still to be designed. |
| Hosting | Vercel is the owner's working choice (v0.2); SPA is static; API + worker hosting must pass the written ADR-015 verification before production | **VALIDATION REQUIRED (owner choice recorded)** | Platform contract, limits, commercial eligibility, execution lifecycle, and worker suitability must be tested and checked against current terms. |
| Authentication | Supabase Auth JWT validation versus application-issued identity | **TBD** | Do not adopt self-issued JWT merely because another project does. Decide key management, revocation, MFA, and authorization boundaries first. |
| Database migrations | Versioned, gated deployment migrations | **RECOMMENDED** | Never apply schema migrations opportunistically on every application cold start. SQL-first, forward-only migrations decided (v0.2, ADR-014). |
| Object storage | Private object storage with metadata/access controls in PostgreSQL | **PROPOSED** | Provider and upload path TBD; privileged storage access must remain server-side. |
| Observability | Structured logs, correlation IDs, metrics, traces, health checks, operational alerts | **PROPOSED** | Audit history is a separate durable business record, not a substitute for telemetry. |

## 4. High-level logical architecture

```text
┌──────────────────────────────────────────────────────────────┐
│                         Web Client                            │
│                  Next.js + TypeScript                         │
│  UI / forms / client validation / query cache / navigation    │
└──────────────────────────────┬───────────────────────────────┘
                               │ HTTPS, versioned REST API
                               ▼
┌──────────────────────────────────────────────────────────────┐
│                    ASP.NET Core API                           │
│ Authentication · Authorization · API contracts · Validation  │
│              Application use cases / orchestration            │
├──────────────────────────────────────────────────────────────┤
│                    Modular Domain Core                        │
│ Organization · Identity · Accounting · GL · Subledgers         │
│ AP · AR · Cash · Tax · Payroll accounting · Integrations       │
│ Approvals · Documents · Reporting · Audit                      │
├──────────────────────────────────────────────────────────────┤
│                 Infrastructure / Persistence                  │
│ EF Core + Npgsql · SQL repositories · object storage adapters  │
│ Inbox/outbox · worker integration · external API adapters      │
└──────────────────────────────┬───────────────────────────────┘
                               │
                               ▼
┌──────────────────────────────────────────────────────────────┐
│                    PostgreSQL Database                        │
│ Master data · periods · journals · journal lines · subledgers  │
│ Inbox/outbox · idempotency · audit · constraints · RLS         │
└──────────────────────────────────────────────────────────────┘

External systems (Expens.io, HRIS, other ERP) connect through
scoped integration contracts; they never write posted journals.
```

This is a logical view, not a final deployment topology. The worker may initially be a separately hosted process or a carefully controlled worker deployment using the same codebase. It must not depend on an HTTP request remaining alive to finish financial work.

## 5. Application architecture

### 5.1 Modular monolith

The initial system is one deployable application organized into modules. Microservices are explicitly not the starting point. Modules may share one PostgreSQL database, but must have clear ownership of domain behavior and data access.

Recommended solution structure:

```text
src/
├── Ledg.Api/                  # HTTP endpoints, auth, middleware, API contracts
├── Ledg.Application/          # Use cases, commands, queries, orchestration
├── Ledg.Domain/               # Entities, value objects, domain rules, events
├── Ledg.Infrastructure/       # EF Core, Npgsql, storage, external adapters
├── Ledg.Worker/               # Durable inbox/outbox and scheduled job execution
└── Modules/                   # Optional module-oriented organization
    ├── Identity/
    ├── Organization/
    ├── AccountingConfiguration/
    ├── GeneralLedger/
    ├── AccountsPayable/
    ├── AccountsReceivable/
    ├── CashManagement/
    ├── FixedAssets/
    ├── TaxCompliance/
    ├── PayrollAccounting/
    ├── InventoryAccounting/
    ├── Budgeting/
    ├── Consolidation/
    ├── Integrations/
    ├── Documents/
    ├── Approvals/
    ├── Reporting/
    └── Audit/

tests/
├── UnitTests/
├── IntegrationTests/
├── ArchitectureTests/
└── AcceptanceTests/
```

This is a suggested organization, not a finalized namespace or project-reference graph. Avoid creating a project per module if that adds ceremony without improving boundaries. Enforce dependency direction: API → Application → Domain; Infrastructure implements application/domain-facing abstractions and must not become the owner of accounting policy.

### 5.2 Responsibilities

**Web client**
- Renders workflows and collects user input.
- Performs convenience validation for immediate feedback.
- Calls the API; does not directly mutate privileged accounting tables.
- Does not own authoritative accounting calculations, approval enforcement, or posting decisions.

**ASP.NET Core API and application layer**
- Authenticates callers and authorizes organization/entity scope.
- Exposes explicit, versioned commands and queries.
- Coordinates use cases and transactions.
- Resolves accounting policies and invokes the canonical posting engine.
- Applies approval, period, idempotency, and source validation.
- Returns stable error contracts (for example, Problem Details) and correlation identifiers.

**Domain layer**
- Encapsulates accounting concepts, invariants, and state transitions.
- Does not depend on ASP.NET, EF Core, Supabase SDKs, or UI frameworks.

**Infrastructure layer**
- Implements persistence, external system access, object storage, and technical integrations.
- Uses explicit SQL where database-specific behavior is required.
- Does not bypass application/domain rules for convenience.

**Worker**
- Claims durable jobs/events from PostgreSQL.
- Processes inbox events, dispatches outbox events, performs imports/exports/reconciliation and scheduled work.
- Uses leases/locking, bounded retries, idempotency, and dead-letter/error states.
- Can restart or run more than one instance without losing or duplicating financial effects.

## 6. Accounting domain architecture

### 6.1 Accounting core and modules

The general ledger is the central accounting authority. Subledgers (AP, AR, cash, fixed assets, inventory, payroll accounting, tax) maintain detailed operational accounting records and reconcile their control balances to the GL.

Initial logical modules:

1. Identity and access management.
2. Tenant deployment, organization, legal entity, and dimensions.
3. Accounting framework, COA, and policy configuration.
4. General ledger and journal engine.
5. Subledger framework.
6. Accounts payable.
7. Accounts receivable.
8. Cash, bank, and treasury.
9. Fixed assets.
10. Tax accounting and compliance.
11. Payroll accounting.
12. Inventory accounting.
13. Budgeting and cost accounting.
14. Intercompany and consolidation.
15. Financial statements and reporting.
16. Documents and evidence.
17. Workflow, approvals, and segregation of duties.
18. Integration management.
19. Audit and observability.
20. Industry extensions.

### 6.2 Canonical posting pipeline

Every accounting source uses this pipeline. No adapter, UI screen, import routine, or module may bypass it to write posted journals.

1. Receive a native command or external source event.
2. Authenticate actor/source and authorize organization/legal-entity scope.
3. Validate request idempotency and source-event identity.
4. Normalize source data and resolve source-to-Ledg mappings.
5. Validate accounting date, fiscal period, and period state.
6. Resolve effective accounting policy version, COA mapping, tax mapping, currency, and dimensions.
7. Build a draft accounting transaction or journal.
8. Execute domain validations, including required evidence and balance checks.
9. Apply approval requirements and segregation-of-duties rules.
10. Post within one atomic database transaction.
11. Persist immutable posted journal header/lines and source links.
12. Persist audit and integration processing outcomes.
13. Write downstream events to the transactional outbox in the same transaction.
14. Refresh rebuildable balances/reporting projections asynchronously.

### 6.3 Non-negotiable ledger invariants

- Monetary values use fixed-precision `NUMERIC`/decimal types, never binary floating point for authoritative accounting.
- Debit and credit totals balance in the legal entity's functional currency before posting.
- Journal header, lines, posting state, source link, and required audit/outbox records commit atomically.
- Posted journal lines cannot be edited or deleted through ordinary application access.
- Corrections use reversal, adjustment, or explicitly governed correction workflows; the original remains traceable.
- Period and authorization checks are enforced server-side and backed by database protections where practical.
- External source identity and idempotency are protected by database uniqueness/locking, not only a pre-insert application check.
- Every posted journal has a stable internal identifier and a traceable source or documented manual origin.
- Human-readable source document numbers are not assumed globally unique or immutable.
- Foreign currency amount, functional amount, exchange rate, precision, and rounding details are retained.
- Subledger control balances reconcile to GL control accounts.
- Cached balances and report projections are rebuildable from immutable posted journals.
- Audit history is append-only for normal application roles; privileged maintenance paths are controlled and monitored.

### 6.4 Transaction and concurrency design

Posting is a correctness-critical transaction, not a best-effort series of API calls. Use an explicit transaction boundary and choose isolation/locking by use case. Journal-number allocation, period close, duplicate source processing, and balance-sensitive operations need concurrency tests and appropriate locks or unique constraints. Optimistic concurrency may be suitable for editable master data; it is not a substitute for posting locks and idempotency.

Do not make external HTTP calls, send email, or upload documents inside a database transaction. Persist an outbox record in the same transaction and deliver it after commit. Consumers must be idempotent because delivery is at least once, not exactly once.

## 7. Data architecture

### 7.1 Database platform and access

**CONFIRMED:** PostgreSQL is the primary relational database. **RECOMMENDED:** Supabase-hosted PostgreSQL is the initial platform candidate.

The ASP.NET Core backend is the trusted application database client, using Npgsql (typically through EF Core for ordinary persistence). Browser clients must not receive privileged database credentials or use broad direct table access for financial writes.

The final database access model must include:
- Narrow database roles and grants.
- Organization/legal-entity scoping.
- RLS as defence in depth where compatible with the backend connection model.
- A non-bypass application role for normal financial operations; do not repeat the Purch.io pattern of `BYPASSRLS` with no meaningful RLS policies.
- Controlled session context or another verifiable method to scope database access.
- Explicitly protected journal tables and audit tables.

RLS design, role setup, and connection-pool/session-context behavior are **not yet finalized** and require a proof of concept with the actual pooler mode.

### 7.2 Conceptual data domains

The physical schema is not finalized. The current conceptual model includes:

- Deployment, organization, legal entity, branch, department, cost center, project, and configurable dimensions.
- Users, roles, permissions, access scopes, and integration identities.
- Accounting framework, policy, policy version, fiscal year, accounting period.
- Currency, exchange rate, chart of accounts, account.
- Journal, journal line, journal approval, source reference, reversal reference.
- Ledger projection and account balance snapshot.
- Supplier, customer, AP bill/payment/allocation, AR invoice/receipt/allocation.
- Cash/bank account, bank statement/line, reconciliation.
- Fixed asset, depreciation schedule, asset event.
- Tax code, tax rule version, tax transaction, tax workpaper.
- Budget and budget line/version.
- Intercompany relationship, transaction, and elimination journal.
- Source system, integration connection, external ID mapping, inbox event, outbox event, sync run.
- Source document, attachment, audit event, close checklist/task.

These are conceptual entities, not approved table names or a finalized ERD. Physical schema design follows workflow, invariant, access-pattern, and migration analysis.

### 7.3 EF Core and SQL strategy

**RECOMMENDED:** EF Core + Npgsql for ordinary persistence, with explicit SQL for PostgreSQL-specific requirements such as advisory locks, `FOR UPDATE`, partial unique indexes, specialized constraints, triggers, RLS policies, and high-contention posting paths.

**TBD:** One authoritative migration history must be selected. SQL-first versioned migrations are a strong candidate because the design depends on PostgreSQL-specific constructs. EF migrations are also viable if they can represent and test all required database objects without drift. Do not maintain two independent migration histories for the same schema.

Migrations must run as a gated release/deployment step, not automatically on every API or worker startup. Validate against an ephemeral/test PostgreSQL database, take/verify backups where appropriate, inspect migration plans, and define forward-fix/rollback procedures.

### 7.4 Monetary and temporal data

- Use .NET `decimal` and PostgreSQL `NUMERIC` with explicit precision/scale.
- Define currency precision and rounding policy by currency and accounting rule.
- Serialize monetary values as decimal strings in JSON where precision could be lost by JavaScript number representation.
- Distinguish business/event date, accounting date, and system timestamp.
- Store effective dates and policy versions so historical postings are not silently reinterpreted by later configuration changes.

## 8. Integration architecture

### 8.1 Standard pattern

```text
Source system
    │
    ▼
Read-only API/view/RPC or approved source outbox
    │
    ▼
Integration inbox (durable receipt + idempotency identity)
    │
    ▼
Source-specific adapter and normalization
    │
    ▼
Mapping layer (entity, supplier/customer, category, tax, dimensions, currency)
    │
    ▼
Canonical accounting command
    │
    ▼
Accounting validation + approvals + posting engine
    │
    ▼
Immutable journal + audit + integration result
    │
    └──────────────► Transactional outbox ─► dispatcher ─► destination
```

Required integration capabilities:
- Stable source UUIDs/immutable identifiers; do not key on reusable document numbers.
- Idempotency keys and database uniqueness/locking.
- Payload snapshot or immutable source reference, source version, receipt time, processing result, and error detail.
- Retry with backoff, dead-letter/error review, and controlled replay.
- Tombstones, cancellation, deletion, correction, and reversal handling.
- Source-to-accounting mappings for legal entities, suppliers, customers, projects, cost centers, categories, currencies, tax codes, and accounts.
- Integration reconciliation and unmatched-event reporting.
- Per-integration least privilege, field allowlists, credentials, and audit history.
- Separate test/sandbox and production connections.

Delivery semantics are at-least-once. The goal is exactly-once accounting effect through idempotent processing and durable constraints, not a claim of exactly-once network delivery.

### 8.2 Expens.io Business adapter

Expens.io is a construction-oriented procurement/project-cost ERP, not a general ledger. Its documented integration surface is currently Supabase PostgREST/RPC with RLS; no bespoke external API or accounting outbox is documented. Notification queues/Edge Functions exist, but they are not an accounting integration contract.

The initial Ledg.io boundary should favor dedicated read-only views/RPCs or an explicitly approved outbox contract. A service-role connection is acceptable only from a trusted backend with narrow access controls; never expose the key to a browser.

Documented source considerations:
- PO approval currently creates expense rows from ordered quantities before receipt/payment; receipt posting updates inventory and PO receipt quantities but does not create the normal expense rows.
- Payment requests and batches, expenses, petty cash, payroll payment records, and client invoices/collections may represent distinct event families.
- `expense_categories` are not GL accounts; mapping is required.
- Project/cost-center mapping, VAT/withholding treatment, source-of-truth ownership, collection evidence, and reversal semantics remain unresolved.
- Source document numbers may be reused after cancellation; preserve source UUIDs.
- Auto-generated expense rows may be immutable; source corrections must be interpreted as accounting adjustments/reversals, not silently applied to posted journals.
- Derived schema documentation and integration context require verification against current production migrations, grants, RLS, triggers, and live schema before implementation.

Do not treat the candidate accounting events or mappings in the Expens.io integration reference as approved accounting policy. In particular, do not automatically recognize a PO approval, expense row, payment request, or collection until the accountant approves the recognition trigger and mapping.

### 8.3 HRIS adapter

HRIS payroll data is accessed today through Supabase tables/RPCs and user-JWT/Postgres access; the documented source has no outbound event, webhook, queue, or export API. Preferred access is a dedicated least-privilege read-only view/RPC or an approved outbox event, rather than broad service-role access.

Documented source facts:
- Payroll calculations occur in the browser and are snapshotted into the database.
- `hris_payroll_runs` and `hris_payroll_items` are the documented source of truth once a run is posted.
- `posted` is the payroll liability-recognition candidate point; `released` changes status and creates payslip notifications and is not proof of bank payment.
- `voided` reverses HRIS-side effects and is restricted to the newest period first; Ledg.io must handle a corresponding accounting reversal under its own period controls.
- Payroll amounts are stored as PHP numeric snapshots; employee-level details and government identifiers must be minimized.
- First-half and second-half payroll runs carry different statutory/tax amount timing.

The payroll journal mapping, accrual timing, remittance ownership, and whether summarized or employee-level journals are required remain **TBD / CPA validation required**. Cash advance release (cash-out) must be distinguished from subsequent payroll deduction/recovery.

### 8.4 Generic integrations

Third-party ERP and operational systems use the same inbox/adapter/mapping/canonical-command/posting pattern. They do not receive a privileged path into journal tables.

## 9. Security and authorization architecture

- Authenticate users and machine identities at the API boundary.
- Authorize every protected use case server-side; UI visibility is not authorization.
- Scope authorization to deployment, organization, legal entity, and applicable dimensions.
- Apply least privilege to users, workers, integration identities, database roles, and storage access.
- Enforce segregation of duties for high-risk actions such as journal preparation/approval/posting, period close/reopen, and master configuration changes.
- Do not expose service-role keys, database credentials, signing keys, or other privileged secrets to the browser.
- Use RLS/database grants as defence in depth, not as a replacement for domain authorization.
- Audit approvals, posting, reversals, period close/reopen, mapping/policy changes, access-control changes, and sensitive-data access where feasible.
- Minimize payroll and personal data transferred from HRIS; government identifiers are not required for ordinary journal posting.
- Define credential rotation, revocation, MFA, retention, legal hold, and data export/offboarding policies before production.

The final identity provider, JWT validation model, MFA capability, DB session scoping, and detailed role matrix remain unresolved.

## 10. API and application contracts

**PROPOSED:** Versioned REST endpoints for browser and external integration use. API contracts should expose business commands and queries, not raw table shapes.

Guidelines:
- Use explicit request/response DTOs and validation.
- Separate commands from queries where it improves clarity and auditability.
- Require idempotency keys for posting and integration commands.
- Return stable error structures with actionable accounting context and correlation IDs.
- Paginate and filter large ledger/reporting queries.
- Avoid exposing internal DB identifiers where not needed, while preserving stable external IDs for integrations.
- Use optimistic concurrency tokens for editable master data and drafts where appropriate.
- Treat posting, reversal, close, and approval as explicit commands with state-transition rules.

The exact route structure, OpenAPI conventions, API versioning mechanism, and external API authentication are TBD.

## 11. Reporting and read models

The posted journal lines are the authoritative source for GL balances and financial reporting. Derived balances, summaries, dashboards, and report projections may be cached or asynchronously maintained only if they are:

- Rebuildable from authoritative posted journal data.
- Reconciled to the source ledger.
- Versioned or timestamped so staleness is visible.
- Never treated as the authority for posting decisions.

Subledger control balances must reconcile to GL control accounts. Financial statements must be traceable to accounts, journal lines, policies, and source evidence. Report presentation and accounting treatment require accountant review.

## 12. Testing strategy

Critical accounting behavior must be tested against real PostgreSQL, not only mocked repositories or Supabase client stubs.

Required test layers:
- Domain unit tests for accounting rules, rounding, state transitions, and policy resolution.
- Application tests for authorization, approval workflow, idempotency, and use-case orchestration.
- PostgreSQL integration tests for constraints, triggers, locks, transactions, RLS, grants, and migrations (Testcontainers or an equivalent isolated PostgreSQL environment).
- API tests for authentication, authorization, error contracts, and request validation.
- End-to-end tests for core finance workflows.
- Integration contract tests against controlled Expens.io/HRIS fixtures or test environments.
- Concurrency and fault-injection tests for posting, duplicate events, worker restart, retries, and partial failure.
- Reconciliation tests proving subledger-to-GL and projection-to-journal agreement.

Minimum posting proof of concept before implementation is considered safe:
1. Create a balanced journal draft.
2. Reject an unbalanced journal.
3. Post header and lines atomically.
4. Prevent mutation/deletion of posted journals.
5. Reverse a posted journal without erasing the original.
6. Prevent duplicate posting under concurrent duplicate requests.
7. Enforce period close and entity authorization under concurrency.
8. Recover safely after a worker/API/database failure.

## 13. Deployment and operations

### 13.1 Target shape

- Dedicated customer environment and database.
- Shared product codebase and controlled release process.
- Separate development, test/staging, and production environments.
- Environment-specific secrets and integration identities.
- Database migrations as a gated deployment step.
- API and worker execution separated logically; worker execution must be durable and restart-safe.
- Private object storage for documents and evidence.
- Per-customer monitoring, backups, and recovery procedures.

### 13.2 Hosting position

Vercel container deployment is a candidate because an existing project has run a Dockerized ASP.NET Core/Kestrel application in that environment. This prior experience is evidence of a working project setup, not proof that all current Vercel product contracts, plan limits, commercial terms, long-running worker behavior, or accounting production requirements are satisfied.

Before selecting it, verify:
- Current official container runtime contract and supported deployment configuration.
- Request duration, memory/CPU, concurrency, scaling, cold-start, and termination behavior.
- Commercial-use and plan eligibility.
- Environment-variable and secret management.
- Worker/scheduled execution support and guarantees.
- Network connectivity and Supabase pooler behavior.
- Aggregate connection budget across API and worker instances.
- Upload/request body limits and object-storage upload strategy.
- Cost and operational fit for a dedicated deployment per customer.

Do not assume a web request handler is a durable worker. Do not rely on process-local cache or background tasks for financial state.

### 13.3 Database connection budget

Npgsql pools are process-local. The total potential database connections scale with the number of API and worker instances multiplied by each instance's pool maximum. Configure pool limits from measured instance count and Supabase pooler capacity; load-test under realistic concurrency. Avoid opening unbounded connections or allowing every autoscaled process to independently consume the full pool allowance.

### 13.4 Backup and recovery

Define backup frequency, retention, RPO, and RTO per customer. A proposed initial planning target is RPO ≤ 24 hours and RTO ≤ 8 hours, subject to customer criticality and platform capability. Test restoration of database, audit, documents, configuration, and integration inbox/outbox together. A backup that has never been restored is not a proven recovery capability.

## 14. Architecture risks and explicit anti-patterns

| Avoid | Reason |
|---|---|
| Browser-side multi-step financial writes | Cannot guarantee a single atomic accounting transaction. |
| Direct integration writes to journal tables | Bypasses canonical validation, approvals, and source traceability. |
| `BYPASSRLS` application role with no DB isolation backstop | A single API bug can cross organization/entity boundaries. |
| Updating/deleting posted journals | Destroys auditability and historical accounting evidence. |
| Check-then-insert idempotency without unique constraints/locking | Concurrent duplicate events can create duplicate journals. |
| External HTTP/email calls inside DB posting transactions | Creates long locks and non-atomic side effects. |
| In-memory queues/caches as durable state | State disappears on process restart and is not shared across instances. |
| Fire-and-forget tasks from HTTP handlers | Work may be terminated or lost after the response. |
| Auto-applying migrations on every cold start | Concurrent or partial schema upgrades can break running instances. |
| Floating-point monetary calculations | Precision and rounding errors can affect accounting balances. |
| One giant service or unrestricted cross-module repository access | Blurs domain ownership and makes invariants difficult to test. |
| Premature microservices | Adds distributed transactions and operational overhead without a demonstrated need. |
| Treating operational statuses as accounting policy | Operational lifecycle and accounting recognition are not necessarily the same. |

## 15. Open decisions and validation register

The following must be resolved before the affected design is treated as implementation-ready.

| ID | Decision / validation | Current status |
|---|---|---|
| ADR-001 | Modular monolith rather than microservices | **CONFIRMED** |
| ADR-002 | PostgreSQL as primary relational database | **CONFIRMED** |
| ADR-003 | Identity provider and JWT validation model | **TBD** |
| ADR-004 | Dedicated customer deployment model | **CONFIRMED** |
| ADR-005 | Frontend framework: React + TypeScript + Vite SPA | **CONFIRMED (v0.2)** |
| ADR-006 | Backend framework: ASP.NET Core / C# (solo developer, C# capable) | **CONFIRMED (v0.2)** |
| ADR-007 | Supabase-hosted PostgreSQL, own project (ADR-030). POC-2 (2026-12-09): ledger in non-exposed schema `gl`; no ledger functions in `public`; use pooler with transaction-local context only | **RECOMMENDED; VALIDATION PARTIAL** (Data API, load, PITR, region open) |
| ADR-008 | EF Core + Npgsql persistence | **RECOMMENDED** |
| ADR-009 | Versioned REST API contract | **PROPOSED** |
| ADR-010 | Application-owned posting rules plus DB-enforced ledger invariants | **RECOMMENDED / P0** |
| ADR-011 | Database-enforced organization/entity isolation and RLS strategy | **PROPOSED / P0** |
| ADR-012 | Atomic journal posting, locking, numbering, and idempotency strategy | **PROPOSED / P0; POC REQUIRED** |
| ADR-013 | Durable inbox/outbox and worker execution model | **RECOMMENDED / P0** |
| ADR-014 | Migrations: SQL-first, forward-only, owner role in CI; EF Core for mapping/queries only | **CONFIRMED (v0.2)** |
| ADR-015 | Vercel hosting for API and/or worker (owner's working choice; verification gate before production). POC-6 paper result (2026-12-09): API as container function and worker as Daemon both appear possible on Pro, but both are beta; Hobby is non-commercial only; static IPs $100/project/month; 4.5 MB body cap; 7-day soak and per-customer cost open | **VALIDATION REQUIRED (paper done, soak pending)** |
| ADR-016 | Object storage provider and upload architecture | **TBD** |
| ADR-017 | API/worker connection-pool and Supabase pooler sizing | **VALIDATION REQUIRED** |
| ADR-018 | Observability, alerting, backup, RPO/RTO, and support model | **TBD** |
| ADR-019 | Expens.io event delivery mode and master-data ownership | **TBD** |
| ADR-020 | Expens.io recognition rules, COA/VAT/withholding mappings, and reversals | **CPA VALIDATION REQUIRED** |
| ADR-021 | HRIS payroll journal mapping, accrual timing, and payment evidence | **CPA VALIDATION REQUIRED** |
| ADR-022 | Multi-book (leading ledger + ledger_id at launch: CONFIRMED v0.2), multi-currency at launch (CONFIRMED v0.2), FX source and consolidation policy | **PARTLY RESOLVED; FX source/consolidation TBD** |
| ADR-023 | Physical schema and module data ownership | **TBD** |
| ADR-030 | Ledg.io has its own database project; sources are read via a versioned read-only view schema | **CONFIRMED (v0.2)** |
| ADR-031 | Authentication: users sign in with their existing Expens.io (Supabase Auth) accounts; the Ledg API only verifies the issued JWT (issuer, audience, expiry, pinned algorithm, signing keys from the project's JWKS) and **owns all authorization** in its own tables (per-legal-entity roles, default deny, segregation of duties). Expens.io roles are never used as ledger permissions | **DECIDED (owner, 2026-12-09); VALIDATION REQUIRED** (key type/rotation, MFA claim, revocation latency, outage behaviour) |

### 15.1 Immediate architecture validation work

1. Build a journal-posting vertical slice against real PostgreSQL and prove atomicity, balance enforcement, immutability, reversal, idempotency, and concurrency.
2. Prove organization/entity isolation using the intended application role, RLS, grants, and actual Supabase pooler mode.
3. Select one authoritative migration strategy and run migrations in CI against a clean PostgreSQL database.
4. Implement a minimal durable inbox/outbox worker and test retries, duplicate delivery, lease expiry, and process restart.
5. Verify current Vercel container/runtime and plan constraints before treating Vercel as the production host.
6. Calculate the aggregate API + worker connection budget and load-test Supabase pooling.
7. Verify Expens.io production schema/migrations and HRIS grants/access path before finalizing adapters.
8. Obtain CPA approval for accounting recognition, tax mappings, payroll treatment, and period/reversal policies.

## 16. Source documents and evidence

This architecture baseline is based on the current Ledg.io planning and integration references:

- `PLAN.md` — product principles, architecture baseline, posting pipeline, non-functional requirements, security, roadmap, and open decisions.
- `EXPENSIO_INTEGRATION.md` — Expens.io integration surface, procurement/payment/expense/AR flows, source-system caveats, and proposed integration options.
- `EXPENSIO_SCHEMA.md` — derived finance schema reference; must be reconciled with current production migrations and live schema before implementation.
- `HRIS_INTEGRATION.md` — HRIS payroll run lifecycle, snapshot fields, deduction sources, and access options.
- `BACKEND_ARCHITECTURE_COMPARISON.md` — comparison of Expens.io's TypeScript/Supabase approach and Purch.io's ASP.NET Core/Supabase approach; Purch.io runtime facts are documented-source evidence and some platform claims remain unverified.
- `EXPENSIO_TYPESCRIPT_SUPABASE_BACKEND.md` — source inspection of Expens.io's browser/Supabase/PostgreSQL implementation and its evidence limitations.

Existing-system documentation is not equivalent to live production verification. Before implementation, inspect current production migrations, grants, RLS policies, triggers, function privileges, schema state, and deployed environment configuration. Accounting and tax conclusions require qualified professional approval.

---

**Document maintenance:** Update this file when an architectural decision changes. Record the rationale, alternatives, consequences, status, and date. Keep `ARCHITECTURE-ESSENTIALS.md` synchronized as the concise implementation-facing summary.

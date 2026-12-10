# Phase 1 vertical slice plan (draft, 2026-12-10)
Goal: the smallest deployable slice that satisfies the PLAN.md Phase 1 exit criteria on the decided stack, usable first by the startup's co-members. Sizing is relative (S/M/L), not a schedule: a solo developer's calendar time depends on availability, and no estimate here is evidence-based yet.

## Fixed inputs (decisions already made)
From-scratch ASP.NET Core API + worker in one container serving the React/Vite SPA; PostgreSQL (SQL-first, forward-only migrations); Supabase per deployment for database, Auth (login only) and Storage (private); separate deployments for the startup and the client; same container image on every environment (local Docker, Render staging, Render production); ledger invariants in the database, policy/workflow/validation/authorisation in C# (never both).

## Scope
In: organisation and ledger setup, chart of accounts, fiscal calendar and periods, manual journal draft/post/reverse, period close, trial balance, GL inquiry and journal drill-down, authentication and authorisation with entity scoping, audit, document attachment, CI/CD, migrations, backup and monitoring.
Out (later phases): AP/AR, bank, tax, fixed assets, payroll accounting, Expens.io/HRIS integration (inbox/outbox and snapshot-diff, proven in POC-4/5, become the first slice of Phase 4), consolidation, industry modules. Multi-currency columns stay in the schema (POC-1b) but FX revaluation is not exposed.

## Work packages (in dependency order)
| # | Package | Size | Done when |
|---|---|---|---|
| S0 | Repo, solution layout (modular monolith: Api, Migrations, Tests; further projects only when there is code for them), Dockerfile, health endpoint, structured logging, config/secrets handling, CI (build + tests against a PostgreSQL service container) | M | pipeline green; container image runs locally and on staging |
| S1 | Database baseline: consolidate POC migrations 0001-0006 into forward-only migrations, drop POC-only files (emulated Supabase roles, bulk-load helpers), migration runner, `gl` schema unexposed, no PUBLIC EXECUTE, application role `ledg_app`; migrations run with a separate owner credential | M | the ported POC tests (ledger core, multi-currency, isolation, hash chain, denormalised lines, fault tests) pass; inbox/outbox moves with Phase 4 against the real migrations in CI |
| S2 | Auth and authorisation: validate Supabase JWTs (issuer, audience, expiry, signing keys), Ledg users table keyed by (issuer, sub), roles and entity memberships, recent-MFA (`aal2`) required to post/close/reverse, disabled-user check, actor written to `audit_event` via transaction-local setting, sign-ups disabled | L | permission matrix tests; token negative tests (wrong issuer, expired, no MFA) |
| S3 | Organisation and configuration: legal entity, leading ledger, chart of accounts (CRUD plus CSV import), fiscal calendar and periods | M | creating an entity yields a postable ledger with open periods |
| S4 | Posting API: draft, edit draft, post, reverse, close period; idempotency key; mapping of database errors (unbalanced, closed period, duplicate) to clear API errors; audit on every action | L | POC-1 scenarios pass through the HTTP API; concurrent post vs close race test still clean |
| S5 | Reports: trial balance, GL inquiry (date range, account), drill-down to journal and lines | M | trial balance equals sum of posted lines; measured against a loaded data set on the staging host (not only local) |
| S6 | Documents: private Storage bucket, API-issued short-lived signed URLs, metadata + SHA-256 verified on upload, attach to journal | M | upload/download authorised by Ledg permissions only; hash mismatch rejected |
| S7 | SPA (React + TypeScript + Vite, client generated from OpenAPI): login, COA, journal entry, post/reverse, period close, trial balance, GL inquiry, document attach | L | an accountant can run the workflow end to end without the database |
| S8 | Operations: nightly encrypted dump off-site and a tested restore, Storage object copy, hash-chain digest exported at each period close (stored outside the database), alarms (database size, idle pause, failed jobs), restore runbook | M | one full restore drill into a fresh project succeeds and the chain verifies |
| S9 | Deployment: Render staging and production services, secrets, Singapore region, rollback, runbook for applying migrations to two deployments | M | tagged release deploys to staging then production; startup deployment live |

Suggested order: S0, S1, then S2 and S3 in parallel in effort terms (one developer: S2 first), S4, S5, S7 in thin increments alongside S4/S5, S6, S8, S9. Deploy to staging from S0 onward so hosting surprises appear early.

## Exit criteria (from PLAN.md Phase 1) and their evidence
- Balanced journal posting is atomic: POC-1 tests 1.1-1.3, 1.10 via the API.
- Posted journals immutable: 1.4, owner-with-triggers tampering detected by the hash chain (1c).
- Trial balance reconciles to posted lines: S5 test.
- Period and permission controls tested: 1.8 race, S2 permission matrix.
- Added by this plan: restore drill (S8), measured report time on the host (S5).

## Blockers and risks
- **CPA/tax practitioner not engaged (D10).** Numbering, rounding, tolerance, COA template and period policy are placeholders. Proceed, keep each placeholder in configuration with a visible flag, and do not load the client's real books until they are approved. The startup's use before approval is test or pilot data only.
- Container memory and CPU are unmeasured: measure on staging at S5 before choosing the Render instance size.
- Supabase Auth free-tier user limit and MFA availability unverified: check before S2.
- Render commercial-use terms and IPv4 reach to the Supabase pooler unverified: check at S0/S9.
- Gaps carried from POCs: draft-discard state for journals (needed before Phase 4), source sequence number in the integration contract (Phase 4), per-currency scale enforcement in the database.
- The SQL was written and tested by the same author: schedule an independent review of the migrations before the client's go-live.

## Decisions needed before S0
Migration runner (a small SQL-file runner vs an existing tool); API style and error format; test approach (Testcontainers now that Docker is installed vs CI service container only); solution naming and layout; logging/monitoring service (free tier, to be researched).

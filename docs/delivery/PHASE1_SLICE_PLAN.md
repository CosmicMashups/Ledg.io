# Phase 1 vertical slice plan (draft, 2026-12-10)
Goal: the smallest deployable slice that satisfies the PLAN.md Phase 1 exit criteria on the decided stack, usable first by the startup's co-members. Sizing is relative (S/M/L), not a schedule: a solo developer's calendar time depends on availability, and no estimate here is evidence-based yet.

## Fixed inputs (decisions already made)
From-scratch ASP.NET Core API + worker in one container (S8: scheduled work is commands of the same image, run from outside) serving the React/Vite SPA; PostgreSQL (SQL-first, forward-only migrations); Supabase per deployment for database, Auth (login only) and Storage (private); separate deployments for the startup and the client; same container image on every environment (local Docker, Render staging, Render production); ledger invariants in the database, policy/workflow/validation/authorisation in C# (never both).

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
| S9 | Deployment: staging and production services (staging on Vercel; production host not yet accepted, ADR-015), secrets, region next to each database, rollback, runbook for applying migrations to two deployments | M | tagged release deploys to staging then production; client deployment live (owner, 2026-12-11: client first, startup later; see `../operations/CLIENT_SETUP.md`) |

Suggested order: S0, S1, then S2 and S3 in parallel in effort terms (one developer: S2 first), S4, S5, S7 in thin increments alongside S4/S5, S6, S8, S9. Deploy to staging from S0 onward so hosting surprises appear early.

## Differentiating features (added 2026-12-10, owner approved)
Rationale and evidence are in the private competitive analysis (not in version control). These add to the "Done when" of the packages above. S4 grows noticeably.

| ID | Package | Done when |
|---|---|---|
| E1 Verifiable books | S4, S8 | `audit_event` is tamper-evident (chained, or digested in the close export) **before any real data exists**; period close exports the ledger digest outside the database; a verify endpoint calls `verify_chain`; altering a posted or audit row as owner, or deleting the newest journal, fails verification. S8 stores the digest write-once or with the customer/CPA, and produces the auditor evidence pack (it states that account names are not hashed) |
| E1 (attachments) | S6 | each attachment's SHA-256 is covered by the verification |
| E2 Posting preflight | S4 | a draft with three faults returns all three and writes nothing |
| E3 Safe correction | S4, S7 | one action reverses and opens a linked, prefilled replacement draft; the original is unchanged |
| E4 Maker-checker switch | S4 | per entity; needs `created_by` on the journal; with it on, self-posting is refused even for a user holding both roles. Default stays off |
| E5 Safe-to-retry API | S4 | `Idempotency-Key` on draft creation and a documented source key; 100 concurrent identical requests create one journal |
| E6 Reproducible reports | S5 | each report records its as-of journal sequence and re-running it gives identical numbers; drill to journal, source and document; changes since the last close are listed |
| E7 BIR-ready books | S5, S8 | general journal, general ledger and audit-trail exports in printable form: CSV, web page and PDF (S5, see `S5_HANDOFF.md`); CAS system description (S8). Acceptance by a tax practitioner is pending |
| E8 Take your books with you | S8 | full export with checksums loads into an empty instance and reproduces the trial balance |

If the timeline matters more than scope, keep E1 audit tamper-evidence, E4 and E5 in S4 (costly to add once real data exists) and move E2 and E3 to S7. E9 (source reconciliation) belongs to Phase 4.

## Standalone first, external references optional (owner, 2026-12-10)
Records may reference Expens.io Business and/or HRIS (payroll), but Ledg.io must work fully with neither (OBJ-005, OBJ-006, ARCH-X007).

- No Phase 1 workflow may require a source system: every field that points to one is optional, and all tests of E1–E8 pass with no integration configured.
- Keep two things separate. The **source key** (`source_system`, `source_id`, `event_type`) means "this journal was created from that event" and prevents posting it twice. A **reference** means "this journal relates to that record": many per journal, many journals per record, no effect on duplicate control. Only the source key exists today; references are built in S4 (`S4_RULE_MATRIX.md`) and are covered by E1 verification.
- A reference must stay readable when the source is unavailable or not connected: store the external ID and a display label, not only a live lookup.
- Done early (migration 0013): `Idempotency-Key` on every existing write. S4 must use the same path for draft creation.
- Fixed (migration 0011): a source key now needs `source_system`, `source_id` and `event_type` together, so an empty `event_type` can no longer bypass `uq_journal_source_key`.
- Done early (migration 0011): audit events are hash-chained (`gl.verify_audit`, `gl.audit_digest`). The rest of E1 (endpoint, export at close, off-site copy, evidence pack) stays in S4 and S8.
- Standalone customers need native entry for what integrations would otherwise supply (AP, AR, cash, payroll journals; FR-PAY-001). Phase 1 has manual journals only; the rest is Phase 2 and later.

## P0 requirements with no work package yet (open, 2026-12-10)
`PLAN.md` marks these P0, but no package above delivers them. The owner needs to schedule them or lower their priority before a customer keeps real books.

- Approval workflows, thresholds and delegation (FR-CTL-001..007). E4 covers only preparer ≠ poster.
- Soft-close, close checklist and close blockers (FR-GL-037, 039, 040).
- Year-end close and opening balance carry-forward (FR-GL-042).
- Control-account restrictions (FR-GL-005/006), which wait for subledgers.

## Compliance calendar and reminders (added 2026-12-11, not scheduled)
`PLAN.md` 4.6.3 (FR-CAL, FR-NTF) and `FILING_CATALOGUE.md`. P1, no work package yet (DEC-037). It needs an email sender and a scheduled job, and due dates verified by a CPA or tax practitioner (D10).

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

# S7 handoff: web client (2026-12-10)

For the session that builds S7. S0-S6 built (S0 has no staging deploy). `main` is pushed at `6938256` and CI passed on
it. No S7 code exists.

## Read first
`PHASE1_SLICE_PLAN.md` (S7, E3), `S4_RULE_MATRIX.md`, `S5_RULE_MATRIX.md`, `S6_RULE_MATRIX.md`, the root `README.md`
(settings), and `.claude/skills/system-planning-skill/references/delivery/` (`TEST_COVERAGE.md`, `DELIVERY_AND_HANDOVER.md`;
local, not in git).

## Scope (from the slice plan)
React + TypeScript + Vite, client generated from OpenAPI, served by the API container: sign-in, chart of accounts,
journal entry, post/reverse, period close, trial balance, general ledger inquiry, document attach. Done when: an
accountant can run the workflow end to end without the database. E3 also lands here: one action reverses and opens a
prefilled replacement draft (the API exists: `POST /journals/{id}/correct`).

## Rules from the owner
- No emojis anywhere (code, tests, documents, UI, messages).
- Tests first. Account for all case types and keep an `S7_RULE_MATRIX.md`.
- Never edit an applied migration (0001-0017). Next is 0018.
- Writes go through `Db.Write`. Invariants in SQL; workflow and permissions in C#. The client enforces neither.
- Commit and push only when asked; no co-author lines; one commit per concern.
- Re-check S7 and fix confirmed gaps before starting the next slice. Never print `.env` values.

## What the repository does not have yet
- No OpenAPI document. The client cannot be generated until the API publishes one, and most responses are anonymous
  objects or dictionaries, so response types need work.
- No static file serving, and the `Dockerfile` has no front-end build step. CI builds no front end.
- No sign-in code. The browser signs in with Supabase Auth and sends the access token as a bearer token.

## Where the calls are
- Configuration, users, members, accounts, fiscal years: `ConfigEndpoints.cs`; `GET /api/me` gives the caller's roles.
- Journals, preflight, correct, verify: `S4_RULE_MATRIX.md`.
- Reports and exports: `S5_RULE_MATRIX.md`.
- Documents: `S6_RULE_MATRIX.md`.

## Things a client must handle
- **No journal list or search.** Journals are reached by ID, or through trial balance and general ledger drill-down, which
  show posted lines only. A user cannot find a draft again. S7 needs a list endpoint.
- **Field names differ.** Reading a journal returns `txnDebit`, `txnCredit`, `funcDebit`, `funcCredit`; saving takes
  `debit`, `credit`. Undecided since S4: settle it before generating the client.
- **Idempotency-Key** is required on creating a draft, correcting, reopening a period and declaring a document, among
  others. Reuse the same key when retrying the same action.
- **Versions.** Editing needs `version`; post with `?version=` so the approver posts what was reviewed. Adding or removing
  a document on a draft raises it: reload before editing or posting.
- **Second factor.** Posting, reversing, closing, reopening and settings need a recent TOTP sign-in (403 `mfa_required`).
- **Documents.** Declare (the client computes the SHA-256), request an upload URL, `PUT` the file, call `complete`.
  Download links last 60 seconds, so request them on click. Browser uploads to Supabase have never been tried.
- **Errors** are problem responses; act on `title` (lists in S4 and S6), show `detail`.

## Needed from the owner
- A real Supabase project: sign-in with TOTP and document storage have only run against stand-ins.
- Any wanted look, branding or component library. None is recorded.

## Open from earlier slices
- Fiscal-year restart and "unclosed earnings" await an accountant; printouts await a tax practitioner.
- A correction's replacement draft does not carry the original's documents.
- The P0 items with no work package (approvals, soft-close, year-end close): see the slice plan.

## Running tests
PostgreSQL runs in the local container `ledg-poc-pg`. Set `LEDG_TEST_PG` as in the root `README.md`, then
`dotnet test Ledg.sln`. Check that Skipped is 0 (145 tests at handoff).

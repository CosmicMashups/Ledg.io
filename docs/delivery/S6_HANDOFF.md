# S6 handoff: documents (2026-12-10)

For the session that builds S6. S0-S5 built (S0 has no staging deploy). S5 is committed locally and not pushed.
CI has not run on S5. No S6 code exists.

## Read first
`PHASE1_SLICE_PLAN.md` (S6, E1 attachments), `S5_RULE_MATRIX.md` (open points), `S4_RULE_MATRIX.md`, and
`.claude/skills/system-planning-skill/references/delivery/` (`TEST_COVERAGE.md`, `DELIVERY_AND_HANDOVER.md`; local, not in git).

## Scope (from the slice plan)
Private storage bucket, short-lived signed URLs issued by the API, metadata and SHA-256 checked on upload, attach to a
journal. Done when: upload and download are authorised by Ledg permissions only, a hash mismatch is rejected, and each
attachment's hash is covered by verification. S5 drill-down stops at journal, source and references: add documents.

## Rules from the owner
- No emojis anywhere (code, tests, documents, UI, messages).
- Tests first. Account for all 20 case types and keep an `S6_RULE_MATRIX.md`.
- Never edit an applied migration (0015 and 0016 count as applied once committed). Next is 0017.
- Writes go through `Db.Write`. Invariants in SQL; workflow and permissions in C#.
- Commit and push only when asked; no co-author lines; one commit per concern.
- Re-check S6 and fix confirmed gaps before starting the next slice. Never print `.env` values.

## Needed from the owner
A real Supabase project and its storage settings (not yet available; tests so far use stand-ins).

## Open from earlier slices
- Fiscal-year restart and "unclosed earnings" await an accountant.
- Printouts await a tax practitioner; RR 9-2009 and RR 16-2006 were not read; PDF layout not looked at.
- Large exports run inside the request (no worker); a PDF near 20,000 rows may take 20 s or more.
- Only the administrator exports the audit trail. Audit trail dates are UTC.
- Speed measured locally only. The local database container has 64 MB shared memory and 400 connections.
- S4: reversal and correction are one-person actions under maker-checker; a period can close while an earlier one is
  open.
- `.claude/` shows as untracked: do not commit it unless the owner wants it in the repository.

## Running tests
PostgreSQL runs in the local container `ledg-poc-pg`. Set `LEDG_TEST_PG` as in the developer guide (section 7), then
`dotnet test Ledg.sln`. Check that Skipped is 0 (129 tests at handoff).

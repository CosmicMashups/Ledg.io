# S5 handoff: reports (2026-12-10)

For the session that builds S5. State at handoff: code on `main` as of `a308042`, CI passed.
S0-S4 built (S0 has no staging deploy). No S5 code exists.

## Read first
`PHASE1_SLICE_PLAN.md` (S5, E6, E7), `S4_RULE_MATRIX.md`, `docs/product/PLAN.md` FR-GL-027..035 and NFR-PERF,
`ledg-poc/results/POC-3.md`, and `.claude/skills/system-planning-skill/references/delivery/TEST_COVERAGE.md` and
`DELIVERY_AND_HANDOVER.md` (local, not in git). `docs/private/DEVELOPER_GUIDE.md` is local too.

## Scope
- Trial balance by entity and period: opening, debit, credit, closing (FR-GL-028/029).
- General ledger inquiry by account and date range, paged on the server.
- Drill-down: trial balance, account, journal, source and external references.
- E6: each report records its as-of journal sequence; a re-run gives identical numbers; lists changes since the last close.
- E7: general journal, general ledger and audit-trail exports in printable form.
- Posted journals only (FR-GL-031).

## Decided by the owner (2026-12-10)
1. Income and expense accounts start at zero each fiscal year. Earlier years' net result shows as one calculated
   "unclosed earnings" line, because year-end close is not built. **Placeholder until an accountant confirms it.**
2. Printable books export as **CSV, printable web page and PDF**.
3. Measure speed locally now. The staging-host measurement is "not covered" until S9.
4. Drill-down stops at journal, source and external references. Documents come with S6.

## Design notes (proposed, not yet built or tested)
- `journal_line` has no status or posting sequence. The POC speed figures (0.39 s, one year, 10M lines) did not
  filter drafts. Proposed: a migration `0015` that adds `chain_seq` to lines, set by `gl.post_journal` while the
  journal is still a draft (posted lines cannot be updated). It excludes drafts and gives the as-of cut. Add it to
  the report index and **measure again**.
- The as-of value is the ledger's `chain_seq`. Account names are not versioned: a re-run keeps the numbers, but a
  renamed account shows its new name.
- A close does not store the ledger sequence anywhere in the database (only the response and log). "Changes since
  the last close" needs it recorded at close.
- PDF: no library is chosen. Check the licence first (QuestPDF is free only under a revenue limit; PDFsharp/MigraDoc
  is MIT). The Linux image needs fonts for PDF output. Both points are from general knowledge: verify them.
- Large exports: NFR-PERF-003 asks for long reports to run asynchronously. There is no worker yet. Set a size limit
  or raise it with the owner.
- CSV: neutralise cells starting with `= + - @` (account names and descriptions are user text).
- Read access as in S4: any member of the entity or the administrator; add each new endpoint to the access and
  isolation tests.

## Working rules
- Tests first. Account for all 20 case types and keep an `S5_RULE_MATRIX.md`.
- Never edit an applied migration. Invariants in SQL; workflow and permissions in C#.
- Writes go through `Db.Write`.
- Commit and push only when the owner asks; no co-author lines; one commit per concern.
- Re-check S5 and fix confirmed gaps before starting S6.
- Never read or print `.env` values.

## Running tests
PostgreSQL runs in the local container `ledg-poc-pg`. Set `LEDG_TEST_PG` as in the developer guide (section 7), then
`dotnet test Ledg.sln`. Without it, database tests are skipped, so check the Skipped count (106 tests, 0 skipped at handoff).

## Open
- Whether "forms" in PDF also means a single-journal voucher, or only the three books and the trial balance.
- A tax practitioner has not accepted any export layout (E7).
- From S4: reversal and correction are one-person actions under maker-checker; a period can close while an earlier one
  is open; no upgrade test of a database holding journals.

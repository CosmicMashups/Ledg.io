# S5 reports: rules, coverage and open points

Migrations 0015 and 0016, `ReportEndpoints.cs`, `ReportFile.cs`. Tests: `ReportTests.cs` (T), `ReportingDbTests.cs` (D, M4).

## Endpoints (under `/api/entities/{entityId}/reports`)
All are read only. Except the audit trail, they are open to any member of the entity or the administrator, with no second
factor. The audit trail needs the administrator with a recent second factor, as `GET /members` does (owner, 2026-12-10).

| Call | Notes |
|---|---|
| `GET /trial-balance?periodId&asOf` | opening, debit, credit, closing; calculated unclosed earnings |
| `GET /general-ledger?accountId&from&to&asOf&page&pageSize` | running balance; page size 1 to 500 (default 100) |
| `GET /changes-since-close?asOf&closeId&page&pageSize` | journals posted after the latest close at or before `asOf`, or after `closeId` |
| `GET /trial-balance/export?periodId&asOf&format` | `csv`, `html`, `pdf` |
| `GET /books/general-journal?from&to&asOf&format` | |
| `GET /books/general-ledger?from&to&asOf&format` | dates within one fiscal year |
| `GET /books/audit-trail?from&to&asOf&format` | `asOf` is the audit chain sequence; dates are UTC |

Drill-down: trial balance row (`accountId`) -> general ledger row (`journalId`) -> `GET /journals/{id}` (source key and references).

## Rule matrix
| Rule | Enforced in | Test |
|---|---|---|
| Only posted lines are reported | `journal_line.chain_seq`, set only by `gl.post_journal` | D1, T1, T7 |
| A caller cannot set a line's sequence | line insert trigger | D1 |
| A changed line sequence, date or ledger, or a draft line given a sequence, fails verification | `gl.verify_chain_links` | D2, D4 |
| A report at an `asOf` gives the same numbers again | `chain_seq <= asOf` | T3, T7 |
| "Changes since close" compares with the close that existed at `asOf`, and can be repeated | API, `closeId` | T11, T15 |
| PDF word splitting never cuts a character in half; several PDFs render at once | `ReportFile` | F2, T16 |
| Income and expense are refused past the last fiscal year | API | T12 |
| PDF text cannot make a row taller than a page through line breaks | `ReportFile.Wrap` | F1 |
| `asOf` outside 0..head is refused | API | T3 |
| Trial balance equals posted lines; balances | API query | T1 |
| Income and expense restart each fiscal year (PLACEHOLDER, accountant to confirm) | API | T2, T4 |
| Each close records the ledger sequence, once, append only | `gl.close_period`, `gl.period_close` | D3, T6 |
| Exports over `LEDG_EXPORT_MAX_ROWS` (default 20,000) are refused, never cut | API | T9 |
| CSV text cannot run as a formula; HTML is encoded | `ReportFile` | T7, T8 |
| The audit trail shows only this entity's events | API query | T7 |
| Access and isolation | API | T10 |
| Only the administrator with a recent second factor exports the audit trail | API | T13 |

## Coverage by type of case
| Type | Tests | Not covered, and when |
|---|---|---|
| Normal path | T1, T4-T8 | PDF content is checked only for being a PDF; layout was not accepted by anyone |
| Invalid input | T3, T4, T6, T8 | |
| Boundaries | T2, T4 (first and last day, page limits), T9 (row limit) | |
| State and lifecycle | T1 (draft, reversal), T6 (close) | Partly: no report test across reopen and re-close |
| Time and ordering | T2, T3 (back-dated), T6 | |
| Money, units, currency | T1, T2 | Foreign-currency columns are not shown: reports are in functional currency only |
| Uniqueness and relations | T10 (unknown and foreign identifiers) | |
| Authentication and authorisation | T10, T13 (audit trail) | |
| Isolation | T10, T7 | |
| Caller-settable fields | D1, D3 | |
| Retries and idempotency | N/A: reads only | |
| Concurrency | T3 (posting between runs) | Not covered: reports during heavy posting. S9 load test |
| Failure and atomicity | N/A for reads; the close record is written in the close transaction (D3) | |
| Errors | T3, T4, T9, T10 | |
| Audit and tamper evidence | D2, D3, T7 | `gl.period_close` itself is not hashed (the close audit event, which holds the same sequence, is) |
| Database privileges | D3 | |
| Migration and upgrade | M1-M3, M4 (database holding posted journals and drafts) | |
| Performance and capacity | measured locally (see below) | Staging host: not covered until S9. No concurrent users, no p95 |
| Recovery | | S8 |
| Real integrations and delivery | Full suite and PDF output pass in a Linux container with DejaVu fonts; image builds | No staging deploy; CI not run for S5 |
| User interface | N/A until S7 | The printable page was not checked on paper |

## Measured locally (2026-12-10)
PostgreSQL in local Docker, API in-process, Release build. 10M lines / 5M journals, 3 entities, 2020-2026, 100 accounts
each; loaded with triggers off. One entity, one user, median of 10 warm runs (PDF: 2). Not the staging host.

| Request | Time |
|---|---|
| Trial balance, latest month over 7 years of history | 0.71 s (first, cold: 13.1 s) |
| Trial balance, Dec 2020 | 0.62 s |
| General ledger page 1, busiest account (223k lines): 1 month / 1 year / 7 years | 0.06 / 0.05 / 0.05 s |
| General journal, about 1,300 lines: CSV / web page / PDF | 0.02 / 0.01 / 0.64 s |
| General journal, about 13,000 lines: CSV / PDF | 0.15 / 12 s (PDF 2.8 MB) |
| Export over the row limit | refused in 0.14 s |

Not measured: later ledger pages, general ledger and audit-trail exports, the audit-trail query on a large audit table,
posting throughput with the new line update and indexes, concurrent users.

The local container has 64 MB of shared memory; a parallel `count(*)` over the lines failed there with "No space left
on device". The report requests above did not. Check the host's setting at S9.

## Safeguards checked to fail
Removed one at a time, each turned its test red: CSV neutralising (T7), HTML encoding (T8), audit entity filter (T7),
membership check (T10), trial balance as-of (T3). D1-D4, M4, T1-T12 and F1 failed before their code existed.

## Open
- Approvers and outside auditors cannot export the audit trail themselves; the administrator does it for them.
- Audit trail dates are UTC, so a Philippine day starts at 08:00 on the previous date's book. Owner or accountant to decide.
- PDF leaves characters the font lacks (for example Chinese or emoji) blank. CSV and web page keep them.
- The PDF page layout has not been looked at by anyone.
- A PDF near the 20,000-row limit is likely to take about 20 s or more. Owner to decide: lower PDF limit, or a worker.
- Placeholder: the fiscal-year restart and unclosed earnings line await an accountant.
- Exports run in the request, not asynchronously (NFR-PERF-003): there is no worker. The row limit stands in. Owner to decide.
- Account and entity names are not versioned: a re-run keeps the numbers but shows the new name.
- Periods closed before migration 0015 have no recorded sequence.
- Whether "forms" means a single-journal voucher too. Not built.
- A tax practitioner has not accepted any layout (E7).
- FR-TAX-021 (owner, 2026-12-11): exports must follow the government-mandated format. Not confirmed met: only RMC 5-2021 Annex B was read, Annex B item 5 is covered by the CSV export of every report, and no layout has been accepted.
- The audit trail omits user-account events (they belong to the deployment, not an entity).

## Philippine format (BIR RMC 5-2021, Annex B), checked 2026-12-10
Source: <https://bir-cdn.bir.gov.ph/local/pdf/RMC%20No.%205-2021%20Annex%20B.pdf>. Only this annex was read. RR 9-2009 and
RR 16-2006, which it cites, were not read, and no search for later amendments was done beyond a general one.

| Annex B item | State |
|---|---|
| 3a, 3b: general journal and ledger fields (date, reference, explanation, account, debit, credit) | Met (T14) |
| 4: registered name, address, VAT/NON-VAT REG TIN with branch code, software and version, user, date-time stamp | Met once set through `PUT /settings`; otherwise "(not set)" (T14, migration 0016) |
| 5: save as `.csv` or `.dat` | Every report downloads as CSV (T7) and as XLSX (T16, F3; owner, 2026-12-11). Layout rules of RR 16-2006 not checked |
| 8: printable audit trail | Met (T8, T13) |
| 10g: each record stamped with its creator's user ID | In the audit trail only, not on the book lines |
| 10h: totals and out-of-balance check | Totals on journal, ledger and trial balance; the database refuses unbalanced posting |
| 7: ten-year backup | S8 |
| 11: password change every 30 days, lockout, one session per user, server room controls | Not met by Ledg.io; depends on the identity provider and host |
| 1, 2, 6, 9, 12 and 3c-3e: invoices and receipts, BIR forms 2306/2307/2316, sales and purchase journals, inventory book | Not built: no sales, purchase, tax or inventory modules |

This is not an acceptance. A tax practitioner still has to check the printouts, and registering the system with the BIR
is the taxpayer's step.

## PDF layout and formats (2026-12-11)
- Looking at a rendered page showed it was A4 upright, with the last columns cut off. Fixed (F5).
- A long amount could be broken in two. Fixed (F6).
- PDF, the printable page and XLSX now write amounts and dates as the screens do; CSV keeps plain values (F4).

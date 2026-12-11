# S7 finish review (2026-12-10)

DEGRADED: single-context. The impeccable critique and audit were run by the same agent that built the screens, not by two
isolated reviewers, and no scores are given for that reason. The detector (`impeccable detect --json src`) reported nothing.
Screens were judged from the browser tests' screenshots against a stand-in server.

## "Finished means" (S7_DESIGN.md)

| Item | Result |
|---|---|
| The whole flow in a real browser against the real services | Not done: needs the owner's sign-in |
| Journal entry without a mouse; Tab never traps or adds lines | Passes (S4-10) |
| No serious automated accessibility findings | Passes, light and dark |
| Measured contrast in both themes | Passes (`theme.test.ts`) |
| Manual screen-reader pass on the journal table | Not done |
| Targets 44px on touch, 24px with a mouse | Passes (S6-4, S6-5) on journals, overview, periods, reports, preferences |
| 1440, 1280 and 768 wide, usable at phone width | Passes; wide tables scroll inside their own box on phones |
| Tests first, all pass, none skipped | 95 unit, 61 browser, 106 API, 54 database. Some stage 3 to 5 rules have no test (S7_RULE_MATRIX.md) |
| Container build and CI | Not run here: nothing is pushed, and the .NET runtime base image is not on this machine |

## Fixed in this stage
- Links standing alone were under 24px and 44px.
- Warnings, errors and notices lacked their icons, and notices stayed light in the dark theme.
- Check faults were listed at the top only, not beside their lines.
- A filter date that could not be read was ignored without a word.
- Every period button was named only "Close" or "Reopen".
- The file chooser had the browser's default look.

## Open findings
| Priority | Finding |
|---|---|
| P2 | Exports write `-45000.00` and `2026-12-31`; screens write `(45,000.00)` and `31 Dec 2026`. CSV, HTML and PDF agree with each other. Left unchanged, as the design asks |
| P2 | One 800 kB script (240 kB compressed), no splitting by screen |
| P2 | Target sizes are not measured on sign-in, accounts, company, users and roles |
| P3 | The ledger's account chooser is a plain list; the journal's searches by code or name |
| P3 | One stage 3 accessibility test failed once and passed on every rerun; cause unknown |

## Update (2026-12-11)
- Export formats: PDF, web page and XLSX now match the screens (owner). CSV unchanged.
- Target sizes: sign-in, accounts, company, users, roles and fiscal years pass at 24 px and 44 px (S3-20).
- The accessibility test that failed now and then was scanning a screen while it faded in. It now waits.
- Tests added for document download (S6-11) and unsaved changes (S7-1).
- Still open: screen-reader pass, the flow against real sign-in, code dialog and 7-day local copy tests.

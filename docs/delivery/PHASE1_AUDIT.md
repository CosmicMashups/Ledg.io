# Phase 1 audit against "done when" (2026-12-11)

Method: compared each criterion in `PHASE1_SLICE_PLAN.md` with test names, the delivery records and what was observed
today. All 186 .NET tests passed locally. This is not a code review, and a named test was not re-read to confirm it
proves everything its name says.

## Work packages

| Package | Result | Evidence and gap |
|---|---|---|
| S0 Repository and CI | Met | CI green on `main` in `Ledg.io_Dev`; the image runs locally and ran on staging |
| S1 Database | Met | Database tests pass |
| S2 Sign-in and permissions | Met, one setting unchecked | Wrong audience or issuer, expired token and MFA tests exist. "Sign-ups disabled" is a Supabase setting, not checked on either project |
| S3 Configuration | Met | API tests pass |
| S4 Posting API | Met | Posting and race tests pass |
| S5 Reports | **Not met** | Trial balance is tested, but report time was measured only locally, not on the staging host with a loaded data set |
| S6 Documents | Met | Tests with a stand-in store; upload and signed download ran against real Supabase Storage in the restore drill |
| S7 Web client | Met (owner's report) | The owner reports signed-in staging works (2026-12-11, on the Vercel deployment). Screen-reader pass never done |
| S8 Operations | Met (from the record) | Drill of 2026-12-11 in `RESTORE_RUNBOOK.md`, not re-run. Nightly schedule not yet observed; no restore from real production data |
| S9 Deployment | **Not met** | Cloudflare and Render setup written, never run. No tagged release, no live client deployment |

## Differentiating features

| Feature | Result |
|---|---|
| E1 Verifiable books, E2 Preflight, E3 Safe correction, E4 Maker-checker, E5 Safe retry, E6 Reproducible reports | Covered by tests |
| E7 BIR-ready books | Built; acceptance by a tax practitioner is pending |
| E8 Take your books with you | Covered by test O8 |

## Open before real books

- CPA or tax practitioner approval (D10): numbering, rounding, tolerance, chart template, period and year-end policy.
- P0 requirements with no work package: approvals, soft-close, year-end close and carry-forward, control accounts.
- Independent review of the migrations.
- Confirm public sign-up is off and TOTP on in the production Supabase project.
- S5 measurement and S9, above.

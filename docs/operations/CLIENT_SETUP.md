# Preparing the client deployment

Decided by the owner on 2026-12-11: the client's deployment comes first; the startup's comes later. Nothing below has
been done yet. Settings are listed in the root `README.md` and in `RESTORE_RUNBOOK.md`.

## Before any real books go in
| Blocker | Who |
|---|---|
| CPA or tax practitioner approves numbering, rounding, tolerance, chart of accounts template, period and year-end policy (D10) | owner and client |
| P0 requirements with no work package (approvals, soft-close, year-end close, control accounts): schedule each or lower it | owner and client |
| Independent review of the migrations | someone who did not write them |
| Spreadsheet and PDF exports follow the government-mandated format, accepted by a tax practitioner (FR-TAX-021) | owner and tax practitioner |
| Restore drill on a real fresh Supabase project with real Storage and off-site bucket (done 2026-12-11 with test books; repeat from production once it has data) | owner |
| S9: staging is on Vercel; release workflow and runbook are written but not yet run (`RELEASE_RUNBOOK.md`); production host and deployment still to do | owner |

Until then the deployment may hold test or pilot data only.

## Decide first
- Supabase and Render plans. Their current limits, pausing and commercial terms are not verified.
- How long backups are kept (DEC-011, DEC-035).
- Who receives alarms, and who holds the second copy of the age key.

## Account ownership
Decided by the owner on 2026-12-11: the owner, not the client, holds the Supabase, Render, off-site bucket and mail
accounts. Agree these in writing with the client before real books go in:
- the owner processes the client's data for them (privacy obligations need professional review, NFR-PRIV-006);
- who pays, and what happens to the service if payment stops;
- that the client can have a full export (`export`) on request and at the end, and receives each close digest. The
  owner controls both the database and the vault, so a digest held by the client is the independent check;
- who can restore if the owner is unavailable: a second person with account access and the age key.

## Set up, in order
1. Supabase production project (Singapore): public sign-up off, TOTP on, asymmetric signing keys, a private bucket
   `ledg-documents`.
2. A second Supabase project for staging, with test data only.
3. Off-site bucket with another provider, and the age key (`RESTORE_RUNBOOK.md`, "Setting up a deployment").
4. Render service from the image, with the client's variables; run `migrate`, set the `ledg_app` password,
   `create-admin`.
5. Nightly job: secrets in the GitHub environment `production`, then set the **repository** variable `LEDG_OPS_ENABLED`. Check that alarm mail and the heartbeat
   arrive.
6. Restore drill into a temporary project; record it in the runbook.
7. Company details, chart of accounts, fiscal year and users in the app.

The sorting changes to the web client are uncommitted and belong in a release only once committed.

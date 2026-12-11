# S8 operations: design, rules and tests

## Design
- Operations are commands of the same image (`dotnet Ledg.Api.dll <command>`), run by a scheduler outside the
  application, so a sleeping or broken API does not stop backups and a paused database is noticed.
- `ops.job_run` (migration 0018) with `Jobs.Once(job, key)` is the shared piece: send-once, retry after failure,
  failure visible to alarms. `IEmailSender` is the other. Filing reminders (FR-NTF-006) can use both; none are built.
- Off-site is any rclone remote; encryption is age with a public key, so the job cannot read its own backups.
- Chosen without the owner, change if wanted: age, rclone, the daily GitHub Actions runner, 500 MB size limit,
  26 hour overdue window, file layout in the vault.

## Rules
Tests: `tests/Ledg.Api.Tests/OpsTests.cs` (O1 to O11, O13 to O18), `DocumentTests.cs` (O12), `scripts/drill/restore-drill.sh` (D).

| Id | Rule |
|---|---|
| O1 | A job succeeds once per key, also when started 20 times together |
| O2 | A failure is recorded and retried; a run that died is taken over after an hour, a live one is not |
| O3 | Alarms: database size, failed job, no backup for 26 hours |
| O4 | An alarm is mailed once a day; a refused mail is sent next run |
| O5 | Close digests are written once; removing the newest journal and rewinding the head is caught only by them |
| O6 | The vault never replaces a file with a different one, and refuses names outside itself |
| O7 | Documents are copied encrypted and once; a missing or altered file fails the job |
| O8 | A full export reloads into an empty database: same lines, chains verify, documents back, triggers on |
| O9 | An altered export is refused before anything is written |
| O10 | An export is not made from missing or altered documents |
| O11 | A user is linked to a new login on the audit chain |
| O12 | Closing through the API writes the digest to the vault |
| O13 | The nightly step checks the chains, so an entry altered in place is found |
| O14 | A close digest is written even when an earlier history used its number |
| O15 | A restore takes the newest dump that was completely stored |
| O16 | A job still running after an hour is an alarm |
| O17 | One alarm that cannot be mailed does not stop the others |
| O18 | An import refuses an unlisted file, a different document or a different row count |
| D | Dump with age and pg_dump, restore into a fresh Supabase PostgreSQL as its non-superuser owner, same trial balance and privileges, document back, export and import, evidence pack, alarm exit code, tampering found |

Mutation checked (safeguard broken, test failed, restored): O1/O2/O4 claim, O5 digest comparison, O6 overwrite,
O7/O10 document hash, O9 checksum. The tests were written before the code, but were first run after it.

## Case types

| Type | Covered by |
|---|---|
| Normal path | O5, O7, O8, O12, D |
| Invalid input | O6, O9; unknown job or command arguments: not covered by a test |
| Boundaries | database size and 26 hours (O3); exact 80 per cent not tested |
| State and lifecycle | O2, O8 (non-empty target), D (restore into an existing schema refused: read only) |
| Time and ordering | O2, O3, O4; digest newer than the dump: runbook only |
| Money, units, currency | O8 and D compare totals; foreign currency not in the round-trip data |
| Uniqueness and relations | O1, O11 |
| Authentication and authorisation | N/A: no new endpoint; commands need the owner credential |
| Isolation | N/A: operator commands act on the whole deployment |
| Caller-settable fields | N/A |
| Retries and idempotency | O1, O2, O5, O7 |
| Concurrency | O1; two nightly runs at once: by O1 only |
| Failure and atomicity | O2, O4, O9; import failing at document upload: read only |
| Errors | O3, O9, O10, D (exit code) |
| Audit and tamper evidence | O5, O11, D |
| Database privileges | D compares function, table and column privileges after restore |
| Migration and upgrade | 0018 adds a new schema only; empty database (all suites); import of an older schema version: not covered |
| Performance and capacity | Not covered: no large data set or real host (S9) |
| Recovery | D (local). Real fresh Supabase project: not covered, needs the owner |
| Real integrations and delivery | Not covered: Supabase Storage upload (`Put`), off-site provider, SMTP, heartbeat, GitHub nightly workflow |
| User interface | N/A: no screen added |

## Not covered by this slice
- E1 "digest with the customer or CPA": the app offers it at close; handing it over is a procedure, not code.
- Write-once storage depends on the provider's object lock.
- CAS description acceptance and report layouts await a tax practitioner.
- Export is a command, not a button for customers.

## S7 re-check before this slice (2026-12-11)
Rerun and passing: 106 API, 54 database, 124 web unit, 63 browser tests, none skipped, and the container image builds.
The web tests ran on the working tree, which held another session's uncommitted sorting changes. No new S7 defect was
found in the server code read for S8. The open findings in `S7_REVIEW.md` are unchanged; the screen-reader pass and the
end-to-end run against the real services still need the owner.

## Re-check of S6, S7 and S8 (2026-12-11)
Each was shown by a failing test, then fixed.

| Slice | Weakness | Test |
|---|---|---|
| S8 | The nightly job compared digests only, so a posted entry altered in place went unnoticed | O13 |
| S8 | After restoring an older dump, new close digests were skipped because their names were taken | O14 |
| S8 | "Restore the latest" could pick a half-stored dump and fail | O15 |
| S8 | A job whose process died raised no alarm | O16 |
| S8 | One refused mail stopped the remaining alarms | O17 |
| S8 | An import loaded a table or document that had been left out of the checksum list | O18 |
| S8 | `relink-user` could not name a user who has no email | O11 |
| S6, S7 | On a posted journal, an unfinished upload could not be removed or attached again | `e2e/recheck.spec.ts` (S6-10), X15 |
| S7 | A very large amount was silently rounded before it was sent | `journal.test.ts` |

Also fixed, read only (no test): the nightly workflow did not pass the bucket, size limit or mail port settings; the
runbook, client checklist, slice plan and S6 matrix disagreed with the code.

Added coverage with no defect found: the Storage upload request used by restore (X14), against a stand-in.

Open from this re-check, not fixed:
- An amount of 100,000,000,000 or more is now refused by the screen; the database would accept it through the API.
- Drafts kept by the browser stay in local storage after sign-out, for up to 7 days.
- The nightly check downloads every stored digest, so it slows as they accumulate.

CI on `main` failed in the web test step for commits whose code also passed in another run. Under heavy local load the
two screen scans (S5-10) passed their 30 second limit, so the limit is now 90 seconds and CI names failing tests in the
run's annotations. 256 repeated runs under the same load then passed. That this was the CI failure is likely, not
proven: reading the CI log needs a sign-in.

## Real drill (2026-12-11)
Passed against a real Backblaze B2 bucket and a fresh Supabase project (see `RESTORE_RUNBOOK.md`). It found one defect:
with a key limited to one bucket every upload was refused, because the copy tool first tried to create the bucket. Fixed
with `--s3-no-check-bucket`; checked by the drill, with no automated test. The GitHub nightly workflow then passed when run by hand against production (no books yet). Still not run: its schedule,
alarm mail, the heartbeat, and a restore of a production dump.

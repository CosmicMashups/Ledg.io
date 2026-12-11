# Operations and restore runbook (S8)

One deployment has one database, one document bucket and one vault. The startup and the client each have their own
vault and their own age key. Never share either between them.

## What is kept, and where

| Item | Vault name | When | Encrypted |
|---|---|---|---|
| Database dump (schemas `gl`, `iam`, `ledg_meta`, `ops`) | `dumps/<time>.dump.age` and `.sha256` | nightly | yes |
| Attached documents | `objects/<entity>/<id>.age` | nightly, each once | yes |
| Digest of each period close | `digests/close/<audit sequence>-<hash start>.json` | at the close, again nightly if that failed | no (hashes and IDs only) |
| Digest of the current chain heads | `digests/nightly/<time>-<ledger>.json` | nightly | no |

Not kept: Supabase logins (passwords, second factors), project settings, secrets. See "After a restore".

Targets from `PLAN.md` NFR-DR-003 (proposed, not agreed): at most 24 hours of work lost, back within 8 hours.

## Setting up a deployment

1. On a machine that is **not** the job runner, make the key: `age-keygen -o ledg-<deployment>.key`. Keep the file in
   two safe places (password manager and offline). Without it the backups cannot be read by anyone.
2. Create the off-site bucket with a provider other than Supabase. Turn on object lock or versioning with a retention
   period, and give the job a key that cannot delete. The job itself never overwrites, but only the provider can make
   the copies truly write-once. A key limited to one bucket works (found in the 2026-12-11 drill, which needed the job
   not to try creating the bucket).
3. Set the variables below on the scheduler (`.github/workflows/nightly.yml`, or any host that runs the image daily).
4. Give the auditor or the company a copy of each close digest (the close screen offers it). A copy that the operator
   cannot change is the strongest evidence.

| Variable | Meaning |
|---|---|
| `LEDG_MIGRATOR_CONNECTION` (or `LEDG_OPS_CONNECTION`) | owner connection; use the session pooler or direct connection, not the transaction pooler |
| `LEDG_VAULT` | `offsite:bucket/path` (an rclone remote) or a folder |
| `RCLONE_CONFIG_OFFSITE_TYPE` and the provider's other `RCLONE_CONFIG_OFFSITE_*` | the remote named `offsite` |
| `LEDG_BACKUP_RECIPIENT` | the age **public** key (`age1...`) |
| `LEDG_STORAGE_URL`, `LEDG_STORAGE_SERVICE_KEY`, `LEDG_STORAGE_BUCKET` | as for the API |
| `LEDG_DB_SIZE_LIMIT_MB` | default 500; alarm at 80 per cent |
| `LEDG_SMTP_HOST`, `LEDG_SMTP_PORT` (587), `LEDG_SMTP_USER`, `LEDG_SMTP_PASSWORD`, `LEDG_SMTP_FROM`, `LEDG_ALERT_TO` | alarm mail, STARTTLS |
| `LEDG_HEARTBEAT_URL` | an outside "dead man's switch" monitor, pinged only when everything succeeded |

To have the API write the digest at the moment of a close, also set `LEDG_VAULT` and the `RCLONE_CONFIG_*` variables
on the API. Without them the nightly job writes it.

## Daily jobs and alarms

- `job nightly`: dump, documents, digests (then every chain and every stored digest is checked), then the alarm checks.
- `job check`: the alarm checks only. Safe to run as often as wanted.

Exit code 0 means everything succeeded and no alarm is raised.

The deployment administrator also sees the current alarms in the app: a bell in the header, and a dialog that opens
once for each new set. An alarm stays until its cause is gone. Alarm mail is optional; without the mail settings none is
sent. The app cannot show anything while it or the database is down, which is what the heartbeat is for.

| Alarm | Meaning | Do |
|---|---|---|
| `database-size` | at 80 per cent of the limit | raise the plan or the limit |
| `failed:<job>` | the latest run of that job failed; the mail has the reason | fix, then run `job nightly` again |
| `no-backup` | no successful dump for 26 hours | run `job nightly` and read its output |
| job could not run | the database did not answer: paused project, outage or bad credentials | open the Supabase dashboard and resume the project |
| heartbeat missing (from the outside monitor) | the scheduler did not run, or the run failed | check the scheduler first |
| a problem reported in `failed:digests` | a chain does not verify, or the database no longer matches a stored digest | stop: treat as tampering or data loss; keep the vault, find who had owner access |

**Idle pause.** Supabase pauses an unused free project. The daily job queries the database, which is expected to count
as activity. This has not been observed on a real project; the heartbeat and "job could not run" alarms are what
catch a pause.

`ops.job_run` holds every run: `SELECT * FROM ops.job_run ORDER BY started_at DESC LIMIT 20;`

## Restore into a fresh project

Needs: the vault, the age private key, a new Supabase project (database, TOTP on, public sign-up off, asymmetric
signing keys, a private bucket), and Docker or any host that runs the image. Restore the application image version at
least as new as the one that made the dump.

Put the settings in a file (`restore.env`, never committed) with the **new** project's values:
`LEDG_RESTORE_CONNECTION`, `LEDG_MIGRATOR_CONNECTION` (both the new database), `LEDG_VAULT`, `RCLONE_CONFIG_*`,
`LEDG_STORAGE_URL`, `LEDG_STORAGE_SERVICE_KEY`, `LEDG_AUTH_ISSUER`.

Run each step as `docker run --rm --env-file restore.env -v <folder with the key>:/key:ro <image> <command>`. The
container runs as the user `app`, so on Linux the key file must be readable by it. For `export` and `evidence`, also
mount a folder it can write to, such as `-v <folder>:/out`.

1. `restore /key/ledg.key` (add `dumps/<name>.dump.age` for an older dump). It refuses a database that already has a
   Ledg schema. It ends with the verification report.
2. `migrate` (applies anything newer than the dump).
3. In the database: `ALTER ROLE ledg_app LOGIN PASSWORD '<new secret>';`
4. `restore-documents /key/ledg.key`
5. For each person: create the login in the new project's Authentication, then
   `relink-user <email> <new user ID>` (for a user without an email, give the old login ID instead). Roles and history stay; the change is on the audit chain.
6. `verify`. It must end with `VERIFIED`.
7. Point the API at the new project, sign in, compare the trial balance with the last printed one.

### Reading the verification

- `digests held outside: ... missing or different` after a restore usually means the digest is **newer than the
  dump**: work posted after the dump is lost. Confirm from the digest's time that this is the reason, tell the company
  what to enter again, and keep the report. A digest older than the dump that does not match is tampering.
- Those newer digests would fail the nightly check for ever. Once they are explained and recorded, someone with the
  vault provider's administrator access (not the job's key) moves them out of `digests/` and keeps them.
- Retry keys restore with the dump, so a request repeated across a restore is still recognised.

## Take the books out

- `export /out/books.zip`: one CSV per table, the documents and a manifest with a SHA-256 for every file. It is **not
  encrypted** and holds user emails: hand it over securely.
- `import /out/books.zip` (with `LEDG_RESTORE_CONNECTION` set to an empty database): loads it and keeps it only if the
  chains verify and the trial balance equals the exported one. Then do steps 3 and 5 above.
- `evidence /out/evidence.zip`: for an auditor. Verification result, every stored digest, and what the hashes do and
  do not cover.

The checksums catch damage. Someone who rewrites both a file and the manifest is caught only by comparing with the
digests kept outside.

## Restore drill

`docker build -t ledg:drill . && bash scripts/drill/restore-drill.sh` runs the whole path locally. Run it after any
change to migrations or operations code, and once against a real fresh Supabase project before a customer keeps real
books, then every quarter. Record each drill here.

The 2026-12-11 real drill did not read a production database or its Storage (production had no books yet). Run it from
production once it has real data.

| Date | Where | Result |
|---|---|---|
| 2026-12-11 | local containers: Supabase PostgreSQL 17 image as source and fresh targets; storage and off-site remote stood in | passed |
| 2026-12-11 | test books made locally, backed up to a real Backblaze B2 bucket, restored into a fresh real Supabase project with real Storage | passed: chains verify, trial balance, privileges and the document are the same; signed upload and download work; public access refused |
| 2026-12-11 | GitHub nightly workflow, run by hand from the private repository against the production database (no books yet) | passed: one encrypted dump uploaded; nothing to copy or digest. No restore of that dump |

## Known limits

- The dump is made and encrypted on the job runner's disk; it needs room for twice the dump.
- Nightly digests are never pruned and each is read on every run. Review after a year.
- A document removed from a draft stays in the vault until the vault's retention removes it.
- How long to keep copies is not decided (DEC-035, DEC-011): set the bucket's retention only after it is.

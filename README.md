# Ledg.io: Accounting System

Ledg.io is a double-entry accounting system for accountants, bookkeepers and accounting staff. It keeps the books for one or more companies: chart of accounts, journal entry, posting and reversal, period close, trial balance, general ledger, printable books and supporting documents.

Each customer gets a separate deployment with its own database, sign-in project and file storage. The application is online only and in English.

> **Status:** in development, not yet approved for real books. Several accounting policies are placeholders until a CPA or tax practitioner approves them, and the production deployment is not built. See [Client setup](docs/operations/CLIENT_SETUP.md) for the full list of blockers. Use test or pilot data only.

## Contents

- [What it does](#what-it-does)
- [How it works](#how-it-works)
- [Using Ledg.io](#using-ledgio)
- [Run it on your computer](#run-it-on-your-computer)
- [Configuration](#configuration)
- [Command-line operations](#command-line-operations)
- [Working on the code](#working-on-the-code)
- [Deployment and operations](#deployment-and-operations)
- [Troubleshooting](#troubleshooting)
- [Current limits](#current-limits)
- [Documentation](#documentation)

## What it does

| Area | Features |
|---|---|
| Companies | Several legal entities per deployment, each with its own accounts, fiscal years, periods and user roles |
| Chart of accounts | Add and edit accounts, or import them from CSV |
| Journals | Drafts, a check before posting, posting, reversal, and correction (reverse and open a replacement draft in one step) |
| Periods | Fiscal years with twelve monthly periods; close and reopen with a reason |
| Reports | Trial balance, general ledger, changes since the last close, general journal, general ledger book and audit trail, exported as XLSX, CSV, HTML or PDF |
| Documents | Files attached to journals, checked by SHA-256 |
| Verification | Tamper-evident ledger and audit chains that can be checked at any time |
| Operations | Nightly encrypted backup, alarms, restore, and full export and import |

## How it works

```mermaid
flowchart LR
    B[Browser<br>React app] -->|sign in| A[Supabase Auth]
    B -->|REST /api with access token| S[ASP.NET Core API<br>one container, also serves the web app]
    S --> D[(PostgreSQL<br>accounting rules enforced here)]
    S --> F[Private file storage<br>Supabase Storage]
    J[Scheduled jobs<br>same container image] --> D
    J --> V[Off-site vault<br>encrypted backups and digests]
```

- **Sign-in and permissions are separate.** Supabase proves who someone is. Ledg keeps its own users and roles and looks them up on every request, so disabling a user takes effect at once.
- **The server enforces every accounting rule.** Rules that protect the ledger live in the database (balance, immutability, period status). Workflow and permissions live in the C# API. The web app enforces neither.
- **Posted journals never change.** Mistakes are fixed by reversal or correction.
- **Numbers are exact.** Amounts are never silently rounded.
- **Retries are safe.** Calls that create something carry an `Idempotency-Key`, so a repeated request does not create a second record.
- **The books can be verified.** Journals and audit events are hash-chained. Closing a period produces a digest to keep outside the system.

### Roles

Roles are given per company.

| Role | Can do |
|---|---|
| Viewer | Read journals and reports |
| Preparer | Also create, edit and discard drafts, and attach documents |
| Approver | Also post, reverse, correct, close and reopen periods |
| Administrator | Set up companies, accounts, fiscal years, users and roles; export the audit trail; see alarms. Needs the Approver role as well to post |

Posting, reversing, correcting, closing, reopening and every administrator change need a recent authenticator code (valid for 12 hours by default). A company can also turn on maker-checker, so that nobody posts a journal they created or edited.

## Using Ledg.io

### First-time setup (administrator)

1. Create each person's login in Supabase (Authentication, Users). Public sign-up stays off.
2. Register the first administrator with `create-admin` (see [Command-line operations](#command-line-operations)), then sign in and set up an authenticator app.
3. **Settings > Company:** add the company and its details.
4. **Accounts:** add accounts, or use **Import CSV**. The header must be `code,name,type,parent_code,contra`, with type one of `asset`, `liability`, `equity`, `revenue`, `expense`.
5. **Periods:** use **New fiscal year**. It creates twelve monthly periods.
6. **Settings > Users:** add each user with their Supabase user ID and email. Then give them roles per company under **Roles**.

### Daily work

1. Choose the company in the top bar.
2. Select **New journal**, give the date and description, and enter the lines. Press Enter to add a line, or paste rows from a spreadsheet.
3. **Save draft**, then **Check** to see every fault that would stop posting.
4. An approver selects **Post**. The journal gets a number such as `GJ-1`.
5. To fix a posted journal, use **Reverse**, or **Correct** to reverse it and edit a replacement.

Documents can be added to a draft or a posted journal (PDF, JPEG, PNG, WebP, CSV, text, XLSX or DOCX; 20 MB each by default). They cannot be removed once the journal is posted.

### Month end

1. Post or discard all drafts in the period.
2. Review **Reports**: trial balance, general ledger and the books. Export what you need.
3. **Periods:** close the period, then **download the digest** and keep it outside the system.
4. Later, **Reports > Verify books** checks the chains, optionally against a saved digest.

## Run it on your computer

### You need

- Windows with PowerShell (the helper scripts are PowerShell; the application itself also runs in Linux containers)
- .NET 8 SDK
- Node.js 22
- Docker
- A Supabase project for sign-in, with **public sign-up off**, **TOTP on** and **asymmetric signing keys**

### Start

1. Run the script once. It creates `.env.local` and a local PostgreSQL container, then tells you what to fill in.

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\run-local.ps1
   ```

2. Fill in `.env.local`: `SUPABASE_URL`, `SUPABASE_PUBLISHABLE_KEY` (never a secret key), `ADMIN_USER_ID` (the user's ID from Supabase, not the email) and `ADMIN_EMAIL`.
3. Run the script again. It applies migrations, registers the administrator, builds the web app and starts the server at <http://localhost:5080>.

The script does not configure document storage, so attaching documents answers 503 unless you also set `LEDG_STORAGE_URL` and `LEDG_STORAGE_SERVICE_KEY` in the same shell.

### Work on the web app with live reload

With the API running on port 5080, start the Vite development server. It forwards `/api` and `/config.json` to the API (set `LEDG_API_URL` to point elsewhere).

```powershell
npm ci --prefix src/web
```

```powershell
npm run dev --prefix src/web
```

## Configuration

All settings are environment variables. `.env.local` is read only by `run-local.ps1` and is ignored by git.

| Variable | Used for |
|---|---|
| `LEDG_DB_CONNECTION` | API database connection, as the application role `ledg_app` |
| `LEDG_MIGRATOR_CONNECTION` | Owner connection for `migrate`, `create-admin` and operations jobs. Not for the running API |
| `LEDG_AUTH_ISSUER` | `https://<project-ref>.supabase.co/auth/v1` |
| `LEDG_AUTH_PUBLISHABLE_KEY` | Publishable key the browser signs in with. A secret key is refused |
| `LEDG_AUTH_AUDIENCE` | Optional, default `authenticated` |
| `LEDG_AUTH_JWKS_URL` | Optional override for the signing keys address |
| `LEDG_MFA_MAX_AGE_HOURS` | Optional, default 12 |
| `LEDG_STORAGE_URL` | `https://<project-ref>.supabase.co`, for documents |
| `LEDG_STORAGE_SERVICE_KEY` | Storage service key, server only |
| `LEDG_STORAGE_BUCKET` | Optional, default `ledg-documents` (keep it private) |
| `LEDG_MAX_DOCUMENT_BYTES` | Optional document size limit |
| `LEDG_EXPORT_MAX_ROWS` | Optional, default 20,000. Larger exports are refused, never cut |
| `LEDG_OPENAPI` | `true` to serve the API description |

Backup, mail and alarm settings are listed in the [restore runbook](docs/operations/RESTORE_RUNBOOK.md).

The application role `ledg_app` is created without login by migration 0001. Whoever sets up the database enables login and sets its password from a secret:

```sql
ALTER ROLE ledg_app LOGIN PASSWORD '<secret>';
```

## Command-line operations

The same program runs the API and the one-off commands. In a container use `dotnet Ledg.Api.dll <command>`; from the source use `dotnet run --project src/Ledg.Api -- <command>`.

| Command | What it does |
|---|---|
| (none) | Starts the API and web app |
| `migrate` | Applies pending database migrations |
| `create-admin <subject> [email]` | Registers the first administrator |
| `job nightly` | Backup, document copy, digests and alarm checks |
| `job check` | Alarm checks only |
| `verify` | Checks the ledger and audit chains |
| `export <file.zip>` | Full copy of the books (not encrypted) |
| `import <file.zip>` | Loads an export into an empty database |
| `evidence <file.zip>` | Verification results and digests for an auditor |
| `restore <age-key-file> [dump]` | Restores a backup into a fresh database |
| `restore-documents <age-key-file>` | Puts documents back into storage |
| `relink-user <email or old ID> <new ID>` | Links a user to a new login after a restore |

For a Supabase database, `scripts\migrate.cmd` asks for the session pooler connection string and password, then migrates.

Health checks: `GET /health/live` (the process is up) and `GET /health/ready` (the database answers).

## Working on the code

### Layout

| Path | Contents |
|---|---|
| `src/Ledg.Api/` | API endpoints, authorisation, reports, documents and operations commands (`Ops/`) |
| `src/Ledg.Migrations/` | Migration runner and user provisioning |
| `src/web/` | React, TypeScript and Vite web app (`src/pages`, `src/ui`, `src/lib`, `e2e`) |
| `db/migrations/` | Forward-only SQL, embedded into `Ledg.Migrations` |
| `tests/` | Database tests (`Ledg.Db.Tests`) and API tests (`Ledg.Api.Tests`) |
| `scripts/` | Local run, migration and restore drill |
| `docs/` | Plan, architecture, decisions and delivery records |
| `ledg-poc/` | Throw-away proof of concept; not part of the product |

### Tests

Database and API tests need a PostgreSQL superuser connection with `max_connections=400`. A disposable one:

```powershell
docker run -d --name ledg-test-pg -p 127.0.0.1:55434:5432 -e POSTGRES_PASSWORD=test postgres:16 -c max_connections=400
```

```powershell
$env:LEDG_TEST_PG = "Host=localhost;Port=55434;Username=postgres;Password=test;Database=postgres"; dotnet test Ledg.sln
```

Check that no test was reported as skipped. For the web app:

```powershell
npm test --prefix src/web
```

The end-to-end tests run against a built copy of the app:

```powershell
npm run build --prefix src/web
```

```powershell
npm run e2e --prefix src/web
```

Playwright needs its browser once: `npx playwright install chromium` inside `src/web`. CI ([ci.yml](.github/workflows/ci.yml)) runs all of the above and builds the container image on every push and pull request.

### Rules for changes

- Never edit an applied migration. Add a new numbered file in `db/migrations/`.
- Put invariants in SQL, and workflow and permissions in C#. Do not do both, and do not rely on the web app.
- Posting preflight (`gl.preflight_journal`) mirrors the posting triggers. Change both together.
- `docs/openapi.json` is the contract the web client is generated from. After changing the API, regenerate it by running the tests once with `LEDG_UPDATE_OPENAPI=1`; `npm run build` then refreshes the client types.
- Write tests first.
- No emojis in code, documents or the interface.

## Deployment and operations

The [Dockerfile](Dockerfile) builds one image that serves the web app and the API on port 8080. The same image runs everywhere; only the settings differ. Migrations are a separate release step and never run on startup.

For a new deployment: create the Supabase project and private bucket, run `migrate`, set the `ledg_app` password, run `create-admin`, then set up backups.

- [Client setup](docs/operations/CLIENT_SETUP.md): blockers, ownership and setup order
- [Repositories](docs/operations/REPOSITORIES.md): staging and production releases
- [Release runbook](docs/operations/RELEASE_RUNBOOK.md): deploying, migrations and rollback
- [Adding an administrator](docs/operations/ADD_ADMINISTRATOR.md)
- [Restore runbook](docs/operations/RESTORE_RUNBOOK.md): backups, alarms, restore and export

The [nightly workflow](.github/workflows/nightly.yml) runs only when the repository variable `LEDG_OPS_ENABLED` is `true`.

## Troubleshooting

| Problem | Likely cause and fix |
|---|---|
| Every signed-in request is rejected | `LEDG_AUTH_ISSUER` is not set or wrong, the project does not use asymmetric signing keys, or the user has not been added in Ledg |
| Sign-in page cannot reach sign-in | `LEDG_AUTH_PUBLISHABLE_KEY` is missing, or a secret key was set and refused |
| `/health/ready` returns 503 | `LEDG_DB_CONNECTION` is missing, or the database is stopped or paused |
| `mfa_required` | Enter a new authenticator code |
| `maker_checker` | Someone who did not create or edit the draft must post it |
| `period_not_open` or `no_period` | Create the fiscal year, or reopen the period |
| `stale_version` | Someone else changed the draft. Reload before editing or posting |
| Documents answer 503 (`storage_unavailable`) | Storage settings are missing or storage is unreachable |
| PDF export fails on Linux | Install `fonts-dejavu-core` (the image has it) |

## Current limits

- Reports are in the company's functional currency only. Foreign-currency lines can be recorded, but there is no revaluation.
- Approval thresholds, soft-close, year-end close and control accounts are not built.
- No accounts payable, receivable, bank, tax, payroll or fixed asset modules, and no integrations yet.
- Rounding, numbering, role separation and fiscal-year restart rules are placeholders awaiting an accountant.
- Printed books have not been accepted by a tax practitioner.

## Documentation

| Topic | Where |
|---|---|
| Documentation index | [docs/README.md](docs/README.md) |
| Product plan and requirements | [docs/product/PLAN.md](docs/product/PLAN.md) |
| Architecture | [Essentials](docs/architecture/ARCHITECTURE-ESSENTIALS.md), [full](docs/architecture/ARCHITECTURE.md) |
| Posting API rules and errors | [S4 rule matrix](docs/delivery/S4_RULE_MATRIX.md) |
| Reports | [S5 rule matrix](docs/delivery/S5_RULE_MATRIX.md) |
| Documents | [S6 rule matrix](docs/delivery/S6_RULE_MATRIX.md) |
| Web app design | [S7 design](docs/delivery/S7_DESIGN.md) |
| API contract | [docs/openapi.json](docs/openapi.json) |

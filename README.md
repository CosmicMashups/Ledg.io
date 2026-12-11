# Ledg
From-scratch ASP.NET Core API over PostgreSQL, one container. Scheduled work runs as commands of the same image. See [`docs/`](docs/README.md) for plan, architecture, decisions, POC results and the Phase 1 slice plan.

- `db/migrations/` forward-only SQL; embedded in `Ledg.Migrations`; `dotnet Ledg.Api.dll migrate` applies them (env `LEDG_MIGRATOR_CONNECTION`).
- The application role `ledg_app` is created NOLOGIN by migration 0001; provisioning enables login and sets its password from a secret.
- Runtime env: `LEDG_DB_CONNECTION` (application role). Health: `/health/live`, `/health/ready`.
- Sign-in: `LEDG_AUTH_ISSUER` (`https://<project-ref>.supabase.co/auth/v1`); optional `LEDG_AUTH_AUDIENCE` (default `authenticated`), `LEDG_AUTH_JWKS_URL`, `LEDG_MFA_MAX_AGE_HOURS` (default 12). The identity project must use asymmetric signing keys, with public sign-up disabled and TOTP enabled.
- Web client: `src/web` (`npm ci`, `npm run dev` with the API on port 5080, or `npm run build`). The server needs `LEDG_AUTH_PUBLISHABLE_KEY` (the publishable key, never a secret one) so the browser can sign in; the Docker image builds and serves the client.
- First administrator: `dotnet Ledg.Api.dll create-admin <subject> [email]` (needs `LEDG_MIGRATOR_CONNECTION` and `LEDG_AUTH_ISSUER`). The administrator then manages users, roles, companies, accounts and fiscal years through `/api`.
- Journals (draft, preflight, post, reverse, correct), period close and verification: see [`docs/delivery/S4_RULE_MATRIX.md`](docs/delivery/S4_RULE_MATRIX.md).
- Tests need a PostgreSQL superuser connection: `LEDG_TEST_PG="Host=localhost;Port=5432;Username=postgres;Password=...;Database=postgres" dotnet test` (use `max_connections=400`).

- Reports and printable books, and the entity details they need (`PUT /settings`): see [`docs/delivery/S5_RULE_MATRIX.md`](docs/delivery/S5_RULE_MATRIX.md). PDF output needs `fonts-dejavu-core` on Linux (the image has it).
- Documents on journals: `LEDG_STORAGE_URL` (`https://<project-ref>.supabase.co`), `LEDG_STORAGE_SERVICE_KEY` (server only), optional `LEDG_STORAGE_BUCKET` (default `ledg-documents`, private) and `LEDG_MAX_DOCUMENT_BYTES`. Without the first two, document calls answer 503. See [`docs/delivery/S6_RULE_MATRIX.md`](docs/delivery/S6_RULE_MATRIX.md).
- Backups, alarms, restore, export: `job nightly`, `restore`, `export`, `import`, `verify`; see [`docs/operations/RESTORE_RUNBOOK.md`](docs/operations/RESTORE_RUNBOOK.md).

`ledg-poc/` holds the throw-away proof-of-concept spike and its results; it is not part of the product build.

# Ledg
From-scratch ASP.NET Core API + worker (one container) over PostgreSQL. See [`docs/`](docs/README.md) for plan, architecture, decisions, POC results and the Phase 1 slice plan.

- `db/migrations/` forward-only SQL; embedded in `Ledg.Migrations`; `dotnet Ledg.Api.dll migrate` applies them (env `LEDG_MIGRATOR_CONNECTION`).
- The application role `ledg_app` is created NOLOGIN by migration 0001; provisioning enables login and sets its password from a secret.
- Runtime env: `LEDG_DB_CONNECTION` (application role). Health: `/health/live`, `/health/ready`.
- Tests need a PostgreSQL superuser connection: `LEDG_TEST_PG="Host=localhost;Port=5432;Username=postgres;Password=...;Database=postgres" dotnet test` (use `max_connections=400`).

`ledg-poc/` holds the throw-away proof-of-concept spike and its results; it is not part of the product build.

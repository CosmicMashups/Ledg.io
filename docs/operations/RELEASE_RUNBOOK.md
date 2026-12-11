# Release runbook (S9)

Status: nothing here has been run. Staging was deployed by hand to Vercel on 2026-12-11; the owner then chose
Cloudflare for the web client and Render for the API.

The browser talks only to the Cloudflare address. A small Worker (`cloudflare/worker.js`) serves the built web client
and passes `/api`, `/config.json` and `/health` to Render, so there is no CORS to configure. The Render image also
holds the web client; it is not the address people use.

## The two deployments

| | Staging | Production |
|---|---|---|
| Repository (git remote) | `Ledg.io_Dev` (`new-origin`) | `Ledg.io` (`origin`) |
| `LEDG_DEPLOY_TARGET` | `staging` | `production`, set only when the blockers in `CLIENT_SETUP.md` are cleared |
| Supabase project | `abywngjaehdkvfehjasb`, Tokyo | `ilupgoovzbuclxsaxfwe`, Mumbai |
| `LEDG_WORKER_NAME` | `ledg-staging` | `ledg` |

Render runs the API in Singapore (`render.yaml`), as S9 asks. Neither database is there, so every query crosses
regions; moving one means a new Supabase project and a restore. Plan limits and commercial terms of Render and
Cloudflare have not been verified. Render's free plan sleeps when idle.

## One-time setup, for each repository

1. Render: New, Blueprint, and connect the repository (it reads `render.yaml` from `main`). Enter the values it asks
   for. `LEDG_DB_CONNECTION` uses the session pooler and the login `ledg_app.<project ref>`:
   `Host=<pooler host>;Port=5432;Database=postgres;Username=ledg_app.<ref>;Password=<new password>;SSL Mode=Require;Maximum Pool Size=5`.
   Set that password in the database with `ALTER ROLE ledg_app LOGIN PASSWORD '<new password>';`.
2. Do the first migration and `create-admin` by hand (`ADD_ADMINISTRATOR.md`). The pre-release backup needs the
   schema to exist. Staging already has both.
3. Cloudflare: create an API token from the "Edit Cloudflare Workers" template and note the account ID. The Worker is
   created by the first release, at `https://<worker name>.<your subdomain>.workers.dev`.
4. In GitHub, create the environment (`staging` or `production`) and set:

| Kind | Name | Where it comes from |
|---|---|---|
| Secret | `LEDG_MIGRATOR_CONNECTION` | Supabase, session pooler, owner login |
| Secret | `RENDER_DEPLOY_HOOK` | Render service, Settings, Deploy Hook |
| Secret | `CLOUDFLARE_API_TOKEN`, `CLOUDFLARE_ACCOUNT_ID` | step 3 |
| Variable | `LEDG_API_URL` | the Render address, such as `https://ledg-api.onrender.com`, no trailing slash |
| Variable | `LEDG_APP_URL` | the Cloudflare address, no trailing slash |
| Variable | `LEDG_WORKER_NAME` | table above |
| Variable | `LEDG_SUPABASE_URL` | `https://<project ref>.supabase.co` |
| Production only | `LEDG_VAULT`, `OFFSITE_*`, `LEDG_BACKUP_RECIPIENT` | `RESTORE_RUNBOOK.md`, as for the nightly job |

5. Set the **repository** variable `LEDG_DEPLOY_TARGET`.

## Release

1. Merge to `main` and push it to staging. Wait for CI.
2. Tag and release to staging:

```powershell
git tag v0.1.0
```

```powershell
git push new-origin main v0.1.0
```

3. Sign in on staging and try what changed. The workflow's smoke test does not sign in.
4. Release the same tag to production:

```powershell
git push origin main v0.1.0
```

Nothing in the production workflow can see whether staging passed: step 3 is yours to check.

The workflow runs the tests, builds the image, backs up (production only), migrates, deploys, then checks readiness,
the Supabase project the app points at, and that the API refuses a request without a sign-in.

## Migrations

- Forward-only. Never edit an applied file: the runner refuses it by checksum. Fix with a new file.
- Each file runs in its own transaction. If one fails, earlier files stay applied and the app is not deployed.
- Staging first, then production, with the same files.
- The old app keeps serving while migrations run, and must keep working after a rollback. So add first (columns,
  tables), and remove or rename only in a later release, once no deployed version uses the old shape.

## Rollback

**The API.** In the Render service, open Events (or Deploys), pick the last good deploy and choose Rollback.

**The web client.** Return to the previous version:

```powershell
npx --yes wrangler@4.173.1 rollback --name ledg-staging
```

Roll both back together when the release changed what the API sends.

**The database** is not rolled back by this. Prefer a new migration that corrects the fault. If data is damaged,
restore the pre-release dump into a fresh project (`RESTORE_RUNBOOK.md`); everything entered after the dump is lost and
must be entered again.

## When a release fails

| Stopped at | State | Do |
|---|---|---|
| Tests, settings or build | Nothing changed | Fix and tag a new version |
| Backup | Nothing changed | Fix the vault settings; do not skip the backup |
| Migrations | Old app running; earlier files of this release may be applied | Fix the failing file (it was not applied) and tag again |
| API deploy | Old app running on the new schema | Read the Render log, then re-run the job |
| Web deploy | New API, old web client | Re-run the job |
| Smoke test | New app is live | Roll back, then investigate |

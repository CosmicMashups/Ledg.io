# Release runbook (S9)

Status: staging was deployed by hand on 2026-12-11. The tagged release workflow, the rollback steps and everything for
production are written but have not been run.

## The two deployments

| | Staging | Production |
|---|---|---|
| Repository (git remote) | `Ledg.io_Dev` (`new-origin`) | `Ledg.io` (`origin`) |
| `LEDG_DEPLOY_TARGET` | `staging` | `production`, set only when the blockers in `CLIENT_SETUP.md` are cleared |
| Supabase project | `abywngjaehdkvfehjasb`, Tokyo | `ilupgoovzbuclxsaxfwe`, Mumbai |
| `LEDG_VERCEL_REGION` (next to the database) | `hnd1` | `bom1` |

S9 asks for Singapore. Neither database is there; moving one means a new Supabase project and a restore.
Production on Vercel is not yet accepted (ADR-015), and client work needs a paid Vercel plan.

## One-time setup, for each repository

1. Create the Vercel project and set the application variables on it (staging: `scripts\deploy-staging.ps1` does this).
   For the application login, set a new `ledg_app` password in the database.
2. Do the first migration and `create-admin` by hand (`ADD_ADMINISTRATOR.md`). The pre-release backup needs the
   schema to exist.
3. Do not connect the Vercel project to Git: this workflow is the only thing that deploys.
4. In GitHub, create the environment (`staging` or `production`) and set:

| Kind | Name | Where it comes from |
|---|---|---|
| Secret | `LEDG_MIGRATOR_CONNECTION` | Supabase, session pooler, owner login |
| Secret | `VERCEL_TOKEN` | Vercel account settings, Tokens. One token can reach every project of the account |
| Secret | `VERCEL_ORG_ID`, `VERCEL_PROJECT_ID` | `.vercel/project.json` after `vercel link` |
| Variable | `LEDG_APP_URL` | such as `https://ledg-staging.vercel.app`, no trailing slash |
| Variable | `LEDG_SUPABASE_URL` | `https://<project ref>.supabase.co` |
| Variable | `LEDG_VERCEL_REGION` | table above |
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

**The application.** List the deployments, then return to the last good one:

```powershell
npx --yes vercel@69.0.0 ls ledg-staging
```

```powershell
npx --yes vercel@69.0.0 rollback <deployment address>
```

The Hobby plan can only return to the previous deployment. After a rollback, Vercel stops moving the address to new
deployments until you promote one (`vercel promote <deployment address>`).

**The database** is not rolled back by this. Prefer a new migration that corrects the fault. If data is damaged,
restore the pre-release dump into a fresh project (`RESTORE_RUNBOOK.md`); everything entered after the dump is lost and
must be entered again.

## When a release fails

| Stopped at | State | Do |
|---|---|---|
| Tests, settings or build | Nothing changed | Fix and tag a new version |
| Backup | Nothing changed | Fix the vault settings; do not skip the backup |
| Migrations | Old app running; earlier files of this release may be applied | Fix the failing file (it was not applied) and tag again |
| Deploy | Old app running on the new schema | Re-run the job |
| Smoke test | New app is live | Roll back, then investigate |

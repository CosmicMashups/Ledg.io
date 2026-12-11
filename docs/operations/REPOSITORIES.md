# Staging and production repositories

Decided by the owner on 2026-12-11: two GitHub repositories fed from one local repository. The code is the same in
both, so there are no staging or production folders. What differs is the settings held by each repository and host.

| | Staging | Production |
|---|---|---|
| Git remote | `new-origin` | `origin` (`CosmicMashups/Ledg.io`) |
| Receives | work branches and `main`, any time | `main` only, a commit already tried on staging |
| Supabase project | `abywngjaehdkvfehjasb` (in `.env.restore`) | the existing one, `ilupgoovzbuclxsaxfwe` |
| Nightly job | off (`LEDG_OPS_ENABLED` unset) | on, with the `production` environment's secrets |

## Setup (done 2026-12-11)
`new-origin` is `https://github.com/CosmicMashups/Ledg.io_Dev.git`. A plain `git push` goes there, so that nothing
reaches production by habit (`git config remote.pushDefault new-origin`).

## Daily work and release
Try a change on staging:

```powershell
git push new-origin main
```

Release the same commit to production once CI and the staging check pass:

```powershell
git push origin main
```

Never commit to the production repository directly (for example in the GitHub web editor): the two histories would
split. Migrations are applied to staging first, then production, with the same files.

Tagged releases, rollback and migrations are in [RELEASE_RUNBOOK.md](RELEASE_RUNBOOK.md).

## Before relying on it
- `origin` is public. Make it private if the production repository should not be readable. Check what your GitHub plan
  allows for environment secrets and branch protection on private repositories; this has not been verified.
- Settings and secrets are entered in each repository and host separately. Nothing is copied by a push.

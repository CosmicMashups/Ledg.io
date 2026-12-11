# Adding an administrator login

A login needs two things:

1. a user in the deployment's Supabase project, which holds the email and password;
2. a record in the Ledg.io database that gives that user ID access.

With only the first, sign-in succeeds but the app says "Your login is not set up in Ledg.io" and shows the user ID.

## 1. Create the login in Supabase

1. Open the Supabase project of the deployment you mean. Check the project reference in the dashboard address.
   Staging is `abywngjaehdkvfehjasb`.
2. Go to Authentication, Users, then Add user, Create new user.
3. Enter the email and a password, tick Auto confirm user, and create it.
4. Copy the **User UID**. It looks like `1b2c3d4e-0000-0000-0000-000000000000`.

Skip this if the user is already listed and confirmed.

## 2. Give the user access

### If you already have an administrator

In Ledg.io, open the Users tab of the administration screen, choose Add user, paste the User UID, tick the
administrator option and save. Administrator changes need a recent authenticator code.

### For the first administrator

Run `create-admin` from the repository folder in PowerShell. It needs the .NET 8 SDK and the deployment's owner
(migrator) connection, in this form, using the session pooler (port 5432) and not the transaction pooler:

```
Host=<pooler host>;Port=5432;Database=postgres;Username=postgres.<project ref>;Password=<database password>;SSL Mode=Require
```

Set the connection. The prompt hides what you paste, so it stays out of your command history:

```powershell
$env:LEDG_MIGRATOR_CONNECTION = [Net.NetworkCredential]::new('', (Read-Host 'Migrator connection' -AsSecureString)).Password
```

Set the sign-in issuer of the **same** project:

```powershell
$env:LEDG_AUTH_ISSUER = 'https://<project ref>.supabase.co/auth/v1'
```

Register the administrator (the email is optional, and is only what the Users list shows):

```powershell
dotnet run --project src\Ledg.Api -- create-admin <User UID> <email>
```

It prints `Administrator ready:` followed by the Ledg.io user ID. Running it again for the same user is safe: it makes
that user an administrator and re-enables them if disabled.

Remove the connection from the shell afterwards:

```powershell
Remove-Item Env:LEDG_MIGRATOR_CONNECTION, Env:LEDG_AUTH_ISSUER
```

## 3. Sign in

Reload the app and sign in, then set up an authenticator app. Posting, closing and administrator changes ask for a
recent code.

An administrator cannot post journals with that right alone: give the user the Approver role as well.

## Problems

| What you see | Cause |
|---|---|
| `400` from `/auth/v1/token` at sign-in | Wrong password, unconfirmed user, or the user exists in another Supabase project |
| "Your login is not set up in Ledg.io" | Step 2 is missing, or it was run with another project's issuer or database |
| `create-admin` cannot connect | Wrong connection string or password, or the project is paused |

## Related

After restoring a database into a new Supabase project, do not create a second administrator for an existing person.
Point their record at the new login with `relink-user <email or old ID> <new ID>`, which keeps roles and history. See
[RESTORE_RUNBOOK.md](RESTORE_RUNBOOK.md).

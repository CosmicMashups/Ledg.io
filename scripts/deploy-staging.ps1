# Deploys staging to Vercel: one container that serves both the API and the web client.
# Needs Docker running, a signed-in Vercel CLI (npx vercel@69.0.0 login) and the staging connection in .env.restore.
# Run: powershell -ExecutionPolicy Bypass -File scripts\deploy-staging.ps1
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)

$project = 'ledg-staging'
$stagingRef = 'abywngjaehdkvfehjasb'   # never point this at production
$vercel = 'vercel@69.0.0'

function Assert-Done($what) { if ($LASTEXITCODE -ne 0) { throw "$what failed." } }

$v = @{}
Get-Content .env.restore | Where-Object { $_ -match '^\s*([A-Z0-9_]+)\s*=(.*)$' } | ForEach-Object { $v[$Matches[1]] = $Matches[2].Trim().Trim('"') }
foreach ($name in 'LEDG_MIGRATOR_CONNECTION', 'LEDG_AUTH_ISSUER', 'LEDG_STORAGE_URL', 'LEDG_STORAGE_SERVICE_KEY', 'LEDG_STORAGE_BUCKET') {
    if (-not $v[$name]) { throw "$name is missing from .env.restore." }
}
foreach ($name in 'LEDG_MIGRATOR_CONNECTION', 'LEDG_AUTH_ISSUER', 'LEDG_STORAGE_URL') {
    if ($v[$name] -notlike "*$stagingRef*") { throw "$name in .env.restore is not the staging project. Nothing was changed." }
}

$db = New-Object System.Data.Common.DbConnectionStringBuilder
$db.set_ConnectionString($v.LEDG_MIGRATOR_CONNECTION)

npx --yes $vercel whoami; Assert-Done 'Checking the Vercel sign-in (run: npx vercel@69.0.0 login)'

$key = Read-Host 'Staging publishable key (Supabase dashboard, Project Settings, API keys; sb_publishable_...)'
if ($key -notlike 'sb_publishable_*' -and $key -notlike 'eyJ*') { throw 'That is not a publishable key. Nothing was changed.' }

# database: pending migrations, then a new password for the application login
$env:LEDG_MIGRATOR_CONNECTION = $v.LEDG_MIGRATOR_CONNECTION
dotnet run --project src\Ledg.Api -- migrate; Assert-Done 'Migrating'
Remove-Item Env:LEDG_MIGRATOR_CONNECTION

$appPassword = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
$env:PGPASSWORD = $db['password']
"ALTER ROLE ledg_app LOGIN PASSWORD '$appPassword'" |
    docker run -i --rm -e PGPASSWORD -e PGSSLMODE=require postgres:17 psql -q -v ON_ERROR_STOP=1 -h $db['host'] -p $db['port'] -U $db['username'] -d $(if ($db['database']) { $db['database'] } else { 'postgres' })
$done = $LASTEXITCODE
Remove-Item Env:PGPASSWORD
if ($done -ne 0) { throw 'Setting the application password failed.' }

# Vercel project and its settings
npx --yes $vercel project create $project   # fails harmlessly if it already exists; linking is what must work
npx --yes $vercel link --yes --project $project;Assert-Done 'Linking the Vercel project'
npx --yes $vercel project update $project --framework container --yes; Assert-Done 'Setting the project to build the Dockerfile'

$appUser = 'ledg_app.' + $stagingRef
$database = if ($db['database']) { $db['database'] } else { 'postgres' }
$settings = [ordered]@{
    PORT                      = '8080'
    LEDG_DB_CONNECTION        = "Host=$($db['host']);Port=5432;Database=$database;Username=$appUser;Password=$appPassword;SSL Mode=Require;Maximum Pool Size=5"
    LEDG_AUTH_ISSUER          = $v.LEDG_AUTH_ISSUER
    LEDG_AUTH_PUBLISHABLE_KEY = $key
    LEDG_STORAGE_URL          = $v.LEDG_STORAGE_URL
    LEDG_STORAGE_SERVICE_KEY  = $v.LEDG_STORAGE_SERVICE_KEY
    LEDG_STORAGE_BUCKET       = $v.LEDG_STORAGE_BUCKET
}
foreach ($name in $settings.Keys) {
    npx --yes $vercel env add $name --environment production --value $settings[$name] --sensitive --force --yes
    Assert-Done "Setting $name"
}

# "production" here is the stable address of the staging project
npx --yes $vercel deploy --prod --yes; Assert-Done 'Deploying'
Write-Host 'Done. Send the address above to check it.'

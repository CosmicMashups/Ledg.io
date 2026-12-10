# Runs Ledg.io on this computer against your Supabase project, with its own database in Docker.
# Fill in .env.local (git ignores it), then: powershell -ExecutionPolicy Bypass -File scripts\run-local.ps1
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)

$file = '.env.local'
if (-not (Test-Path $file)) {
    Set-Content $file -Encoding ascii -Value @(
        '# Supabase dashboard: Project Settings. The publishable key, never a secret key.'
        'SUPABASE_URL='
        'SUPABASE_PUBLISHABLE_KEY='
        '# Supabase dashboard: Authentication, Users. The ID and email of the user who will be administrator.'
        'ADMIN_USER_ID='
        'ADMIN_EMAIL='
        '# Local database passwords, made by this script.'
        "LOCAL_DB_OWNER_PASSWORD=$([guid]::NewGuid().ToString('N'))"
        "LOCAL_DB_APP_PASSWORD=$([guid]::NewGuid().ToString('N'))"
    )
}
$v = @{}
Get-Content $file | Where-Object { $_ -match '^\s*([A-Z_]+)\s*=(.*)$' } | ForEach-Object { $v[$Matches[1]] = $Matches[2].Trim() }

function Assert-Done($what) { if ($LASTEXITCODE -ne 0) { throw "$what failed." } }

# database
if (-not (docker ps -a --format '{{.Names}}' | Where-Object { $_ -eq 'ledg-dev-pg' })) {
    docker run -d --name ledg-dev-pg -p 127.0.0.1:55433:5432 -v ledg-dev-pg:/var/lib/postgresql/data -e "POSTGRES_PASSWORD=$($v.LOCAL_DB_OWNER_PASSWORD)" -e POSTGRES_DB=ledg postgres:16 | Out-Null
} else { docker start ledg-dev-pg | Out-Null }
Assert-Done 'Starting the database'
foreach ($i in 1..30) { docker exec ledg-dev-pg pg_isready -h 127.0.0.1 -U postgres -q; if ($LASTEXITCODE -eq 0) { break }; Start-Sleep 1 }

$env:LEDG_MIGRATOR_CONNECTION = "Host=localhost;Port=55433;Database=ledg;Username=postgres;Password=$($v.LOCAL_DB_OWNER_PASSWORD)"
dotnet run --project src\Ledg.Api -- migrate; Assert-Done 'Migrating'
"ALTER ROLE ledg_app LOGIN PASSWORD '$($v.LOCAL_DB_APP_PASSWORD)'" | docker exec -i ledg-dev-pg psql -q -v ON_ERROR_STOP=1 -U postgres -d ledg; Assert-Done 'Setting up the application login'

$missing = 'SUPABASE_URL', 'SUPABASE_PUBLISHABLE_KEY', 'ADMIN_USER_ID' | Where-Object { -not $v[$_] }
if ($missing) { Write-Host "The database is ready. Fill in $($missing -join ', ') in $file, then run this again."; exit 1 }

# administrator
if (-not [guid]::TryParse($v.ADMIN_USER_ID, [ref][guid]::Empty)) { throw "ADMIN_USER_ID in $file must be the user's ID from Supabase (like 1b2c3d4e-...), not the email." }
$env:LEDG_AUTH_ISSUER = "$($v.SUPABASE_URL.TrimEnd('/'))/auth/v1"
dotnet run --project src\Ledg.Api -- create-admin $v.ADMIN_USER_ID $v.ADMIN_EMAIL; Assert-Done 'Adding the administrator'

# web client, then the server that serves it
npm ci --prefix src\web; Assert-Done 'Installing the web client'
npm run build --prefix src\web; Assert-Done 'Building the web client'
Remove-Item Env:LEDG_MIGRATOR_CONNECTION
$env:LEDG_DB_CONNECTION = "Host=localhost;Port=55433;Database=ledg;Username=ledg_app;Password=$($v.LOCAL_DB_APP_PASSWORD)"
$env:LEDG_AUTH_PUBLISHABLE_KEY = $v.SUPABASE_PUBLISHABLE_KEY
$env:ASPNETCORE_WEBROOT = Join-Path (Get-Location) 'src\web\dist'
$env:ASPNETCORE_URLS = 'http://localhost:5080'
Write-Host 'Ledg.io: http://localhost:5080  (Ctrl+C stops it)'
dotnet run --project src\Ledg.Api --no-launch-profile

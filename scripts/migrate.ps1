# Applies Ledg's database migrations. Asks for the Supabase session pooler connection string and the password.
$ErrorActionPreference = 'Stop'
$code = 1
try {
    Write-Host 'Supabase > Connect > Session pooler. Paste the connection string (postgresql://...).'
    $uri = (Read-Host 'Session pooler').Trim()

    # The password is asked for separately, so one inside the string (or the [YOUR-PASSWORD] placeholder) is ignored.
    if ($uri -notmatch '^postgres(ql)?://(?<user>[^:@/]+)(:.*)?@(?<host>[^@/:?]+)(:(?<port>\d+))?/(?<db>[^?]+)') {
        throw 'That is not a postgresql:// connection string.'
    }
    $m = $Matches
    $port = if ($m['port']) { $m['port'] } else { '5432' }
    if ($port -eq '6543') { throw 'Port 6543 is the transaction pooler. Copy the session pooler string (port 5432).' }

    $secure = Read-Host 'Database password' -AsSecureString

    $builder = New-Object System.Data.Common.DbConnectionStringBuilder
    $builder['Host'] = $m['host']
    $builder['Port'] = $port
    $builder['Database'] = $m['db']
    $builder['Username'] = [Uri]::UnescapeDataString($m['user'])
    $builder['Password'] = (New-Object System.Net.NetworkCredential('', $secure)).Password
    $builder['SSL Mode'] = 'Require'
    $env:LEDG_MIGRATOR_CONNECTION = $builder.get_ConnectionString()

    Write-Host "Migrating $($m['db']) on $($m['host']) ..."
    dotnet run --project (Join-Path $PSScriptRoot '..\src\Ledg.Api') -- migrate
    $code = $LASTEXITCODE
    if ($code -eq 0) { Write-Host 'Done.' -ForegroundColor Green }
    else { Write-Host "Migration failed (exit code $code). See the error above." -ForegroundColor Red }
}
catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
}
finally {
    Remove-Item Env:LEDG_MIGRATOR_CONNECTION -ErrorAction SilentlyContinue
    Read-Host 'Press Enter to close' | Out-Null
}
exit $code

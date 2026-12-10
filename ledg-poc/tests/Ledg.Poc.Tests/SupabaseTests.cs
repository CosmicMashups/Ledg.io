using System.Text;
using Npgsql;
using Xunit;

namespace Ledg.Poc.Tests;

/// POC-2 Supabase part. Reads LEDG_POC_SUPA_* (from .env). Never prints connection strings.
/// Creates only: public.poc_probe_* tables (dropped at the end) and schema poc_probe (dropped). Touches nothing else.
public class SupabaseTests
{
    private static string? Env(string k) => Environment.GetEnvironmentVariable(k) is { Length: > 0 } v ? v : null;
    private readonly StringBuilder _log = new();
    private void Note(string s) => _log.AppendLine("- " + s);

    private static async Task<NpgsqlConnection> Open(string cs, bool pooling = false, int autoPrepare = 0)
    {
        var b = new NpgsqlConnectionStringBuilder(cs) { Pooling = pooling, MaxAutoPrepare = autoPrepare, Timeout = 20 };
        var c = new NpgsqlConnection(b.ConnectionString); await c.OpenAsync(); return c;
    }
    private static async Task<T> One<T>(NpgsqlConnection c, string sql)
    { await using var cmd = new NpgsqlCommand(sql, c); return (T)(await cmd.ExecuteScalarAsync())!; }
    private static async Task Run(NpgsqlConnection c, string sql)
    { await using var cmd = new NpgsqlCommand(sql, c); await cmd.ExecuteNonQueryAsync(); }

    [SkippableFact(DisplayName = "2.x Supabase: connectivity, default grants (2.6), role limits, pooler behaviour (2.3)")]
    public async Task Supabase()
    {
        var direct = Env("LEDG_POC_SUPA_DIRECT"); var session = Env("LEDG_POC_SUPA_SESSION"); var txn = Env("LEDG_POC_SUPA_TXN");
        Skip.If(direct is null && session is null && txn is null, "LEDG_POC_SUPA_* not set");
        _log.AppendLine("# POC-2 Supabase results — " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm") + "Z\n");
        try
        {
            foreach (var (name, cs) in new[] { ("direct", direct), ("session pooler", session), ("transaction pooler", txn) })
            {
                if (cs is null) { Note($"**{name}**: variable not set, skipped"); continue; }
                try
                {
                    await using var c = await Open(cs);
                    Note($"**{name}**: connected; user=`{await One<string>(c, "select current_user")}`, port={new NpgsqlConnectionStringBuilder(cs).Port}, " +
                         $"PG {await One<string>(c, "show server_version")}, max_connections={await One<string>(c, "show max_connections")}, " +
                         $"superuser={await One<string>(c, "show is_superuser")}");
                }
                catch (Exception e) { Note($"**{name}**: CONNECT FAILED — {e.GetType().Name}: {e.Message}"); }
            }

            if (direct is not null)
            {
                await using var d = await Open(direct);
                // 2.6 default grants on public
                await Run(d, "create table public.poc_probe_t(id int)");
                await Run(d, "create function public.poc_probe_f() returns int language sql as 'select 1'");
                foreach (var r in new[] { "anon", "authenticated", "service_role" })
                {
                    var exists = await One<bool>(d, $"select exists(select 1 from pg_roles where rolname='{r}')");
                    if (!exists) { Note($"role `{r}` does not exist"); continue; }
                    var t = await One<bool>(d, $"select has_table_privilege('{r}','public.poc_probe_t','SELECT,INSERT,UPDATE,DELETE')");
                    var f = await One<bool>(d, $"select has_function_privilege('{r}','public.poc_probe_f()','EXECUTE')");
                    Note($"2.6 default grants on NEW public objects: `{r}` table SELECT/INSERT/UPDATE/DELETE={t}, function EXECUTE={f}");
                }
                await Run(d, "drop table public.poc_probe_t; drop function public.poc_probe_f()");

                // does a schema we create get exposed to API roles by default?
                await Run(d, "create schema poc_probe; create table poc_probe.t(id int)");
                foreach (var r in new[] { "anon", "authenticated", "service_role" })
                {
                    var u = await One<bool>(d, $"select has_schema_privilege('{r}','poc_probe','USAGE')");
                    var t = await One<bool>(d, $"select has_table_privilege('{r}','poc_probe.t','SELECT')");
                    Note($"2.1 new custom schema: `{r}` USAGE={u}, SELECT on its table={t}");
                    Assert.False(u || t, $"{r} can reach a freshly created custom schema");
                }
                await Run(d, "drop schema poc_probe cascade");

                // can the login role create the roles/triggers/functions the ledger needs?
                var canCreateRole = await One<bool>(d, "select rolcreaterole from pg_roles where rolname=current_user");
                var isSuper = await One<bool>(d, "select rolsuper from pg_roles where rolname=current_user");
                Note($"login role: rolcreaterole={canCreateRole}, rolsuper={isSuper}");
                try { await Run(d, "create role poc_probe_role nologin; drop role poc_probe_role"); Note("login role CAN create/drop roles (needed to create ledg_app)"); }
                catch (Exception e) { Note("login role CANNOT create roles — " + e.Message); }
                try { await Run(d, "create database poc_probe_db"); await Run(d, "drop database poc_probe_db"); Note("login role CAN create databases (scratch DBs per test class possible)"); }
                catch (Exception e) { Note("login role CANNOT create databases — " + e.Message.Split('\n')[0]); }
            }

            // 2.3 pooler behaviour, informational
            foreach (var (name, cs) in new[] { ("session pooler", session), ("transaction pooler", txn) })
            {
                if (cs is null) continue;
                try
                {
                    // plain SET leakage across separate client connections
                    await using (var a = await Open(cs)) await Run(a, "set app.poc_leak = 'A'");
                    await using (var b = await Open(cs))
                    {
                        var seen = await One<string>(b, "select coalesce(current_setting('app.poc_leak', true),'')");
                        Note($"2.3 {name}: plain SET from a closed client visible to the next client = {(seen == "A" ? "YES (leak)" : "no")}");
                    }
                    // set_config(local) stays inside its transaction
                    await using (var c = await Open(cs))
                    {
                        await using var tx = await c.BeginTransactionAsync();
                        await Run(c, "select set_config('app.poc_local','B',true)");
                        var inTx = await One<string>(c, "select current_setting('app.poc_local', true)");
                        await tx.CommitAsync();
                        var after = await One<string>(c, "select coalesce(current_setting('app.poc_local', true),'')");
                        Note($"2.3 {name}: SET LOCAL inside tx='{inTx}', after commit='{after}'");
                        Assert.Equal("B", inTx); Assert.True(string.IsNullOrEmpty(after));
                    }
                    // session-level advisory lock held across statements
                    await using (var c = await Open(cs))
                    {
                        await Run(c, "select pg_advisory_lock(424242)");
                        var held = await One<long>(c, "select count(*) from pg_locks where locktype='advisory' and pid=pg_backend_pid()");
                        var held2 = await One<long>(c, "select count(*) from pg_locks where locktype='advisory' and pid=pg_backend_pid()");
                        Note($"2.3 {name}: session advisory lock visible to same client on next statement: {held}/{held2} (0 = silently lost)");
                        try { await Run(c, "select pg_advisory_unlock(424242)"); } catch { }
                    }
                    // prepared statements
                    try
                    {
                        await using var c = await Open(cs, autoPrepare: 10);
                        for (var i = 0; i < 30; i++) await One<int>(c, "select 1");
                        await using var cmd = new NpgsqlCommand("select @x::int", c); cmd.Parameters.AddWithValue("x", 1); await cmd.PrepareAsync();
                        for (var i = 0; i < 5; i++) await cmd.ExecuteScalarAsync();
                        Note($"2.3 {name}: explicit + auto prepared statements OK");
                    }
                    catch (Exception e) { Note($"2.3 {name}: prepared statements FAIL — {e.GetType().Name}: {e.Message.Split('\n')[0]}"); }
                    // the whole posting pattern needs a transaction with FOR UPDATE/SHARE; check a multi-statement tx with a lock works
                    await using (var c = await Open(cs))
                    {
                        await using var tx = await c.BeginTransactionAsync();
                        await Run(c, "select 1"); await Run(c, "select pg_advisory_xact_lock(777)");
                        var n = await One<long>(c, "select count(*) from pg_locks where locktype='advisory' and pid=pg_backend_pid()");
                        await tx.CommitAsync();
                        Note($"2.3 {name}: transaction-scoped advisory lock held within tx: {n}");
                    }
                }
                catch (Exception e) { Note($"2.3 {name}: ERROR — {e.GetType().Name}: {e.Message.Split('\n')[0]}"); }
            }
        }
        finally
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "results"))) dir = dir.Parent;
            if (dir != null) File.WriteAllText(Path.Combine(dir.FullName, "results", "POC-2-supabase.md"), _log.ToString());
        }
    }
}

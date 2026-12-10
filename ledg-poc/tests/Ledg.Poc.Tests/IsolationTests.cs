using Npgsql;
using Xunit;

namespace Ledg.Poc.Tests;

/// POC-2 local part (docs/POC_PLAN.md §4): 2.1 exposure, 2.2 role separation, 2.4 session-state leaks.
/// Supabase-specific facts (2.1 against the real Data API, 2.3 real pooler modes, 2.6) need a real project.
[Collection("pg")]
public class IsolationTests
{
    private readonly PgFixture _pg;
    public IsolationTests(PgFixture pg) => _pg = pg;
    private void Need() => Skip.IfNot(_pg.Available, "LEDG_POC_PG not set");

    [SkippableFact(DisplayName = "2.1a privilege audit: anon/authenticated/PUBLIC hold nothing on schema gl or its relations")]
    public async Task PrivilegeAudit()
    {
        Need();
        await using var o = await _pg.Owner();
        foreach (var role in new[] { "anon", "authenticated", "service_role", "public" })
        {
            Assert.False(await _pg.Scalar<bool>(o, "SELECT has_schema_privilege(@r,'gl','USAGE')", ("r", role)), $"{role} has USAGE on gl");
            var tableHits = await _pg.Scalar<long>(o, @"SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                WHERE n.nspname='gl' AND c.relkind IN ('r','v','m','S') AND
                (has_table_privilege(@r, c.oid, 'SELECT,INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER'))", ("r", role));
            Assert.Equal(0L, tableHits);
        }
    }

    [SkippableFact(DisplayName = "2.1a2 functions: API roles and PUBLIC cannot EXECUTE any gl function; a new public function IS executable (hazard)")]
    public async Task FunctionExposure()
    {
        Need();
        await using var o = await _pg.Owner();
        foreach (var role in new[] { "anon", "authenticated", "service_role" })
            Assert.Equal(0L, await _pg.Scalar<long>(o, @"SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
                WHERE n.nspname='gl' AND has_function_privilege(@r, p.oid, 'EXECUTE')", ("r", role)));
        await _pg.Exec(o, "CREATE FUNCTION public.poc_probe() RETURNS int LANGUAGE sql AS 'SELECT 1'");
        Assert.True(await _pg.Scalar<bool>(o, "SELECT has_function_privilege('anon','public.poc_probe()','EXECUTE')"));
        await _pg.Exec(o, "DROP FUNCTION public.poc_probe()");
    }

    [SkippableFact(DisplayName = "2.1b contrast: a table created in public IS reachable by anon (the hazard), gl is not")]
    public async Task PublicSchemaHazardDemonstrated()
    {
        Need();
        await using var o = await _pg.Owner();
        // Verified on real Supabase: new public tables are not auto-granted; the hazard is an explicit grant or a Dashboard-created exposure.
        await _pg.Exec(o, "CREATE TABLE public.oops_ledger_copy(id int); GRANT SELECT ON public.oops_ledger_copy TO anon");
        Assert.True(await _pg.Scalar<bool>(o, "SELECT has_table_privilege('anon','public.oops_ledger_copy','SELECT')"));
        await _pg.Exec(o, "SET ROLE anon");
        await _pg.Exec(o, "SELECT * FROM public.oops_ledger_copy");
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(o, "SELECT * FROM gl.journal"));
        Assert.Equal("42501", ex.SqlState);
        await _pg.Exec(o, "RESET ROLE");
        await _pg.Exec(o, "DROP TABLE public.oops_ledger_copy");
    }

    [SkippableFact(DisplayName = "2.2a ledg_app cannot DDL, disable triggers, or bypass replication-role")]
    public async Task AppCannotAlterStructure()
    {
        Need();
        await using var a = await _pg.App();
        foreach (var sql in new[]
        {
            "CREATE TABLE gl.hack(id int)",
            "ALTER TABLE gl.journal DISABLE TRIGGER USER",
            "ALTER TABLE gl.journal_line DROP CONSTRAINT journal_line_check",
            "DROP TRIGGER journal_immutable ON gl.journal",
            "SET session_replication_role = replica",
            "CREATE OR REPLACE FUNCTION gl.post_journal(uuid) RETURNS bigint LANGUAGE sql AS 'SELECT 1::bigint'",
        })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(a, sql));
            Assert.True(ex.SqlState is "42501" or "42704" or "42P01", $"{sql} -> {ex.SqlState} {ex.MessageText}");
        }
    }

    [SkippableFact(DisplayName = "2.2a2 self-GRANT is a no-op (PostgreSQL only warns): ledg_app still lacks UPDATE on gl.journal")]
    public async Task SelfGrantIsNoop()
    {
        Need();
        await using var a = await _pg.App();
        await _pg.Exec(a, "GRANT UPDATE ON gl.journal TO ledg_app");
        Assert.False(await _pg.Scalar<bool>(a, "SELECT has_table_privilege('ledg_app','gl.journal','UPDATE')"));
    }

    [SkippableFact(DisplayName = "2.2b ledg_app cannot insert a journal directly in 'posted' state (bypassing numbering, period check and hash chain)")]
    public async Task AppCannotInsertPostedJournal()
    {
        Need();
        var x = await _pg.SeedEntity("2.2b");
        await using var a = await _pg.App();
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(a,
            @"INSERT INTO gl.journal(legal_entity_id, ledger_id, period_id, accounting_date, source_type, status, journal_number)
              VALUES (@e,@l,@p,'2026-01-10','manual','posted',999)", ("e", x.Entity), ("l", x.Ledger), ("p", x.Period)));
        Assert.Contains("draft", ex.MessageText);
    }

    [SkippableFact(DisplayName = "2.2c ledg_app cannot forge chain/hash columns on a draft")]
    public async Task AppCannotForgeChainColumns()
    {
        Need();
        var x = await _pg.SeedEntity("2.2c");
        await using var a = await _pg.App();
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(a,
            @"INSERT INTO gl.journal(legal_entity_id, ledger_id, period_id, accounting_date, source_type, chain_seq, row_hash)
              VALUES (@e,@l,@p,'2026-01-10','manual',1,'\x00')", ("e", x.Entity), ("l", x.Ledger), ("p", x.Period)));
        Assert.Contains("draft", ex.MessageText);
    }

    [SkippableFact(DisplayName = "2.4 session state: plain SET leaks only when the driver does not reset; SET LOCAL never leaks")]
    public async Task SessionStateLeak()
    {
        Need();
        // (a) Npgsql default: connection reset on return -> no leak
        var def = new NpgsqlConnectionStringBuilder(_pg.AppConn) { MaxPoolSize = 1, NoResetOnClose = false };
        NpgsqlConnection.ClearAllPools();
        await using (var c1 = new NpgsqlConnection(def.ConnectionString)) { await c1.OpenAsync(); await _pg.Exec(c1, "SET app.entity_id = 'A'"); }
        await using (var c2 = new NpgsqlConnection(def.ConnectionString))
        { await c2.OpenAsync(); Assert.True(string.IsNullOrEmpty(await _pg.Scalar<string>(c2, "SELECT coalesce(current_setting('app.entity_id', true),'')"))); }

        // (b) NoResetOnClose (needed behind some poolers for performance): plain SET leaks to the next borrower
        var leaky = new NpgsqlConnectionStringBuilder(_pg.AppConn) { MaxPoolSize = 1, NoResetOnClose = true, Pooling = true };
        NpgsqlConnection.ClearAllPools();
        await using (var c1 = new NpgsqlConnection(leaky.ConnectionString)) { await c1.OpenAsync(); await _pg.Exec(c1, "SET app.entity_id = 'A'"); }
        await using (var c2 = new NpgsqlConnection(leaky.ConnectionString))
        { await c2.OpenAsync(); Assert.Equal("A", await _pg.Scalar<string>(c2, "SELECT coalesce(current_setting('app.entity_id', true),'')")); }

        // (c) SET LOCAL inside a transaction never leaks, even with NoResetOnClose
        NpgsqlConnection.ClearAllPools();
        await using (var c1 = new NpgsqlConnection(leaky.ConnectionString))
        {
            await c1.OpenAsync(); await using var tx = await c1.BeginTransactionAsync();
            await _pg.Exec(c1, "SELECT set_config('app.entity_id','B', true)"); await tx.CommitAsync();
        }
        await using (var c2 = new NpgsqlConnection(leaky.ConnectionString))
        { await c2.OpenAsync(); Assert.True(string.IsNullOrEmpty(await _pg.Scalar<string>(c2, "SELECT coalesce(current_setting('app.entity_id', true),'')"))); }
        NpgsqlConnection.ClearAllPools();
    }
}

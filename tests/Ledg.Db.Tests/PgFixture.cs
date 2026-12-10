using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

/// <summary>
/// Creates a scratch database per test class, applies SQL migrations as the owner (superuser in the POC),
/// and hands out connections as the restricted ledg_app role.
/// Set LEDG_TEST_PG to a superuser connection string, e.g.
///   Host=localhost;Port=5432;Username=postgres;Password=...;Database=postgres
/// </summary>
public sealed class PgFixture : IAsyncLifetime
{
    public static readonly string? AdminConn = Environment.GetEnvironmentVariable("LEDG_TEST_PG");
    public bool Available => !string.IsNullOrWhiteSpace(AdminConn);
    private string _db = "";
    public string OwnerConn { get; private set; } = "";
    public string AppConn { get; private set; } = "";

    public async Task InitializeAsync()
    {
        if (!Available) return;
        _db = "ledg_poc_" + Guid.NewGuid().ToString("N")[..10];
        await using (var admin = new NpgsqlConnection(AdminConn))
        {
            await admin.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE {_db}", admin);
            await cmd.ExecuteNonQueryAsync();
        }
        var b = new NpgsqlConnectionStringBuilder(AdminConn!) { Database = _db, MaxPoolSize = 100 };
        OwnerConn = b.ConnectionString;
        var app = new NpgsqlConnectionStringBuilder(OwnerConn) { Username = "ledg_app", Password = "test_app_pw", MaxPoolSize = 100 };
        AppConn = app.ConnectionString;

        await using var roleLock = await RoleLock();

        await using (var o = new NpgsqlConnection(OwnerConn))
        {
            await o.OpenAsync();
            // Stand-ins for Supabase API roles so the exposure tests are meaningful (the migrations never create them).
            await using var roles = new NpgsqlCommand(@"
                DO $$ BEGIN
                  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname='anon') THEN CREATE ROLE anon NOLOGIN; END IF;
                  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname='authenticated') THEN CREATE ROLE authenticated NOLOGIN; END IF;
                  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname='service_role') THEN CREATE ROLE service_role NOLOGIN BYPASSRLS; END IF;
                END $$;
                GRANT USAGE ON SCHEMA public TO anon, authenticated, service_role;", o);
            await roles.ExecuteNonQueryAsync();
        }
        await Ledg.Migrations.MigrationRunner.ApplyAsync(OwnerConn);
        await using (var o = new NpgsqlConnection(OwnerConn))
        {
            await o.OpenAsync();
            // Provisioning step (ops, not a migration): enable login for the application role.
            await using var login = new NpgsqlCommand("ALTER ROLE ledg_app LOGIN PASSWORD 'test_app_pw'", o);
            await login.ExecuteNonQueryAsync();
        }
    }

    /// Roles are shared by the whole server and test projects run in parallel, so anything that migrates takes this lock
    /// in the common admin database. Released when the connection is disposed.
    public static async Task<NpgsqlConnection> RoleLock()
    {
        // not pooled: a pooled connection keeps the lock after Dispose, blocking the other test process until it exits
        var c = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(AdminConn!) { Pooling = false }.ConnectionString);
        await c.OpenAsync();
        await using var take = new NpgsqlCommand("SELECT pg_advisory_lock(7203145002)", c);
        await take.ExecuteNonQueryAsync();
        return c;
    }

    public async Task DisposeAsync()
    {
        if (!Available) return;
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(AdminConn);
        await admin.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_db} WITH (FORCE)", admin);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<NpgsqlConnection> Owner() { var c = new NpgsqlConnection(OwnerConn); await c.OpenAsync(); return c; }
    public async Task<NpgsqlConnection> App() { var c = new NpgsqlConnection(AppConn); await c.OpenAsync(); return c; }

    public async Task<T> Scalar<T>(NpgsqlConnection c, string sql, params (string, object?)[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        var r = await cmd.ExecuteScalarAsync();
        return (T)Convert.ChangeType(r!, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    public async Task Exec(NpgsqlConnection c, string sql, params (string, object?)[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }

    // ---- test data helpers (owner role) ----
    public record Ctx(Guid Entity, Guid Ledger, Guid Period, Guid Cash, Guid Revenue);

    public async Task<Ctx> SeedEntity(string name = "Entity", string periodStart = "2026-01-01", string periodEnd = "2026-01-31")
    {
        await using var c = await Owner();
        var e = await Scalar<Guid>(c, "INSERT INTO gl.legal_entity(name, functional_currency) VALUES (@n,'PHP') RETURNING id", ("n", name));
        var l = await Scalar<Guid>(c, "INSERT INTO gl.ledger(legal_entity_id, name, is_leading) VALUES (@e,'Leading',true) RETURNING id", ("e", e));
        var p = await Scalar<Guid>(c, "INSERT INTO gl.accounting_period(legal_entity_id, ledger_id, fiscal_year, start_date, end_date) VALUES (@e,@l,2026,@s::date,@d::date) RETURNING id",
            ("e", e), ("l", l), ("s", periodStart), ("d", periodEnd));
        var cash = await Scalar<Guid>(c, "INSERT INTO gl.account(legal_entity_id, code, name, account_type) VALUES (@e,'1000','Cash','asset') RETURNING id", ("e", e));
        var rev = await Scalar<Guid>(c, "INSERT INTO gl.account(legal_entity_id, code, name, account_type) VALUES (@e,'4000','Revenue','revenue') RETURNING id", ("e", e));
        return new Ctx(e, l, p, cash, rev);
    }

    public async Task AddPeriod(Ctx x, string start, string end)
    {
        await using var c = await Owner();
        await Exec(c, "INSERT INTO gl.accounting_period(legal_entity_id, ledger_id, fiscal_year, start_date, end_date) VALUES (@e,@l,2026,@s::date,@d::date)",
            ("e", x.Entity), ("l", x.Ledger), ("s", start), ("d", end));
    }

    /// Inserts a draft journal with two lines (Dr cash / Cr revenue) as ledg_app. Returns journal id.
    public async Task<Guid> Draft(Ctx x, decimal debit, decimal credit, string? sourceId = null, string date = "2026-01-15", Guid? period = null)
    {
        await using var c = await App();
        await using var tx = await c.BeginTransactionAsync();
        var id = Guid.NewGuid();
        await Exec(c, @"INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type, source_system, source_id, event_type)
                        VALUES (@id,@e,@l,@p,@d::date,'manual',@ss,@sid,@et)",
            ("id", id), ("e", x.Entity), ("l", x.Ledger), ("p", period ?? x.Period), ("d", date),
            ("ss", sourceId == null ? null : "poc"), ("sid", sourceId), ("et", sourceId == null ? null : "posted"));
        await Exec(c, @"INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit, txn_credit, func_credit)
                        VALUES (@e,@id,1,@a,'PHP',@dr,@dr,0,0)", ("e", x.Entity), ("id", id), ("a", x.Cash), ("dr", debit));
        await Exec(c, @"INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit, txn_credit, func_credit)
                        VALUES (@e,@id,2,@a,'PHP',0,0,@cr,@cr)", ("e", x.Entity), ("id", id), ("a", x.Revenue), ("cr", credit));
        await tx.CommitAsync();
        return id;
    }

    public async Task<long> Post(Guid journal)
    {
        await using var c = await App();
        return await Scalar<long>(c, "SELECT gl.post_journal(@j)", ("j", journal));
    }
}

[CollectionDefinition("pg")]
public class PgCollection : ICollectionFixture<PgFixture> { }

using Ledg.Migrations;
using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

public class MigrationRunnerTests
{
    private static string? Admin => Environment.GetEnvironmentVariable("LEDG_TEST_PG");

    private static async Task<string> NewDb()
    {
        var name = "ledg_mig_" + Guid.NewGuid().ToString("N")[..10];
        await using var a = new NpgsqlConnection(Admin); await a.OpenAsync();
        await using var c = new NpgsqlCommand($"CREATE DATABASE {name}", a); await c.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(Admin!) { Database = name }.ConnectionString;
    }
    private static async Task Drop(string conn)
    {
        NpgsqlConnection.ClearAllPools();
        var name = new NpgsqlConnectionStringBuilder(conn).Database;
        await using var a = new NpgsqlConnection(Admin); await a.OpenAsync();
        await using var c = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", a); await c.ExecuteNonQueryAsync();
    }

    [SkippableFact(DisplayName = "M1 applies all migrations once; a second run applies none")]
    public async Task Idempotent()
    {
        Skip.If(string.IsNullOrWhiteSpace(Admin), "LEDG_TEST_PG not set");
        await using var roleLock = await PgFixture.RoleLock();
        var db = await NewDb();
        try
        {
            var first = await MigrationRunner.ApplyAsync(db);
            Assert.True(first.Count >= 6);
            Assert.Empty(await MigrationRunner.ApplyAsync(db));
        }
        finally { await Drop(db); }
    }

    [SkippableFact(DisplayName = "M2 two runners started together serialise and apply each migration exactly once")]
    public async Task ConcurrentRunners()
    {
        Skip.If(string.IsNullOrWhiteSpace(Admin), "LEDG_TEST_PG not set");
        await using var roleLock = await PgFixture.RoleLock();
        var db = await NewDb();
        try
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => MigrationRunner.ApplyAsync(db)));
            Assert.Equal(1, results.Count(r => r.Count > 0));
            await using var c = new NpgsqlConnection(db); await c.OpenAsync();
            await using var q = new NpgsqlCommand("SELECT count(*) FROM ledg_meta.schema_migrations", c);
            Assert.Equal((long)results.Max(r => r.Count), (long)(await q.ExecuteScalarAsync())!);
        }
        finally { await Drop(db); }
    }

    [SkippableFact(DisplayName = "M3 a migration edited after being applied is refused")]
    public async Task ChecksumGuard()
    {
        Skip.If(string.IsNullOrWhiteSpace(Admin), "LEDG_TEST_PG not set");
        await using var roleLock = await PgFixture.RoleLock();
        var db = await NewDb();
        try
        {
            await MigrationRunner.ApplyAsync(db);
            await using (var c = new NpgsqlConnection(db))
            {
                await c.OpenAsync();
                await using var u = new NpgsqlCommand("UPDATE ledg_meta.schema_migrations SET checksum='tampered' WHERE version='0001_ledger_core'", c);
                await u.ExecuteNonQueryAsync();
            }
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => MigrationRunner.ApplyAsync(db));
            Assert.Contains("modified after it was applied", ex.Message);
        }
        finally { await Drop(db); }
    }
}

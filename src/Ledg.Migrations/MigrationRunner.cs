using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Ledg.Migrations;

/// <summary>
/// SQL-first, forward-only migration runner (ADR-014). Each file runs in its own transaction and is recorded with a SHA-256
/// checksum in ledg_meta.schema_migrations. An applied file that has changed is an error: fix forward with a new file.
/// A PostgreSQL advisory lock serialises concurrent runners (e.g. two containers starting together).
/// </summary>
public static class MigrationRunner
{
    private const long LockKey = 7_203_145_001;

    public static async Task<IReadOnlyList<string>> ApplyAsync(string connectionString, CancellationToken ct = default, string? upTo = null)
    {
        var applied = new List<string>();
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await Exec(conn, "SELECT pg_advisory_lock(" + LockKey + ")", ct);
        try
        {
            await Exec(conn, @"CREATE SCHEMA IF NOT EXISTS ledg_meta;
                REVOKE ALL ON SCHEMA ledg_meta FROM PUBLIC;
                CREATE TABLE IF NOT EXISTS ledg_meta.schema_migrations (
                  version text PRIMARY KEY, checksum text NOT NULL, applied_at timestamptz NOT NULL DEFAULT clock_timestamp())", ct);
            var done = new Dictionary<string, string>();
            await using (var q = new NpgsqlCommand("SELECT version, checksum FROM ledg_meta.schema_migrations", conn))
            await using (var r = await q.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) done[r.GetString(0)] = r.GetString(1);

            var asm = Assembly.GetExecutingAssembly();
            var names = asm.GetManifestResourceNames().Where(n => n.StartsWith("migrations/") && n.EndsWith(".sql"))
                           .OrderBy(n => n, StringComparer.Ordinal).ToList();
            foreach (var name in names)
            {
                var version = Path.GetFileNameWithoutExtension(name);
                if (upTo is not null && string.CompareOrdinal(version, upTo) > 0) break;   // upgrade tests stop at an older schema
                string sql;
                await using (var s = asm.GetManifestResourceStream(name)!)
                using (var rd = new StreamReader(s, Encoding.UTF8)) sql = (await rd.ReadToEndAsync(ct)).ReplaceLineEndings("\n"); // same checksum on every OS
                var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));
                if (done.TryGetValue(version, out var old))
                {
                    if (old != checksum) throw new InvalidOperationException($"Migration {version} was modified after it was applied (forward-only: add a new migration instead).");
                    continue;
                }
                await using var tx = await conn.BeginTransactionAsync(ct);
                await using (var cmd = new NpgsqlCommand(sql, conn, tx)) await cmd.ExecuteNonQueryAsync(ct);
                await using (var ins = new NpgsqlCommand("INSERT INTO ledg_meta.schema_migrations(version, checksum) VALUES (@v, @c)", conn, tx))
                {
                    ins.Parameters.AddWithValue("v", version); ins.Parameters.AddWithValue("c", checksum);
                    await ins.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                applied.Add(version);
            }
        }
        finally { await Exec(conn, "SELECT pg_advisory_unlock(" + LockKey + ")", CancellationToken.None); }
        return applied;
    }

    private static async Task Exec(NpgsqlConnection c, string sql, CancellationToken ct)
    { await using var cmd = new NpgsqlCommand(sql, c); await cmd.ExecuteNonQueryAsync(ct); }
}

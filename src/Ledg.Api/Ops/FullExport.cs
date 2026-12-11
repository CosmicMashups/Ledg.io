using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ledg.Migrations;
using Npgsql;

namespace Ledg.Api.Ops;

/// <summary>
/// "Take your books with you": a zip of one CSV per table, the documents, and a manifest with a SHA-256 of each file.
/// It loads into an empty database. It is not encrypted. The checksums catch damage, not a forger who rewrites the
/// manifest too: for that, compare with the digests kept outside.
/// </summary>
public static class FullExport
{
    public sealed record Manifest(int Format, string Schema, DateTimeOffset At, Dictionary<string, string> Files, List<string> Tables,
        Dictionary<string, long> Rows, List<string> TrialBalance);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private const string Session = "SET TimeZone = 'UTC'; SET DateStyle = 'ISO, YMD'; SET extra_float_digits = 1";

    public static async Task Write(string connectionString, IDocumentStore? store, string path)
    {
        await using var conn = await Open(connectionString);
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);   // one moment
        await Exec(conn, tx, Session);
        var (ok, report) = await Verification.Database(conn, tx);
        if (!ok) throw new InvalidOperationException("The books do not verify, so they were not exported. " + report);
        var documents = await ObjectCopy.Attached(conn, tx);
        if (documents.Count > 0 && store is null)
            throw new InvalidOperationException("There are documents and document storage is not configured.");

        var part = path + ".part";
        try
        {
            var files = new Dictionary<string, string>();
            var rows = new Dictionary<string, long>();
            var tables = await Tables(conn, tx);
            using (var zip = ZipFile.Open(part, ZipArchiveMode.Create))
            {
                foreach (var table in tables)
                {
                    using var file = new TempFile();
                    var columns = await Columns(conn, tx, table);
                    await using (var writer = new StreamWriter(file.Path, false, new UTF8Encoding(false)))
                    {
                        using var reader = await conn.BeginTextExportAsync($"COPY (SELECT {columns} FROM {table}) TO STDOUT (FORMAT csv, HEADER)");
                        var buffer = new char[81920];
                        int read;
                        while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0) await writer.WriteAsync(buffer, 0, read);
                    }
                    await using var count = Db.Command(conn, tx, $"SELECT count(*) FROM {table}");
                    rows[table] = (long)(await count.ExecuteScalarAsync())!;
                    files[$"tables/{table}.csv"] = await Hash(file.Path);
                    zip.CreateEntryFromFile(file.Path, $"tables/{table}.csv");
                }
                foreach (var document in documents)
                {
                    using var file = new TempFile();
                    await using (var s = File.Create(file.Path)) await ObjectCopy.Fetch(store!, document, s);
                    files["documents/" + document.Path] = await Hash(file.Path);
                    zip.CreateEntryFromFile(file.Path, "documents/" + document.Path);
                }
                await using var schema = Db.Command(conn, tx, "SELECT max(version) FROM ledg_meta.schema_migrations");
                var manifest = new Manifest(1, (string)(await schema.ExecuteScalarAsync())!, DateTimeOffset.UtcNow, files, tables, rows,
                    await Verification.TrialBalance(conn, tx));
                await using var m = zip.CreateEntry("manifest.json").Open();
                await JsonSerializer.SerializeAsync(m, manifest, Json);
            }
            File.Move(part, path, overwrite: true);
        }
        finally { if (File.Exists(part)) File.Delete(part); }
    }

    /// <summary>
    /// Loads an export into an empty database with the owner's credentials. Rows keep their hashes (triggers are off
    /// while loading); the load is committed only if the chains then verify and the trial balance is the exported one.
    /// </summary>
    public static async Task Import(string connectionString, string path, IDocumentStore? store)
    {
        using var zip = ZipFile.OpenRead(path);
        Manifest manifest;
        await using (var m = (zip.GetEntry("manifest.json") ?? throw new InvalidOperationException("Not a Ledg export: no manifest.")).Open())
            manifest = await JsonSerializer.DeserializeAsync<Manifest>(m, Json) ?? throw new InvalidOperationException("The manifest is empty.");
        if (manifest.Format != 1) throw new InvalidOperationException($"Export format {manifest.Format} is not known.");
        foreach (var (name, sha) in manifest.Files)   // everything is checked before anything is written
        {
            var entry = zip.GetEntry(name) ?? throw new InvalidOperationException($"{name} is missing (checksum list).");
            await using var s = entry.Open();
            if (Convert.ToHexString(await SHA256.HashDataAsync(s)).ToLowerInvariant() != sha)
                throw new InvalidOperationException($"{name} does not match its checksum.");
        }
        if (manifest.Tables.FirstOrDefault(t => !manifest.Files.ContainsKey($"tables/{t}.csv")) is { } unlisted)
            throw new InvalidOperationException($"{unlisted} is not in the checksum list.");
        if (manifest.Files.Keys.Any(n => n.StartsWith("documents/")) && store is null)
            throw new InvalidOperationException("The export has documents and document storage is not configured.");

        await using (var probe = await Open(connectionString))
        {
            await using var cmd = Db.Command(probe, null, "SELECT to_regclass('gl.audit_event') IS NOT NULL");
            if ((bool)(await cmd.ExecuteScalarAsync())!)
            {
                await using var any = Db.Command(probe, null,
                    "SELECT EXISTS (SELECT 1 FROM gl.audit_event) OR EXISTS (SELECT 1 FROM gl.legal_entity) OR EXISTS (SELECT 1 FROM iam.app_user)");
                if ((bool)(await any.ExecuteScalarAsync())!) throw new InvalidOperationException("The target database is not empty.");
            }
        }
        // the schema the export was taken at; later migrations then run over the loaded data, as in any upgrade
        await MigrationRunner.ApplyAsync(connectionString, upTo: manifest.Schema);

        await using var conn = await Open(connectionString);
        await using var tx = await conn.BeginTransactionAsync();
        await Exec(conn, tx, Session);
        var known = await Tables(conn, tx);
        if (!manifest.Tables.Order().SequenceEqual(known.Order()))
            throw new InvalidOperationException("The export's tables do not match this schema version.");
        foreach (var table in known) await Exec(conn, tx, $"ALTER TABLE {table} DISABLE TRIGGER USER");
        await Exec(conn, tx, "DELETE FROM gl.audit_chain");   // the one row a migration seeds
        foreach (var table in known)   // parents first, as foreign keys stay on
        {
            using var reader = new StreamReader(zip.GetEntry($"tables/{table}.csv")!.Open(), Encoding.UTF8);
            var header = await reader.ReadLineAsync() ?? "";
            var columns = await Columns(conn, tx, table);
            if (header.Replace("\"", "") != columns.Replace("\"", ""))
                throw new InvalidOperationException($"The columns of {table} do not match this schema version.");
            await using (var writer = await conn.BeginTextImportAsync($"COPY {table} ({columns}) FROM STDIN (FORMAT csv)"))
            {
                var buffer = new char[81920];
                int read;
                while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0) await writer.WriteAsync(buffer, 0, read);
            }
            // identity and serial sequences continue after the loaded rows
            await Exec(conn, tx,
                $"""
                SELECT setval(s.seq, greatest(coalesce((SELECT max((to_jsonb(t)->>s.col)::bigint) FROM {table} t), 1), 1))
                  FROM (SELECT column_name::text AS col, pg_get_serial_sequence('{table}', column_name) AS seq FROM information_schema.columns
                         WHERE table_schema || '.' || table_name = '{table}') s
                 WHERE s.seq IS NOT NULL
                """);
        }
        foreach (var table in known) await Exec(conn, tx, $"ALTER TABLE {table} ENABLE TRIGGER USER");
        foreach (var table in known)
        {
            await using var count = Db.Command(conn, tx, $"SELECT count(*) FROM {table}");
            if ((long)(await count.ExecuteScalarAsync())! != manifest.Rows.GetValueOrDefault(table, -1))
                throw new InvalidOperationException($"{table} does not have the exported number of rows; nothing was kept.");
        }

        var (ok, report) = await Verification.Database(conn, tx);
        if (!ok) throw new InvalidOperationException("The loaded books do not verify; nothing was kept. " + report);
        if (!(await Verification.TrialBalance(conn, tx)).SequenceEqual(manifest.TrialBalance))
            throw new InvalidOperationException("The loaded trial balance differs from the exported one; nothing was kept.");

        var attached = await ObjectCopy.Attached(conn, tx);
        foreach (var document in attached)   // each must be the file the books recorded, whatever the manifest says
        {
            await using var s = (zip.GetEntry("documents/" + document.Path)
                ?? throw new InvalidOperationException($"Document {document.Id} is not in the export.")).Open();
            if (!(await SHA256.HashDataAsync(s)).SequenceEqual(document.Sha256))
                throw new InvalidOperationException($"Document {document.Id} in the export is not the file that was attached.");
        }
        foreach (var document in attached)   // before commit: a failed upload can be retried
        {
            var entry = zip.GetEntry("documents/" + document.Path)!;
            await using var s = entry.Open();
            await store!.Put(document.Path, s, document.ContentType, CancellationToken.None);
        }
        await tx.CommitAsync();
        await MigrationRunner.ApplyAsync(connectionString);
    }

    /// <summary>The ledger's and the users' tables, each after the tables it refers to. Retry keys are not books.</summary>
    private static async Task<List<string>> Tables(NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        var parents = new Dictionary<string, HashSet<string>>();
        await using (var cmd = Db.Command(conn, tx,
            """
            SELECT n.nspname || '.' || c.relname,
                   ARRAY(SELECT fn.nspname || '.' || f.relname FROM pg_constraint k JOIN pg_class f ON f.oid = k.confrelid
                           JOIN pg_namespace fn ON fn.oid = f.relnamespace WHERE k.conrelid = c.oid AND k.contype = 'f' AND k.confrelid <> c.oid)
              FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname IN ('gl', 'iam') AND c.relkind = 'r' AND c.relname <> 'idempotency_key'
             ORDER BY 1
            """))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync()) parents[r.GetString(0)] = [.. r.GetFieldValue<string[]>(1)];
        var ordered = new List<string>();
        while (ordered.Count < parents.Count)
        {
            var ready = parents.Where(p => !ordered.Contains(p.Key) && p.Value.All(ordered.Contains)).Select(p => p.Key).ToList();
            ordered.AddRange(ready.Count > 0 ? ready : throw new InvalidOperationException("Tables refer to each other in a circle."));
        }
        return ordered;
    }

    private static async Task<string> Columns(NpgsqlConnection conn, NpgsqlTransaction tx, string table)
    {
        await using var cmd = Db.Command(conn, tx,
            """
            SELECT string_agg(quote_ident(column_name), ',' ORDER BY ordinal_position) FROM information_schema.columns
             WHERE table_schema || '.' || table_name = @t AND is_generated = 'NEVER'
            """, ("t", table));
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<string> Hash(string file)
    {
        await using var s = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(s)).ToLowerInvariant();
    }

    private static async Task<NpgsqlConnection> Open(string connectionString)
    {
        var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static async Task Exec(NpgsqlConnection conn, NpgsqlTransaction tx, string sql)
    {
        await using var cmd = Db.Command(conn, tx, sql);
        await cmd.ExecuteNonQueryAsync();
    }
}

using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;

namespace Ledg.Api.Ops;

public interface ICipher
{
    Task Encrypt(string input, string output);
}

/// <summary>age public-key encryption: the machine that writes copies cannot read them.</summary>
public sealed class AgeCipher(string recipient) : ICipher
{
    public Task Encrypt(string input, string output) => Tool.Run("age", ["-r", recipient, "-o", output, input]);
}

/// <summary>A file that is removed when disposed.</summary>
public sealed class TempFile : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ledg-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (File.Exists(Path)) File.Delete(Path); }
}

public static class Pg
{
    /// <summary>libpq variables for pg_dump and pg_restore, so no password is on a command line.</summary>
    public static Dictionary<string, string> Environment(string connectionString)
    {
        var b = new NpgsqlConnectionStringBuilder(connectionString);
        var env = new Dictionary<string, string>
        {
            ["PGHOST"] = b.Host!, ["PGPORT"] = b.Port.ToString(), ["PGUSER"] = b.Username!, ["PGDATABASE"] = b.Database ?? b.Username!,
            ["PGSSLMODE"] = b.SslMode switch
            {
                SslMode.Disable => "disable", SslMode.Allow => "allow", SslMode.Require => "require",
                SslMode.VerifyCA => "verify-ca", SslMode.VerifyFull => "verify-full", _ => "prefer",
            },
        };
        if (!string.IsNullOrEmpty(b.Password)) env["PGPASSWORD"] = b.Password;
        return env;
    }
}

public static class DatabaseDump
{
    /// <summary>Everything Ledg owns. Supabase's own schemas (including logins) are not part of it.</summary>
    public static async Task<string> Run(string connectionString, IVault vault, ICipher cipher, DateTimeOffset now)
    {
        using var plain = new TempFile();
        using var sealedFile = new TempFile();
        await Tool.Run("pg_dump", ["-Fc", "--no-owner", "-n", "gl", "-n", "iam", "-n", "ledg_meta", "-n", "ops", "-e", "btree_gist", "-f", plain.Path],
            Pg.Environment(connectionString));
        await cipher.Encrypt(plain.Path, sealedFile.Path);
        var name = $"dumps/{now.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}.dump.age";
        await vault.Put(name, sealedFile.Path);
        using var sum = new TempFile();
        await using (var s = File.OpenRead(sealedFile.Path))
            await File.WriteAllTextAsync(sum.Path, Convert.ToHexString(await SHA256.HashDataAsync(s)).ToLowerInvariant());
        await vault.Put(name + ".sha256", sum.Path);
        return name;
    }
}

public sealed record StoredDocument(Guid Id, string Path, byte[] Sha256, string ContentType);

public static class ObjectCopy
{
    public static async Task<List<StoredDocument>> Attached(NpgsqlConnection conn, NpgsqlTransaction? tx = null)
    {
        var list = new List<StoredDocument>();
        await using var cmd = Db.Command(conn, tx, "SELECT id, object_path, sha256, content_type FROM gl.attachment WHERE status = 'attached' ORDER BY object_path");
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(new(r.GetGuid(0), r.GetString(1), r.GetFieldValue<byte[]>(2), r.GetString(3)));
        return list;
    }

    /// <summary>Reads a stored document into <paramref name="file"/> and refuses one that is missing or not what was attached.</summary>
    public static async Task Fetch(IDocumentStore store, StoredDocument document, Stream file)
    {
        await using var source = await store.Open(document.Path, CancellationToken.None)
            ?? throw new InvalidOperationException($"Document {document.Id} is missing from storage.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            await file.WriteAsync(buffer.AsMemory(0, read));
        }
        if (!hash.GetHashAndReset().AsSpan().SequenceEqual(document.Sha256))
            throw new InvalidOperationException($"Document {document.Id} in storage is not the file that was attached.");
    }

    /// <summary>Copies documents not copied yet; an attached document never changes. Returns how many.</summary>
    public static async Task<int> Run(NpgsqlDataSource db, IDocumentStore store, IVault vault, ICipher cipher)
    {
        List<StoredDocument> documents;
        await using (var conn = await db.OpenConnectionAsync()) documents = await Attached(conn);
        var have = (await vault.List("objects")).ToHashSet();
        var copied = 0;
        var failures = new List<string>();
        foreach (var document in documents)
        {
            var name = $"objects/{document.Path}.age";
            if (have.Contains(name)) continue;
            try   // one bad file must not stop the others from being copied
            {
                using var plain = new TempFile();
                using var sealedFile = new TempFile();
                await using (var file = File.Create(plain.Path)) await Fetch(store, document, file);
                await cipher.Encrypt(plain.Path, sealedFile.Path);
                await vault.Put(name, sealedFile.Path);
                copied++;
            }
            catch (Exception e) { failures.Add(e.Message); }
        }
        return failures.Count == 0 ? copied : throw new InvalidOperationException(string.Join(" ", failures));
    }
}

/// <summary>The chain heads at one moment. Kept outside the database, it shows what was later removed or rewritten.</summary>
public sealed record Digest(Guid LegalEntityId, Guid LedgerId, Guid? PeriodId, long LedgerSeq, string? LedgerHash, long AuditSeq, string AuditHash);

public sealed record DigestReport(int Checked, List<string> Problems);

public static class Digests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>One file per period close, taken from the close's own audit event. Returns how many were new.</summary>
    public static async Task<int> Export(NpgsqlDataSource db, IVault vault)
    {
        var closes = await Read(db,
            """
            SELECT p.legal_entity_id, p.ledger_id, p.id, (a.detail->>'ledger_seq')::bigint, encode(j.row_hash, 'hex'), a.chain_seq, encode(a.row_hash, 'hex')
              FROM gl.audit_event a
              JOIN gl.accounting_period p ON p.id = (a.detail->>'period')::uuid
              LEFT JOIN gl.journal j ON j.ledger_id = p.ledger_id AND j.chain_seq = (a.detail->>'ledger_seq')::bigint
             WHERE a.action = 'close_period' AND a.detail ? 'ledger_seq'
             ORDER BY a.chain_seq
            """);
        var have = (await vault.List("digests/close")).ToHashSet();
        var written = 0;
        foreach (var d in closes)
        {
            var name = $"digests/close/{d.AuditSeq:D12}-{d.AuditHash[..16]}.json";
            if (have.Contains(name)) continue;
            await Put(vault, name, d);
            written++;
        }
        return written;
    }

    /// <summary>The current heads of every ledger, so removal of what was posted since the last close shows too.</summary>
    public static async Task Heads(NpgsqlDataSource db, IVault vault, DateTimeOffset now)
    {
        var heads = await Read(db,
            """
            SELECT l.legal_entity_id, l.id, NULL::uuid, coalesce(c.head_seq, 0), encode(c.head_hash, 'hex'), a.head_seq, encode(a.head_hash, 'hex')
              FROM gl.ledger l LEFT JOIN gl.ledger_chain c ON c.ledger_id = l.id CROSS JOIN gl.audit_chain a
             WHERE a.head_seq > 0
            """);
        foreach (var d in heads) await Put(vault, $"digests/nightly/{now.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}-{d.LedgerId:N}.json", d);
    }

    /// <summary>The nightly step: write what is new, then check the database against what is held outside.</summary>
    public static async Task<string> Nightly(NpgsqlDataSource db, IVault vault, DateTimeOffset now)
    {
        var written = await Export(db, vault);
        await Heads(db, vault, now);
        var report = await Check(db, vault);
        await using var conn = await db.OpenConnectionAsync();
        var (ok, chains) = await Verification.Database(conn);
        return ok && report.Problems.Count == 0 ? $"{written} new, {report.Checked} checked"
            : throw new InvalidOperationException(string.Join(" ", ok ? report.Problems : [chains.Trim(), .. report.Problems]));
    }

    /// <summary>Compares the database with every stored digest.</summary>
    public static async Task<DigestReport> Check(NpgsqlDataSource db, IVault vault)
    {
        var problems = new List<string>();
        var names = (await vault.List("digests")).ToList();
        foreach (var name in names)
        {
            using var file = new TempFile();
            await vault.Get(name, file.Path);
            var d = JsonSerializer.Deserialize<Digest>(await File.ReadAllTextAsync(file.Path), Json)!;
            await using var cmd = db.CreateCommand(
                """
                SELECT (SELECT encode(row_hash, 'hex') FROM gl.journal WHERE ledger_id = @l AND chain_seq = @ls),
                       (SELECT encode(row_hash, 'hex') FROM gl.audit_event WHERE chain_seq = @as)
                """);
            cmd.Parameters.AddWithValue("l", d.LedgerId);
            cmd.Parameters.AddWithValue("ls", d.LedgerSeq);
            cmd.Parameters.AddWithValue("as", d.AuditSeq);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            if (d.LedgerSeq > 0 && (r.IsDBNull(0) || r.GetString(0) != d.LedgerHash))
                problems.Add($"{name}: ledger sequence {d.LedgerSeq} is missing or different.");
            if (r.IsDBNull(1) || r.GetString(1) != d.AuditHash)
                problems.Add($"{name}: audit sequence {d.AuditSeq} is missing or different.");
        }
        return new(names.Count, problems);
    }

    private static async Task Put(IVault vault, string name, Digest digest)
    {
        using var file = new TempFile();
        await File.WriteAllTextAsync(file.Path, JsonSerializer.Serialize(digest, Json));
        await vault.Put(name, file.Path);
    }

    private static async Task<List<Digest>> Read(NpgsqlDataSource db, string sql)
    {
        var list = new List<Digest>();
        await using var cmd = db.CreateCommand(sql);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetInt64(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.GetInt64(5), r.GetString(6)));
        return list;
    }
}

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Ledg.Api.Ops;

/// <summary>Bringing a deployment back from the vault. The private age key is needed only here.</summary>
public static class Restore
{
    private static Task Decrypt(string identityFile, string input, string output)
        => Tool.Run("age", ["-d", "-i", identityFile, "-o", output, input]);

    public static async Task<string> Latest(IVault vault)
    {
        // the checksum is stored last, so a dump without one was never completed
        var names = await vault.List("dumps");
        return names.Where(n => n.EndsWith(".dump.age") && names.Contains(n + ".sha256")).LastOrDefault()
            ?? throw new InvalidOperationException("There is no complete dump in the vault.");
    }

    /// <summary>Loads a dump (the newest unless named) into a database that has no Ledg schema yet.</summary>
    public static async Task<string> Database(string connectionString, IVault vault, string identityFile, string? name)
    {
        name ??= await Latest(vault);
        using var sealedFile = new TempFile();
        using var sum = new TempFile();
        await vault.Get(name, sealedFile.Path);
        await vault.Get(name + ".sha256", sum.Path);
        await using (var s = File.OpenRead(sealedFile.Path))
            if (Convert.ToHexString(await SHA256.HashDataAsync(s)).ToLowerInvariant() != (await File.ReadAllTextAsync(sum.Path)).Trim())
                throw new InvalidOperationException(name + " does not match its checksum.");
        using var plain = new TempFile();
        await Decrypt(identityFile, sealedFile.Path, plain.Path);

        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync();
            await using var check = new NpgsqlCommand("SELECT to_regnamespace('gl') IS NOT NULL", conn);
            if ((bool)(await check.ExecuteScalarAsync())!)
                throw new InvalidOperationException("The target database already has a Ledg schema; restore only into a fresh one.");
            // roles are not part of a dump; its grants name this one
            await using var role = new NpgsqlCommand(
                "DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'ledg_app') THEN CREATE ROLE ledg_app NOLOGIN; END IF; END $$", conn);
            await role.ExecuteNonQueryAsync();
        }
        var env = Pg.Environment(connectionString);
        await Tool.Run("pg_restore", ["--no-owner", "--single-transaction", "--exit-on-error", "-d", env["PGDATABASE"], plain.Path], env);
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync();
            // set by migration 0006 for the migrating role; a schema dump does not carry it
            await using var privileges = new NpgsqlCommand("ALTER DEFAULT PRIVILEGES REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC", conn);
            await privileges.ExecuteNonQueryAsync();
        }
        return name;
    }

    /// <summary>Puts back every attached document the database knows, checked against its recorded hash.</summary>
    public static async Task<int> Documents(NpgsqlDataSource db, IDocumentStore store, IVault vault, string identityFile)
    {
        List<StoredDocument> documents;
        await using (var conn = await db.OpenConnectionAsync()) documents = await ObjectCopy.Attached(conn);
        var missing = new List<string>();
        foreach (var document in documents)
        {
            try
            {
                using var sealedFile = new TempFile();
                using var plain = new TempFile();
                await vault.Get($"objects/{document.Path}.age", sealedFile.Path);
                await Decrypt(identityFile, sealedFile.Path, plain.Path);
                await using var s = File.OpenRead(plain.Path);
                if (!(await SHA256.HashDataAsync(s)).SequenceEqual(document.Sha256))
                    throw new InvalidOperationException("the copy is not the file that was attached.");
                s.Position = 0;
                await store.Put(document.Path, s, document.ContentType, CancellationToken.None);
            }
            catch (Exception e) { missing.Add($"Document {document.Id}: {e.Message}"); }
        }
        return missing.Count == 0 ? documents.Count : throw new InvalidOperationException(string.Join(" ", missing));
    }

    /// <summary>The checks an operator or an auditor reads: chains, outside digests, trial balance.</summary>
    public static async Task<(bool Ok, string Report)> Check(NpgsqlDataSource db, IVault? vault)
    {
        var report = new StringBuilder();
        await using var conn = await db.OpenConnectionAsync();
        var (ok, chains) = await Verification.Database(conn);
        report.Append(chains);
        if (vault is not null)
        {
            var digests = await Digests.Check(db, vault);
            report.AppendLine($"digests held outside: {digests.Checked} checked, {digests.Problems.Count} problems");
            foreach (var problem in digests.Problems) report.AppendLine("  " + problem);
            ok &= digests.Problems.Count == 0;
        }
        else report.AppendLine("digests held outside: not checked (no vault configured)");
        var balance = await Verification.TrialBalance(conn);
        report.AppendLine("trial balance (entity, account, debit, credit):");
        foreach (var row in balance) report.AppendLine("  " + row);
        return (ok, report.ToString());
    }

    private const string Coverage = """
        # Ledg.io evidence pack

        - verification.txt: the result of checking the audit chain, each ledger chain, the document records, and the
          digests held outside the database, with the posted totals per account.
        - digests/: the chain heads recorded at each period close and each night, as held in the vault.

        What the hashes cover: each posted journal's header, lines (account identifiers, amounts, currency, rate) and
        external references; each audit event, which includes configuration changes and the SHA-256 of each attached
        document. Account codes and names are NOT in the journal hash; changes to them appear only as audit events.

        What this does not prove: a person controlling both the database and the vault could rewrite both. Compare the
        digests with a copy the auditor or the company received at the time.
        """;

    public static async Task<bool> Evidence(NpgsqlDataSource db, IVault vault, string path)
    {
        var (ok, report) = await Check(db, vault);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in new[] { ("README.md", Coverage), ("verification.txt", report) })
        {
            await using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            await writer.WriteAsync(text);
        }
        foreach (var name in await vault.List("digests"))
        {
            using var file = new TempFile();
            await vault.Get(name, file.Path);
            zip.CreateEntryFromFile(file.Path, name);
        }
        return ok;
    }
}

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Ledg.Api;
using Ledg.Api.Ops;
using Ledg.Db.Tests;
using Ledg.Migrations;
using Npgsql;
using Xunit;

namespace Ledg.Api.Tests;

/// S8. Test ids follow docs/delivery/S8_RULE_MATRIX.md. Each test has its own database: several of them tamper.
public sealed class OpsTests : IAsyncLifetime
{
    private readonly PgFixture _pg = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("ledg-ops-").FullName;
    private NpgsqlDataSource _db = null!;
    private readonly List<string> _extra = [];

    public async Task InitializeAsync()
    {
        await _pg.InitializeAsync();
        if (_pg.Available) _db = NpgsqlDataSource.Create(_pg.OwnerConn);
    }

    public async Task DisposeAsync()
    {
        if (_db is not null) await _db.DisposeAsync();
        foreach (var name in _extra) await Admin($"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        await _pg.DisposeAsync();
        Directory.Delete(_dir, true);
    }

    private void Need() => Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");

    private static async Task Admin(string sql)
    {
        await using var c = new NpgsqlConnection(PgFixture.AdminConn);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<string> EmptyDatabase()
    {
        var name = "ledg_imp_" + Guid.NewGuid().ToString("N")[..10];
        await Admin($"CREATE DATABASE {name}");
        _extra.Add(name);
        return new NpgsqlConnectionStringBuilder(PgFixture.AdminConn!) { Database = name, Pooling = false }.ConnectionString;
    }

    private async Task Sql(string sql, string? connection = null)
    {
        await using var c = new NpgsqlConnection(connection ?? _pg.OwnerConn);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<T> One<T>(string sql, string? connection = null)
    {
        await using var c = new NpgsqlConnection(connection ?? _pg.OwnerConn);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    private DirectoryVault Vault() => new(Path.Combine(_dir, "vault"));

    private sealed class Mail : IEmailSender
    {
        public readonly List<(string To, string Subject, string Body)> Sent = [];
        public bool Down;
        public string? Refuse;
        public Task Send(string to, string subject, string body, CancellationToken ct = default)
        {
            if (Down || Refuse is not null && subject.EndsWith(Refuse)) throw new IOException("mail server down");
            Sent.Add((to, subject, body));
            return Task.CompletedTask;
        }
    }

    private sealed class Store : IDocumentStore
    {
        public readonly Dictionary<string, byte[]> Files = [];
        public Task<string> SignUpload(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> SignDownload(string path, string fileName, int seconds, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream?> Open(string path, CancellationToken ct)
            => Task.FromResult<Stream?>(Files.TryGetValue(path, out var b) ? new MemoryStream(b) : null);
        public Task Delete(string path, CancellationToken ct) { Files.Remove(path); return Task.CompletedTask; }
        public Task Put(string path, Stream content, string contentType, CancellationToken ct)
        {
            var copy = new MemoryStream();
            content.CopyTo(copy);
            Files[path] = copy.ToArray();
            return Task.CompletedTask;
        }
    }

    private sealed class Reverse : ICipher   // stands in for age, which the drill runs for real
    {
        public Task Encrypt(string input, string output)
        {
            File.WriteAllBytes(output, File.ReadAllBytes(input).Reverse().ToArray());
            return Task.CompletedTask;
        }
    }

    /// One company with two posted journals, a closed period and one attached document.
    private async Task<(PgFixture.Ctx X, Store Store, string Path)> Books()
    {
        var x = await _pg.SeedEntity();
        await _pg.Post(await _pg.Draft(x, 100, 100));
        var draft = await _pg.Draft(x, 25.5m, 25.5m);
        var bytes = Encoding.UTF8.GetBytes("receipt, \"quoted\"\nsecond line");
        var sha = Convert.ToHexString(SHA256.HashData(bytes));
        var id = await One<Guid>($"SELECT gl.add_attachment('{x.Entity}','{draft}','receipt.pdf','application/pdf',{bytes.Length},'\\x{sha}')");
        await Sql($"SELECT gl.complete_attachment('{id}')");
        await _pg.Post(draft);
        await Sql($"SELECT gl.close_period('{x.Period}')");
        var path = await One<string>($"SELECT object_path FROM gl.attachment WHERE id='{id}'");
        var store = new Store();
        store.Files[path] = bytes;
        return (x, store, path);
    }

    [SkippableFact(DisplayName = "O1 a job succeeds once per key, even when started many times together")]
    public async Task SendOnce()
    {
        Need();
        var ran = 0;
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Jobs.Once(_db, "remind", "2026-01-01", async () =>
        {
            Interlocked.Increment(ref ran);
            await Task.Delay(50);
            return "sent";
        })));
        Assert.Equal(1, ran);
        Assert.Single(results, r => r);
        Assert.False(await Jobs.Once(_db, "remind", "2026-01-01", () => Task.FromResult<string?>("again")));
    }

    [SkippableFact(DisplayName = "O2 a failed job is recorded, can be retried, and a run that died can be taken over")]
    public async Task FailureIsVisible()
    {
        Need();
        await Assert.ThrowsAsync<IOException>(() => Jobs.Once(_db, "backup", "d1", () => throw new IOException("disk full")));
        Assert.Equal("failed: disk full", await One<string>("SELECT status || ': ' || detail FROM ops.job_run"));
        Assert.True(await Jobs.Once(_db, "backup", "d1", () => Task.FromResult<string?>(null)));
        Assert.Equal(2, await One<int>("SELECT attempts FROM ops.job_run"));

        await Sql("INSERT INTO ops.job_run(job, run_key, started_at) VALUES ('backup','dead', now() - interval '3 hours'), ('backup','busy', now())");
        Assert.True(await Jobs.Once(_db, "backup", "dead", () => Task.FromResult<string?>(null)));
        Assert.False(await Jobs.Once(_db, "backup", "busy", () => Task.FromResult<string?>(null)));
    }

    [SkippableFact(DisplayName = "O3 alarms: database near its limit, a failed job, no recent backup")]
    public async Task AlarmsRaised()
    {
        Need();
        var now = DateTimeOffset.UtcNow;
        var none = await Alarms.Check(_db, long.MaxValue, now);
        Assert.Equal(["no-backup"], none.Select(a => a.Key));

        await Jobs.Once(_db, "backup", "today", () => Task.FromResult<string?>(null));
        Assert.Empty(await Alarms.Check(_db, long.MaxValue, now));

        await Assert.ThrowsAsync<IOException>(() => Jobs.Once(_db, "objects", "today", () => throw new IOException("storage down")));
        var raised = await Alarms.Check(_db, 1, now);
        Assert.Equal(["database-size", "failed:objects"], raised.Select(a => a.Key).Order());
        Assert.Contains("storage down", raised.Single(a => a.Key == "failed:objects").Text);

        Assert.Contains("no-backup", (await Alarms.Check(_db, long.MaxValue, now.AddHours(27))).Select(a => a.Key));
    }

    [SkippableFact(DisplayName = "O4 an alarm is mailed once a day, and again if the mail server was down")]
    public async Task AlarmMailedOnce()
    {
        Need();
        var mail = new Mail { Down = true };
        Alarm[] alarms = [new("database-size", "The database is large.")];
        var today = DateTimeOffset.UtcNow;
        await Assert.ThrowsAsync<IOException>(() => Alarms.Send(_db, alarms, mail, "ops@example.test", today));
        mail.Down = false;
        await Alarms.Send(_db, alarms, mail, "ops@example.test", today);
        await Alarms.Send(_db, alarms, mail, "ops@example.test", today);
        Assert.Single(mail.Sent);
        await Alarms.Send(_db, alarms, mail, "ops@example.test", today.AddDays(1));
        Assert.Equal(2, mail.Sent.Count);
    }

    [SkippableFact(DisplayName = "O5 digests are written outside the database once, and show later tampering")]
    public async Task DigestsOutside()
    {
        Need();
        var (x, _, _) = await Books();
        var vault = Vault();
        Assert.Equal(1, await Digests.Export(_db, vault));
        Assert.Equal(0, await Digests.Export(_db, vault));
        var report = await Digests.Check(_db, vault);
        Assert.Empty(report.Problems);
        Assert.Equal(1, report.Checked);

        // remove the newest journal and rewind the head: only the outside copy can tell
        await Sql($"""
            SET session_replication_role = replica;
            DELETE FROM gl.journal_line WHERE journal_id = (SELECT id FROM gl.journal WHERE chain_seq = 2);
            DELETE FROM gl.attachment;
            DELETE FROM gl.journal WHERE chain_seq = 2;
            UPDATE gl.ledger_chain SET head_seq = 1, head_hash = (SELECT row_hash FROM gl.journal WHERE chain_seq = 1);
            """);
        Assert.Equal("OK", await One<string>($"SELECT gl.verify_chain('{x.Ledger}')"));
        Assert.Contains((await Digests.Check(_db, vault)).Problems, p => p.Contains("ledger"));
    }

    [SkippableFact(DisplayName = "O13 the nightly digest step finds a posted entry altered in place")]
    public async Task NightlyReadsTheRows()
    {
        Need();
        await Books();
        await Digests.Nightly(_db, Vault(), DateTimeOffset.UtcNow);
        // the stored hashes are untouched, so comparing digests alone sees nothing
        await Sql("SET session_replication_role = replica; UPDATE gl.journal SET description = 'changed' WHERE chain_seq = 1;");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Digests.Nightly(_db, Vault(), DateTimeOffset.UtcNow.AddDays(1)));
        Assert.Contains("ROW_MODIFIED", error.Message);
    }

    [SkippableFact(DisplayName = "O14 a close digest is still written when its number is taken by an earlier history")]
    public async Task DigestAfterLostHistory()
    {
        Need();
        await Books();
        var vault = Vault();
        await Digests.Export(_db, vault);
        // as after restoring an older dump: the same audit sequence now has another hash
        await Sql("SET session_replication_role = replica; UPDATE gl.audit_event SET row_hash = sha256('other') WHERE action = 'close_period';");
        Assert.Equal(1, await Digests.Export(_db, vault));
        Assert.Equal(2, (await vault.List("digests/close")).Count);
        Assert.Single((await Digests.Check(_db, vault)).Problems);
    }

    [SkippableFact(DisplayName = "O15 restoring the newest dump skips one that was only half stored")]
    public async Task LatestCompleteDump()
    {
        Need();
        var file = Path.Combine(_dir, "d");
        await File.WriteAllTextAsync(file, "x");
        foreach (var name in new[] { "dumps/20260101T000000Z.dump.age", "dumps/20260101T000000Z.dump.age.sha256", "dumps/20260102T000000Z.dump.age" })
            await Vault().Put(name, file);
        Assert.Equal("dumps/20260101T000000Z.dump.age", await Restore.Latest(Vault()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Restore.Latest(new DirectoryVault(Path.Combine(_dir, "empty"))));
    }

    [SkippableFact(DisplayName = "O16 a job stuck as running is an alarm")]
    public async Task StuckJobAlarms()
    {
        Need();
        await Jobs.Once(_db, "backup", "ok", () => Task.FromResult<string?>(null));
        await Sql("INSERT INTO ops.job_run(job, run_key, started_at) VALUES ('objects','dead', now() - interval '2 hours'), ('digests','busy', now())");
        Assert.Equal(["failed:objects"], (await Alarms.Check(_db, long.MaxValue, DateTimeOffset.UtcNow)).Select(a => a.Key));
    }

    [SkippableFact(DisplayName = "O17 one alarm that cannot be mailed does not stop the others")]
    public async Task EveryAlarmTried()
    {
        Need();
        var mail = new Mail { Refuse = "first" };
        Alarm[] alarms = [new("first", "a"), new("second", "b")];
        await Assert.ThrowsAsync<IOException>(() => Alarms.Send(_db, alarms, mail, "ops@example.test", DateTimeOffset.UtcNow));
        Assert.Equal("Ledg.io alarm: second", Assert.Single(mail.Sent).Subject);
    }

    [SkippableFact(DisplayName = "O18 an import refuses a file left out of the checksum list, and a document that is not the attached one")]
    public async Task ImportTrustsNothingUnlisted()
    {
        Need();
        var (_, store, path) = await Books();
        foreach (var (entry, content) in new[] { ("tables/iam.app_user.csv", (string?)null), ("documents/" + path, "forged") })
        {
            var zip = Path.Combine(_dir, Guid.NewGuid() + ".zip");
            await FullExport.Write(_pg.OwnerConn, store, zip);
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
            {
                var manifest = archive.GetEntry("manifest.json")!;
                JsonNode json;
                using (var read = manifest.Open()) json = JsonNode.Parse(read)!;
                json["files"]!.AsObject().Remove(entry);
                manifest.Delete();
                using (var write = new StreamWriter(archive.CreateEntry("manifest.json").Open())) write.Write(json.ToJsonString());
                if (content is not null)
                {
                    archive.GetEntry(entry)!.Delete();
                    using var forged = new StreamWriter(archive.CreateEntry(entry).Open());
                    forged.Write(content);
                }
            }
            var restored = new Store();
            var target = await EmptyDatabase();
            await Assert.ThrowsAsync<InvalidOperationException>(() => FullExport.Import(target, zip, restored));
            Assert.Empty(restored.Files);
        }
    }

    [SkippableFact(DisplayName = "O6 a stored digest is never overwritten with a different one")]
    public async Task VaultIsWriteOnce()
    {
        Need();
        var file = Path.Combine(_dir, "a");
        await File.WriteAllTextAsync(file, "one");
        await Vault().Put("digests/x.json", file);
        await Vault().Put("digests/x.json", file);
        await File.WriteAllTextAsync(file, "two");
        await Assert.ThrowsAsync<IOException>(() => Vault().Put("digests/x.json", file));
        await Assert.ThrowsAsync<ArgumentException>(() => Vault().Put("../escape", file));
    }

    [SkippableFact(DisplayName = "O7 documents are copied encrypted, once, and a wrong or missing file fails the job")]
    public async Task ObjectsCopied()
    {
        Need();
        var (_, store, path) = await Books();
        var vault = Vault();
        Assert.Equal(1, await ObjectCopy.Run(_db, store, vault, new Reverse()));
        Assert.Equal(0, await ObjectCopy.Run(_db, store, vault, new Reverse()));
        var copy = await File.ReadAllBytesAsync(Path.Combine(_dir, "vault", "objects", path + ".age"));
        Assert.Equal(store.Files[path], copy.Reverse().ToArray());

        var other = new DirectoryVault(Path.Combine(_dir, "other"));
        store.Files[path] = [1, 2, 3];
        await Assert.ThrowsAsync<InvalidOperationException>(() => ObjectCopy.Run(_db, store, other, new Reverse()));
        store.Files.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ObjectCopy.Run(_db, store, other, new Reverse()));
        Assert.Empty(await other.List("objects"));
    }

    [SkippableFact(DisplayName = "O8 a full export loads into an empty database and reproduces the books")]
    public async Task ExportReloads()
    {
        Need();
        var (x, store, path) = await Books();
        await _pg.Draft(x, 1, 1, period: await NextPeriod(x), date: "2026-02-10");
        // the company profile travels with the books, and its history keeps growing after the load
        const string entry = "INSERT INTO gl.profile_entry (legal_entity_id, setting, effective_from, value) VALUES";
        await Sql($"{entry} ('{x.Entity}', 'books', '2026-01-01', 'manual')");
        var zip = Path.Combine(_dir, "export.zip");
        await FullExport.Write(_pg.OwnerConn, store, zip);

        var target = await EmptyDatabase();
        var restored = new Store();
        await FullExport.Import(target, zip, restored);
        await Sql($"{entry} ('{x.Entity}', 'books', '2026-01-01', 'computerized')", target);
        Assert.Equal("computerized", await One<string>($"SELECT value FROM gl.profile_entry WHERE legal_entity_id = '{x.Entity}' ORDER BY seq DESC LIMIT 1", target));
        const string balances = "SELECT string_agg(account_id::text || ' ' || func_debit || ' ' || func_credit, ';' ORDER BY journal_id, line_no) FROM gl.journal_line";
        Assert.Equal(await One<string>(balances), await One<string>(balances, target));
        Assert.Equal("OK OK", await One<string>($"SELECT gl.verify_chain('{x.Ledger}') || ' ' || gl.verify_audit()", target));
        Assert.Equal(store.Files[path], restored.Files[path]);
        // the copy carries on: sequences and triggers work
        await Sql($"SELECT gl.reopen_period('{x.Period}', 'after import')", target);
        await Sql($"SELECT gl.close_period('{x.Period}')", target);
        Assert.Equal("OK", await One<string>("SELECT gl.verify_audit()", target));
        await Assert.ThrowsAsync<PostgresException>(() => Sql("UPDATE gl.journal SET description = 'x' WHERE status = 'posted'", target));

        await Assert.ThrowsAsync<InvalidOperationException>(() => FullExport.Import(target, zip, restored));   // not empty
    }

    private async Task<Guid> NextPeriod(PgFixture.Ctx x)
    {
        await _pg.AddPeriod(x, "2026-02-01", "2026-02-28");
        return await One<Guid>($"SELECT id FROM gl.accounting_period WHERE ledger_id='{x.Ledger}' AND start_date='2026-02-01'");
    }

    [SkippableFact(DisplayName = "O9 an altered or incomplete export is refused and leaves nothing behind")]
    public async Task AlteredExportRefused()
    {
        Need();
        var (_, store, _) = await Books();
        var zip = Path.Combine(_dir, "export.zip");
        await FullExport.Write(_pg.OwnerConn, store, zip);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry("tables/gl.journal_line.csv")!;
            string text;
            using (var read = new StreamReader(entry.Open())) text = read.ReadToEnd();
            entry.Delete();
            using var write = new StreamWriter(archive.CreateEntry("tables/gl.journal_line.csv").Open());
            write.Write(text.Replace("100.0000", "900.0000"));
        }
        var target = await EmptyDatabase();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => FullExport.Import(target, zip, store));
        Assert.Contains("checksum", error.Message);
        Assert.False(await One<bool>("SELECT to_regclass('gl.journal') IS NOT NULL", target));
    }

    [SkippableFact(DisplayName = "O10 an export refuses a document that does not match, and books that do not verify")]
    public async Task ExportChecksSource()
    {
        Need();
        var (_, store, path) = await Books();
        var zip = Path.Combine(_dir, "export.zip");
        store.Files[path] = [9];
        await Assert.ThrowsAsync<InvalidOperationException>(() => FullExport.Write(_pg.OwnerConn, store, zip));
        await Assert.ThrowsAsync<InvalidOperationException>(() => FullExport.Write(_pg.OwnerConn, null, zip));
        Assert.False(File.Exists(zip));
    }

    [SkippableFact(DisplayName = "O11 after a restore into a new identity project, a user is linked to their new login on the record")]
    public async Task Relink()
    {
        Need();
        await Sql("INSERT INTO iam.app_user(issuer, subject, email) VALUES ('https://old/auth/v1','s1','a@example.test')");
        await Provisioning.RelinkAsync(_pg.OwnerConn, "a@example.test", "https://new/auth/v1", "s2");
        Assert.Equal("https://new/auth/v1 s2", await One<string>("SELECT issuer || ' ' || subject FROM iam.app_user"));
        Assert.Equal("OK", await One<string>("SELECT gl.verify_audit()"));
        // a user added by ID has no email: their old login ID or their Ledg ID names them
        await Sql("INSERT INTO iam.app_user(issuer, subject) VALUES ('https://old/auth/v1','no-email')");
        await Provisioning.RelinkAsync(_pg.OwnerConn, "no-email", "https://new/auth/v1", "s4");
        var id = await One<Guid>("SELECT id FROM iam.app_user WHERE subject = 's4'");
        await Provisioning.RelinkAsync(_pg.OwnerConn, id.ToString(), "https://new/auth/v1", "s5");
        Assert.Equal(1L, await One<long>("SELECT count(*) FROM iam.app_user WHERE subject = 's5'"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Provisioning.RelinkAsync(_pg.OwnerConn, "nobody@example.test", "https://new/auth/v1", "s3"));
    }
}

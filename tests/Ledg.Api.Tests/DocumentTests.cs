using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Ledg.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Ledg.Api.Tests;

/// S6. Test ids follow docs/delivery/S6_RULE_MATRIX.md.
public partial class PostingTests
{
    private sealed class FakeStore : IDocumentStore
    {
        public readonly ConcurrentDictionary<string, byte[]> Files = new();
        public bool Down;
        private void Check() { if (Down) throw new HttpRequestException("storage down"); }
        public Task<string> SignUpload(string path, CancellationToken ct) { Check(); return Task.FromResult("https://store.invalid/up/" + path); }
        public Task<string> SignDownload(string path, string fileName, int seconds, CancellationToken ct)
        { Check(); return Task.FromResult($"https://store.invalid/down/{path}?s={seconds}&download={fileName}"); }
        public Task<Stream?> Open(string path, CancellationToken ct)
        { Check(); return Task.FromResult<Stream?>(Files.TryGetValue(path, out var b) ? new MemoryStream(b) : null); }
        public Task Delete(string path, CancellationToken ct) { Check(); Files.TryRemove(path, out _); return Task.CompletedTask; }
        public Task Put(string path, Stream content, string contentType, CancellationToken ct) => throw new NotSupportedException();
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private async Task<(World, FakeStore)> Documents()
    {
        var w = await Setup();
        var store = new FakeStore();
        await w.App.DisposeAsync();
        w.App = _auth.App(s => s.AddSingleton<IDocumentStore>(store));
        return (w, store);
    }

    private static object Declare(byte[] bytes, string name = "receipt.pdf", string type = "application/pdf", long? size = null, string? sha = null)
        => new { fileName = name, contentType = type, size = size ?? bytes.Length, sha256 = sha ?? Sha(bytes) };

    private static Task<Reply> Add(World w, Guid journal, byte[] bytes, string? token = null, string? key = "new")
        => w.Send(HttpMethod.Post, $"{w.Root}/journals/{journal}/attachments", token ?? w.Preparer, Declare(bytes), key);

    private Task<string> PathOf(Guid attachment) => Sql<string>("SELECT object_path FROM gl.attachment WHERE id=@i", ("i", attachment));

    private static Task<Reply> Complete(World w, Guid attachment)
        => w.Send(HttpMethod.Post, $"{w.Root}/attachments/{attachment}/complete", w.Preparer);

    private async Task<Guid> Attached(World w, FakeStore store, Guid journal, string text)
    {
        var added = await Add(w, journal, Bytes(text));
        Assert.True(added.Status == HttpStatusCode.OK, added.Text);
        store.Files[await PathOf(added.Id)] = Bytes(text);
        var done = await Complete(w, added.Id);
        Assert.True(done.Status == HttpStatusCode.OK, done.Text);
        return added.Id;
    }

    private static async Task<string> Documented(World w, bool content = false)
    {
        var r = await w.Send(HttpMethod.Get, $"{w.Root}/verify" + (content ? "?content=true" : ""), w.Approver);
        Assert.True(r.Status == HttpStatusCode.OK, r.Text);
        return r.Body.GetProperty("documents").GetString()!;
    }

    private Task<long> Events(Guid attachment, string action)
        => Sql<long>("SELECT count(*) FROM gl.audit_event WHERE action=@a AND detail->>'attachment'=@i AND actor IS NOT NULL", ("a", action), ("i", attachment.ToString()));

    [SkippableFact(DisplayName = "X1 a document is declared, uploaded, checked, listed on its journal, downloaded and verified")]
    public async Task DocumentLifecycle()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        var file = Bytes("receipt 1");
        var added = await Add(w, journal, file);
        Assert.True(added.Status == HttpStatusCode.OK, added.Text);
        var url = $"{w.Root}/attachments/{added.Id}";

        var up = await w.Send(HttpMethod.Post, url + "/upload-url", w.Preparer);
        var path = await PathOf(added.Id);
        Assert.Equal($"{w.X.Entity}/{added.Id}", path);
        Assert.Equal("https://store.invalid/up/" + path, up.Body.GetProperty("url").GetString());
        Assert.Equal("not_uploaded", (await w.Send(HttpMethod.Get, url + "/download", w.Preparer)).Title);
        store.Files[path] = file;
        Assert.Equal("attached", (await Complete(w, added.Id)).Body.GetProperty("status").GetString());

        var listed = (await w.Get(journal)).Body.GetProperty("attachments")[0];
        Assert.Equal("receipt.pdf", listed.GetProperty("fileName").GetString());
        Assert.Equal(Sha(file), listed.GetProperty("sha256").GetString());
        Assert.Equal(file.Length, listed.GetProperty("size").GetInt64());
        var down = await w.Send(HttpMethod.Get, url + "/download", w.Preparer);
        Assert.Contains("s=60&download=receipt.pdf", down.Body.GetProperty("url").GetString());
        Assert.Equal(1, await Events(added.Id, "attach"));
        Assert.Equal("OK", await Documented(w, content: true));
    }

    [SkippableFact(DisplayName = "X2 a file that does not match its declared hash or size is rejected and removed")]
    public async Task Mismatch()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        var added = await Add(w, journal, Bytes("original"));
        var path = await PathOf(added.Id);
        Assert.Equal("not_uploaded", (await Complete(w, added.Id)).Title);

        store.Files[path] = Bytes("0riginal");
        var r = await Complete(w, added.Id);
        Assert.Equal((HttpStatusCode.Conflict, "hash_mismatch"), (r.Status, r.Title));
        Assert.False(store.Files.ContainsKey(path));
        Assert.Equal("pending", await Sql<string>("SELECT status FROM gl.attachment WHERE id=@i", ("i", added.Id)));
        Assert.Equal(0, await Events(added.Id, "attach"));

        store.Files[path] = Bytes("original and more");
        Assert.Equal("size_mismatch", (await Complete(w, added.Id)).Title);
        store.Files[path] = Bytes("origin");
        Assert.Equal("size_mismatch", (await Complete(w, added.Id)).Title);

        store.Files[path] = Bytes("original");
        Assert.Equal(HttpStatusCode.OK, (await Complete(w, added.Id)).Status);
    }

    [SkippableFact(DisplayName = "X3 bad names, types, sizes and hashes are refused, as are duplicates and the file limit")]
    public async Task DocumentInput()
    {
        Need();
        var (w, _) = await Documents();
        await using var __ = w;
        var journal = await w.Draft();
        var url = $"{w.Root}/journals/{journal}/attachments";
        var file = Bytes("x");
        async Task<HttpStatusCode> Try(object body) => (await w.Send(HttpMethod.Post, url, w.Preparer, body)).Status;

        foreach (var name in new[] { "", "   ", "a/b.pdf", "a\\b.pdf", "a\nb.pdf", new string('n', 201) })
            Assert.Equal(HttpStatusCode.BadRequest, await Try(Declare(file, name: name)));
        foreach (var type in new[] { "", "text/html", "image/svg+xml" })
            Assert.Equal(HttpStatusCode.BadRequest, await Try(Declare(file, type: type)));
        foreach (var size in new long[] { 0, -1, 20 * 1024 * 1024 + 1 })
            Assert.Equal(HttpStatusCode.BadRequest, await Try(Declare(file, size: size)));
        foreach (var sha in new[] { "", "abc", new string('g', 64), Sha(file) + "00" })
            Assert.Equal(HttpStatusCode.BadRequest, await Try(Declare(file, sha: sha)));
        Assert.Equal(HttpStatusCode.BadRequest, await Try(new { }));
        Assert.Equal(HttpStatusCode.BadRequest, (await Add(w, journal, file, key: null)).Status);
        Assert.Equal(0, await Sql<long>("SELECT count(*) FROM gl.attachment WHERE journal_id=@j", ("j", journal)));

        Assert.Equal(HttpStatusCode.OK, await Try(Declare(file, name: new string('n', 200), size: 20 * 1024 * 1024, sha: Sha(file).ToUpperInvariant())));
        var again = await Add(w, journal, file);
        Assert.Equal((HttpStatusCode.Conflict, "duplicate"), (again.Status, again.Title));
        for (var i = 1; i < 50; i++) Assert.Equal(HttpStatusCode.OK, (await Add(w, journal, Bytes("file " + i))).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Add(w, journal, Bytes("one too many"))).Status);
    }

    [SkippableFact(DisplayName = "X4 drafts can lose documents; a posted journal only gains them, even in a closed period")]
    public async Task DocumentState()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        async Task<int> Version() => (await w.Get(journal)).Body.GetProperty("version").GetInt32();

        var extra = await Attached(w, store, journal, "extra");
        Assert.Equal(2, await Version());   // evidence changed: whoever reviewed version 1 must look again
        var extraPath = await PathOf(extra);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Delete, $"{w.Root}/attachments/{extra}", w.Preparer)).Status);
        Assert.False(store.Files.ContainsKey(extraPath));
        Assert.Equal(1, await Events(extra, "remove_attachment"));
        Assert.Equal(3, await Version());
        var kept = await Attached(w, store, journal, "kept");
        var pending = (await Add(w, journal, Bytes("never uploaded"))).Id;

        Assert.Equal("stale_version", (await w.Send(HttpMethod.Post, $"{w.Root}/journals/{journal}/post?version=3", w.Approver)).Title);
        Assert.Equal(HttpStatusCode.OK, (await w.Post(journal)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Send(HttpMethod.Delete, $"{w.Root}/attachments/{kept}", w.Preparer)).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Delete, $"{w.Root}/attachments/{pending}", w.Preparer)).Status);   // never was evidence
        Assert.Equal(HttpStatusCode.NotFound, (await w.Send(HttpMethod.Delete, $"{w.Root}/attachments/{pending}", w.Preparer)).Status);

        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver)).Status);
        var version = await Version();
        var late = await Attached(w, store, journal, "arrived late");
        Assert.Equal(version, await Version());
        Assert.Equal(HttpStatusCode.OK, (await Complete(w, late)).Status);   // a repeat
        Assert.Equal(1, await Events(late, "attach"));
        Assert.Equal(HttpStatusCode.Conflict, (await w.Send(HttpMethod.Post, $"{w.Root}/attachments/{late}/upload-url", w.Preparer)).Status);
        Assert.Equal("OK", await Documented(w, content: true));

        // discarding a draft takes its documents with it, on the record
        await Period(w, 2026, "2026-02-01", "2026-02-28");
        var draft = (await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, w.Body(date: "2026-02-10"))).Id;
        var doomed = await Attached(w, store, draft, "doomed");
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Delete, $"{w.Root}/journals/{draft}", w.Preparer)).Status);
        Assert.Equal(1, await Events(doomed, "remove_attachment"));
        Assert.DoesNotContain(store.Files.Values, f => f.SequenceEqual(Bytes("doomed")));
        Assert.Equal("OK", await Documented(w));
    }

    [SkippableFact(DisplayName = "X5 every document endpoint is authorised by Ledg's own roles")]
    public async Task DocumentAccess()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        var id = await Attached(w, store, journal, "secret");
        var viewerSub = "s6view-" + Guid.NewGuid();
        var viewerId = await Sql<Guid>("INSERT INTO iam.app_user(issuer, subject) VALUES (@i,@s) RETURNING id", ("i", AuthTests.Issuer), ("s", viewerSub));
        await Exec("INSERT INTO iam.membership(user_id, legal_entity_id, role) VALUES (@u,@e,'viewer')", ("u", viewerId), ("e", w.X.Entity));
        var viewer = AuthTests.Token(viewerSub);
        var url = $"{w.Root}/attachments/{id}";
        (HttpMethod Method, string Path, object? Body)[] writes =
        [
            (HttpMethod.Post, $"{w.Root}/journals/{journal}/attachments", Declare(Bytes("new"))),
            (HttpMethod.Post, url + "/upload-url", null),
            (HttpMethod.Post, url + "/complete", null),
            (HttpMethod.Delete, url, null),
        ];
        var stranger = AuthTests.Token("nobody-" + Guid.NewGuid());
        foreach (var (method, path, body) in writes.Append((HttpMethod.Get, url + "/download", null)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await w.Send(method, path, "not-a-token", body)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(method, path, stranger, body)).Status);
        }
        foreach (var (method, path, body) in writes)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(method, path, viewer, body)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(method, path, w.Admin, body)).Status);   // administration grants no ledger writes
        }
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Get, url + "/download", viewer)).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Get, url + "/download", w.Admin)).Status);
        await Exec("UPDATE iam.app_user SET is_disabled = true WHERE id = @u", ("u", viewerId));
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Get, url + "/download", viewer)).Status);
    }

    [SkippableFact(DisplayName = "X6 another entity's journal or document is not found")]
    public async Task DocumentIsolation()
    {
        Need();
        var (a, store) = await Documents();
        await using var _ = a;
        var (b, _) = await Documents();
        await using var __ = b;
        var journal = await a.Draft();
        var id = await Attached(a, store, journal, "private to a");
        var url = $"{b.Root}/attachments/{id}";
        Assert.Equal(HttpStatusCode.NotFound, (await Add(b, journal, Bytes("planted"))).Status);
        foreach (var (method, path) in new[] { (HttpMethod.Get, url + "/download"), (HttpMethod.Post, url + "/upload-url"), (HttpMethod.Post, url + "/complete"), (HttpMethod.Delete, url) })
            Assert.Equal(HttpStatusCode.NotFound, (await b.Send(method, path, b.Both)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.Send(HttpMethod.Get, $"{a.Root}/attachments/{id}/download", b.Both)).Status);
        Assert.Equal(1, await Sql<long>("SELECT count(*) FROM gl.attachment WHERE journal_id=@j", ("j", journal)));
    }

    [SkippableFact(DisplayName = "X7 retries and simultaneous requests attach a document once")]
    public async Task DocumentRetries()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        var file = Bytes("once");
        var key = Guid.NewGuid().ToString();
        var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Add(w, journal, file, key: key)));
        Assert.All(all, r => Assert.True(r.Status == HttpStatusCode.OK, r.Text));
        var id = Assert.Single(all.Select(r => r.Id).Distinct());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Add(w, journal, Bytes("different"), key: key)).Status);

        store.Files[await PathOf(id)] = file;
        var done = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Complete(w, id)));
        Assert.All(done, r => Assert.True(r.Status == HttpStatusCode.OK, r.Text));
        Assert.Equal(1, await Events(id, "attach"));
    }

    [SkippableFact(DisplayName = "X8 removing a document and posting its journal at the same time never loses posted evidence")]
    public async Task DocumentRace()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        for (var i = 0; i < 8; i++)
        {
            var journal = await w.Draft();
            var id = await Attached(w, store, journal, "race " + i);
            var posting = w.Post(journal);
            var removing = w.Send(HttpMethod.Delete, $"{w.Root}/attachments/{id}", w.Preparer);
            var (posted, removed) = (await posting, await removing);
            Assert.Equal(HttpStatusCode.OK, posted.Status);
            Assert.True(removed.Status is HttpStatusCode.OK or HttpStatusCode.Conflict, removed.Text);
            var left = await Sql<long>("SELECT count(*) FROM gl.attachment WHERE id=@i", ("i", id));
            Assert.Equal(removed.Status == HttpStatusCode.OK ? 0 : 1, left);
        }
        Assert.Equal("OK", await Documented(w));
    }

    [SkippableFact(DisplayName = "X8 a removal that starts while the journal is being posted waits, then is refused")]
    public async Task DocumentRemoveDuringPost()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        var id = await Attached(w, store, journal, "held");
        await using var poster = await _pg.Owner();
        await using var posting = await poster.BeginTransactionAsync();
        await _pg.Exec(poster, "SELECT gl.post_journal(@j)", ("j", journal));
        var removing = w.Send(HttpMethod.Delete, $"{w.Root}/attachments/{id}", w.Preparer);
        await Task.Delay(1500);
        Assert.False(removing.IsCompleted);
        await posting.CommitAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await removing).Status);
        Assert.Equal("OK", await Documented(w, content: true));
    }

    [SkippableFact(DisplayName = "X9 when storage is down or not set up the answer is 503 and nothing changes")]
    public async Task StorageDown()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        await Attached(w, store, journal, "already there");
        var added = await Add(w, journal, Bytes("later"));
        store.Files[await PathOf(added.Id)] = Bytes("later");
        store.Down = true;
        foreach (var r in new[]
        {
            await Complete(w, added.Id),
            await w.Send(HttpMethod.Post, $"{w.Root}/attachments/{added.Id}/upload-url", w.Preparer),
            await w.Send(HttpMethod.Get, $"{w.Root}/verify?content=true", w.Approver),
        })
            Assert.Equal((HttpStatusCode.ServiceUnavailable, "storage_unavailable"), (r.Status, r.Title));
        Assert.Equal("pending", await Sql<string>("SELECT status FROM gl.attachment WHERE id=@i", ("i", added.Id)));

        await w.App.DisposeAsync();
        w.App = _auth.App();   // no storage configured
        var none = await Complete(w, added.Id);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "storage_unavailable"), (none.Status, none.Title));
    }

    [SkippableFact(DisplayName = "X10 verification detects a changed or deleted record, and a swapped or missing file")]
    public async Task DocumentTamper()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        var id = await Attached(w, store, journal, "evidence");
        Assert.Equal(HttpStatusCode.OK, (await w.Post(journal)).Status);
        var path = await PathOf(id);
        const string off = "SET session_replication_role = replica; ";

        store.Files[path] = Bytes("forgery!");
        Assert.Equal("OK", await Documented(w));
        Assert.StartsWith("CONTENT_MISMATCH", await Documented(w, content: true));
        store.Files.TryRemove(path, out byte[]? _);
        Assert.StartsWith("MISSING_OBJECT", await Documented(w, content: true));

        foreach (var change in new[] { "sha256 = sha256('x')", "file_name = 'other.pdf'", "size_bytes = 9", "status = 'pending'", "object_path = 'x'" })
        {
            var before = await Sql<string>("SELECT to_jsonb(a)::text FROM gl.attachment a WHERE id=@i", ("i", id));
            await Exec(off + $"UPDATE gl.attachment SET {change} WHERE id=@i", ("i", id));
            Assert.StartsWith("ATTACHMENT_", await Documented(w));
            await Exec(off + "DELETE FROM gl.attachment WHERE id=@i", ("i", id));
            await Exec(off + "INSERT INTO gl.attachment SELECT * FROM jsonb_populate_record(NULL::gl.attachment, @r::jsonb)", ("r", before));
            Assert.Equal("OK", await Documented(w));
        }
        await Exec(off + "DELETE FROM gl.attachment WHERE id=@i", ("i", id));
        Assert.StartsWith("ATTACHMENT_MISSING", await Documented(w));
    }

    [SkippableFact(DisplayName = "X11 the application role cannot write documents; the owner cannot change posted ones")]
    public async Task DocumentPrivileges()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        var id = await Attached(w, store, journal, "locked");
        Assert.Equal(HttpStatusCode.OK, (await w.Post(journal)).Status);
        await using (var app = await _pg.App())
            foreach (var sql in new[] { "INSERT INTO gl.attachment DEFAULT VALUES", "UPDATE gl.attachment SET file_name = 'y'", "DELETE FROM gl.attachment" })
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(app, sql))).SqlState);
        await using var owner = await _pg.Owner();
        foreach (var sql in new[] { "UPDATE gl.attachment SET file_name = 'y' WHERE id=@i", "DELETE FROM gl.attachment WHERE id=@i" })
            await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(owner, sql, ("i", id)));
        await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(owner, "TRUNCATE gl.attachment"));
    }

    [SkippableFact(DisplayName = "X12 the audit trail export lists documents attached and removed")]
    public async Task DocumentAuditTrail()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        var id = await Attached(w, store, journal, "trail");
        await w.Send(HttpMethod.Delete, $"{w.Root}/journals/{journal}", w.Preparer);
        var today = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
        var csv = await w.Send(HttpMethod.Get, $"{w.Root}/reports/books/audit-trail?from={today}&to={today}&format=csv", w.Admin);
        Assert.True(csv.Status == HttpStatusCode.OK, csv.Text);
        Assert.Contains("attach", csv.Text);
        Assert.Contains("remove_attachment", csv.Text);
        Assert.Contains(id.ToString(), csv.Text);
    }
}

public partial class PostingTests
{
    [SkippableFact(DisplayName = "O12 closing a period through the API writes its digest to the vault")]
    public async Task CloseStoresDigest()
    {
        Need();
        await using var w = await Setup();
        var vault = Directory.CreateTempSubdirectory("ledg-close-").FullName;
        await w.App.DisposeAsync();
        w.App = _auth.App().WithWebHostBuilder(b => b.UseSetting("LEDG_VAULT", vault));
        var closed = await w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver);
        Assert.True(closed.Status == HttpStatusCode.OK, closed.Text);
        var hash = closed.Body.GetProperty("digest").GetProperty("auditHash").GetString()!;
        Assert.Contains(Directory.GetFiles(vault, "*.json", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains(hash));
        Directory.Delete(vault, true);
    }
}

public partial class PostingTests
{
    [SkippableFact(DisplayName = "X15 an upload that never finished on a posted journal can be removed and attached again")]
    public async Task PendingOnPosted()
    {
        Need();
        var (w, store) = await Documents();
        await using var _ = w;
        var journal = await w.Draft();
        var posted = await w.Send(HttpMethod.Post, $"{w.Root}/journals/{journal}/post", w.Approver);
        Assert.True(posted.Status == HttpStatusCode.OK, posted.Text);
        var first = await Add(w, journal, Bytes("late"));
        var removed = await w.Send(HttpMethod.Delete, $"{w.Root}/attachments/{first.Id}", w.Preparer);
        Assert.True(removed.Status == HttpStatusCode.OK, removed.Text);
        await Attached(w, store, journal, "late");
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ledg.Db.Tests;
using Ledg.Migrations;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Ledg.Api.Tests;

/// S4. Test ids follow docs/delivery/S4_RULE_MATRIX.md.
[Collection("api")]
public partial class PostingTests
{
    private readonly PgFixture _pg;
    private readonly AuthTests _auth;
    public PostingTests(PgFixture pg) { _pg = pg; _auth = new AuthTests(pg); }
    private void Need() => Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");

    private sealed record Reply(HttpStatusCode Status, string Text)
    {
        public JsonElement Body => JsonDocument.Parse(Text).RootElement;
        public Guid Id => Body.GetProperty("id").GetGuid();
        public string Title => Body.GetProperty("title").GetString()!;
    }

    private sealed class World : IAsyncDisposable
    {
        public required WebApplicationFactory<Program> App;
        public required PgFixture.Ctx X;
        public required string Preparer, Approver, Both, Admin;
        public string Root => $"/api/entities/{X.Entity}";

        public async Task<Reply> Send(HttpMethod method, string url, string token, object? json = null, string? key = "new")
        {
            using var client = App.CreateClient();
            var request = new HttpRequestMessage(method, url);
            request.Headers.Add("Authorization", "Bearer " + token);
            if (key is not null) request.Headers.Add("Idempotency-Key", key == "new" ? Guid.NewGuid().ToString() : key);
            if (json is not null) request.Content = JsonContent.Create(json);
            var response = await client.SendAsync(request);
            return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        public object Body(decimal debit = 100, decimal credit = 100, string date = "2026-01-15", string? sourceId = null, object[]? references = null) => new
        {
            accountingDate = date,
            description = "sale",
            sourceSystem = sourceId is null ? null : "expens",
            sourceId,
            eventType = sourceId is null ? null : "approved",
            references = references ?? [],
            lines = new object[] { new { accountId = X.Cash, debit }, new { accountId = X.Revenue, credit } },
        };

        public async Task<Guid> Draft(string? token = null, decimal debit = 100, decimal credit = 100)
        {
            var r = await Send(HttpMethod.Post, Root + "/journals", token ?? Preparer, Body(debit, credit));
            Assert.True(r.Status == HttpStatusCode.OK, r.Text);
            return r.Id;
        }

        public Task<Reply> Post(Guid journal, string? token = null) => Send(HttpMethod.Post, $"{Root}/journals/{journal}/post", token ?? Approver);
        public Task<Reply> Get(Guid journal) => Send(HttpMethod.Get, $"{Root}/journals/{journal}", Approver);

        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private async Task<World> Setup(string periodEnd = "2026-01-31")
    {
        var x = await _pg.SeedEntity("S4", periodEnd: periodEnd);
        async Task<string> User(params string[] roles)
        {
            var sub = "s4-" + Guid.NewGuid();
            await using var o = await _pg.Owner();
            var id = await _pg.Scalar<Guid>(o, "INSERT INTO iam.app_user(issuer, subject) VALUES (@i,@s) RETURNING id", ("i", AuthTests.Issuer), ("s", sub));
            foreach (var role in roles)
                await _pg.Exec(o, "INSERT INTO iam.membership(user_id, legal_entity_id, role) VALUES (@u,@e,@r)", ("u", id), ("e", x.Entity), ("r", role));
            return AuthTests.Token(sub);
        }
        var admin = "s4adm-" + Guid.NewGuid();
        await Provisioning.CreateAdminAsync(_pg.OwnerConn, AuthTests.Issuer, admin, null);
        return new World { App = _auth.App(), X = x, Preparer = await User("preparer"), Approver = await User("approver"), Both = await User("preparer", "approver"), Admin = AuthTests.Token(admin) };
    }

    private async Task<T> Sql<T>(string sql, params (string, object?)[] ps)
    {
        await using var o = await _pg.Owner();
        return await _pg.Scalar<T>(o, sql, ps);
    }

    private async Task Exec(string sql, params (string, object?)[] ps)
    {
        await using var o = await _pg.Owner();
        await _pg.Exec(o, sql, ps);
    }

    private Task<long> Journals(World w) => Sql<long>("SELECT count(*) FROM gl.journal WHERE legal_entity_id=@e", ("e", w.X.Entity));

    [SkippableFact(DisplayName = "P1 a draft is created, read, edited and posted; every step is audited with its actor")]
    public async Task Lifecycle()
    {
        Need();
        await using var w = await Setup();
        var id = await w.Draft(debit: 100, credit: 90);
        Assert.Equal(1, (await w.Get(id)).Body.GetProperty("version").GetInt32());
        var edit = new { version = 1, accountingDate = "2026-01-16", description = "fixed", references = Array.Empty<object>(),
            lines = new object[] { new { accountId = w.X.Cash, debit = 90 }, new { accountId = w.X.Revenue, credit = 90 } } };
        var r = await w.Send(HttpMethod.Put, $"{w.Root}/journals/{id}", w.Preparer, edit);
        Assert.True(r.Status == HttpStatusCode.OK, r.Text);
        var read = (await w.Get(id)).Body;
        Assert.Equal(2, read.GetProperty("version").GetInt32());
        Assert.Equal("fixed", read.GetProperty("description").GetString());
        Assert.Equal(90m, read.GetProperty("lines")[0].GetProperty("txnDebit").GetDecimal());
        Assert.Equal(HttpStatusCode.OK, (await w.Post(id)).Status);
        Assert.Equal("posted", (await w.Get(id)).Body.GetProperty("status").GetString());
        Assert.Equal(3, await Sql<long>("SELECT count(*) FROM gl.audit_event WHERE journal_id=@j AND actor IS NOT NULL AND action IN ('create_draft','edit_draft','post')", ("j", id)));
    }

    [SkippableFact(DisplayName = "P2 a stale edit or post is refused; a posted journal cannot be edited or discarded")]
    public async Task StaleAndImmutable()
    {
        Need();
        await using var w = await Setup();
        var id = await w.Draft();
        object Edit(int version) => new { version, accountingDate = "2026-01-15", description = "v", references = Array.Empty<object>(),
            lines = new object[] { new { accountId = w.X.Cash, debit = 5 }, new { accountId = w.X.Revenue, credit = 5 } } };
        var url = $"{w.Root}/journals/{id}";
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Put, url, w.Preparer, Edit(1))).Status);
        Assert.Equal("stale_version", (await w.Send(HttpMethod.Put, url, w.Preparer, Edit(1))).Title);
        Assert.Equal("stale_version", (await w.Send(HttpMethod.Post, url + "/post?version=1", w.Approver)).Title);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, url + "/post?version=2", w.Approver)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Send(HttpMethod.Put, url, w.Preparer, Edit(2))).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Send(HttpMethod.Delete, url, w.Preparer)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, url, w.Preparer, new { version = 2 })).Status);
    }

    [SkippableFact(DisplayName = "P3 unbalanced, closed period, duplicate source and bad values come back as clear errors")]
    public async Task Errors()
    {
        Need();
        await using var w = await Setup();
        var bad = await w.Draft(debit: 100, credit: 99);
        var r = await w.Post(bad);
        Assert.Equal((HttpStatusCode.Conflict, "unbalanced"), (r.Status, r.Title));
        Assert.Equal("draft", (await w.Get(bad)).Body.GetProperty("status").GetString());
        var good = await w.Draft();
        Assert.Equal(1, (await w.Post(good)).Body.GetProperty("result").GetInt64());   // the failed post used no number

        var url = w.Root + "/journals";
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, url, w.Preparer, w.Body(sourceId: "E-1"))).Status);
        var dup = await w.Send(HttpMethod.Post, url, w.Preparer, w.Body(sourceId: "E-1"));
        Assert.Equal((HttpStatusCode.Conflict, "duplicate_source"), (dup.Status, dup.Title));

        var outside = await w.Send(HttpMethod.Post, url, w.Preparer, w.Body(date: "2027-05-01"));
        Assert.Equal((HttpStatusCode.Conflict, "no_period"), (outside.Status, outside.Title));

        foreach (var amount in new[] { -1m, 0m, 1.00001m })
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, url, w.Preparer, w.Body(debit: amount))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, url, w.Preparer, new { accountingDate = "2026-01-15" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, url, w.Preparer, w.Body(), key: null)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, url, w.Admin, w.Body())).Status);

        await Exec("DELETE FROM gl.journal_line WHERE legal_entity_id=@e AND journal_id IN (SELECT id FROM gl.journal WHERE status='draft')", ("e", w.X.Entity));
        await Exec("DELETE FROM gl.journal WHERE legal_entity_id=@e AND status='draft'", ("e", w.X.Entity));
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver)).Status);
        var closed = await w.Send(HttpMethod.Post, url, w.Preparer, w.Body());
        Assert.Equal((HttpStatusCode.Conflict, "period_not_open"), (closed.Status, closed.Title));
    }

    [SkippableFact(DisplayName = "E5 100 identical requests at once create one journal")]
    public async Task OneJournal()
    {
        Need();
        await using var w = await Setup();
        var key = Guid.NewGuid().ToString();
        var body = w.Body(sourceId: "E-100");
        var results = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, body, key)));
        Assert.All(results, r => Assert.True(r.Status == HttpStatusCode.OK, r.Text));
        Assert.Single(results.Select(r => r.Text).Distinct());
        Assert.Equal(1, await Journals(w));
    }

    [SkippableFact(DisplayName = "E2 preflight returns every fault and writes nothing; no fault means it posts")]
    public async Task Preflight()
    {
        Need();
        await using var w = await Setup();
        var id = await w.Draft(debit: 100, credit: 90);
        await Exec("UPDATE gl.account SET is_active=false WHERE id=@a", ("a", w.X.Revenue));
        var audit = await Sql<long>("SELECT head_seq FROM gl.audit_chain");
        var r = await w.Send(HttpMethod.Get, $"{w.Root}/journals/{id}/preflight", w.Preparer);
        var codes = r.Body.GetProperty("faults").EnumerateArray().Select(f => f.GetProperty("code").GetString()).Order().ToArray();
        Assert.Equal(new[] { "currency_unbalanced", "inactive_account", "unbalanced" }, codes);
        Assert.Equal(audit, await Sql<long>("SELECT head_seq FROM gl.audit_chain"));
        Assert.Equal("draft", (await w.Get(id)).Body.GetProperty("status").GetString());
        await Exec("UPDATE gl.account SET is_active=true WHERE id=@a", ("a", w.X.Revenue));
        var ok = await w.Draft();
        Assert.Equal(0, (await w.Send(HttpMethod.Get, $"{w.Root}/journals/{ok}/preflight", w.Preparer)).Body.GetProperty("faults").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await w.Post(ok)).Status);
    }

    [SkippableFact(DisplayName = "P5 preflight and posting agree on every fault")]
    public async Task PreflightParity()
    {
        Need();
        await using var w = await Setup();
        async Task Check(Guid id, string code)
        {
            var r = await w.Send(HttpMethod.Get, $"{w.Root}/journals/{id}/preflight", w.Preparer);
            Assert.Contains(code, r.Body.GetProperty("faults").EnumerateArray().Select(f => f.GetProperty("code").GetString()));
            Assert.Equal(HttpStatusCode.Conflict, (await w.Post(id)).Status);
        }
        async Task<Guid> Lines(params object[] lines)
        {
            var r = await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, new { accountingDate = "2026-01-15", lines });
            Assert.True(r.Status == HttpStatusCode.OK, r.Text);
            return r.Id;
        }
        await Check(await Lines(new { accountId = w.X.Cash, debit = 1 }), "too_few_lines");
        await Check(await Lines(new { accountId = w.X.Cash, debit = 1, rate = 2 }, new { accountId = w.X.Revenue, credit = 2 }), "functional_rate");
        await Check(await Lines(new { accountId = w.X.Cash, debit = 5, isRounding = true }, new { accountId = w.X.Revenue, credit = 5, isRounding = true }), "rounding_tolerance");
        await Check(await _pg.Draft(w.X, 1, 1, date: "2026-03-01"), "date_outside_period");   // not possible through the API
        var parent = await w.Draft();
        await Exec("INSERT INTO gl.account(legal_entity_id, code, name, account_type, parent_id) VALUES (@e,'11','c','asset',@p)", ("e", w.X.Entity), ("p", w.X.Cash));
        await Check(parent, "parent_account");
    }

    [SkippableFact(DisplayName = "E3 correct reverses and opens a linked, prefilled draft; the original is unchanged")]
    public async Task Correct()
    {
        Need();
        await using var w = await Setup();
        var created = await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer,
            w.Body(sourceId: "E-3", references: [new { system = "expens", id = "R-9", label = "Receipt 9" }]));
        var id = created.Id;
        await w.Post(id);
        var hash = await Sql<string>("SELECT encode(row_hash,'hex') FROM gl.journal WHERE id=@j", ("j", id));
        var url = $"{w.Root}/journals/{id}/correct?date=2026-01-20";
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, url, w.Preparer)).Status);
        var key = Guid.NewGuid().ToString();
        var r = await w.Send(HttpMethod.Post, url, w.Approver, key: key);
        Assert.True(r.Status == HttpStatusCode.OK, r.Text);
        Assert.Equal(r.Text, (await w.Send(HttpMethod.Post, url, w.Approver, key: key)).Text);
        var draft = (await w.Get(r.Body.GetProperty("draftId").GetGuid())).Body;
        Assert.Equal("draft", draft.GetProperty("status").GetString());
        Assert.Equal(id, draft.GetProperty("correctsJournalId").GetGuid());
        Assert.Equal(2, draft.GetProperty("lines").GetArrayLength());
        Assert.Equal("R-9", draft.GetProperty("references")[0].GetProperty("id").GetString());
        Assert.Equal(id, (await w.Get(r.Body.GetProperty("reversalId").GetGuid())).Body.GetProperty("reversesJournalId").GetGuid());
        Assert.Equal(hash, await Sql<string>("SELECT encode(row_hash,'hex') FROM gl.journal WHERE id=@j", ("j", id)));
        Assert.Equal(3, await Journals(w));
        Assert.Equal(HttpStatusCode.Conflict, (await w.Send(HttpMethod.Post, url, w.Approver)).Status);
        Assert.Equal(3, await Journals(w));
    }

    [SkippableFact(DisplayName = "E4 with maker-checker on, nobody posts a journal they created or edited")]
    public async Task MakerChecker()
    {
        Need();
        await using var w = await Setup();
        var settings = w.Root + "/settings";
        var own = await w.Draft(w.Both);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Put, settings, w.Approver, new { makerChecker = true })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, settings, w.Admin, new { })).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Put, settings, w.Admin, new { makerChecker = true })).Status);
        var r = await w.Post(own, w.Both);
        Assert.Equal((HttpStatusCode.Forbidden, "maker_checker"), (r.Status, r.Title));

        var edited = await w.Draft();
        var edit = new { version = 1, accountingDate = "2026-01-15", description = "mine now", references = Array.Empty<object>(),
            lines = new object[] { new { accountId = w.X.Cash, debit = 1 }, new { accountId = w.X.Revenue, credit = 1 } } };
        await w.Send(HttpMethod.Put, $"{w.Root}/journals/{edited}", w.Both, edit);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Post(edited, w.Both)).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Post(edited)).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Post(own)).Status);
    }

    [SkippableFact(DisplayName = "E1 closing returns a digest; verify detects edited rows and a removed newest journal")]
    public async Task Verifiable()
    {
        Need();
        await using var w = await Setup();
        var first = await w.Draft(); await w.Post(first);
        var second = await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, w.Body(references: [new { system = "hris", id = "P-1", label = "Payroll" }]));
        await w.Post(second.Id);
        var digest = (await w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver)).Body.GetProperty("digest");
        var query = $"?ledgerSeq={digest.GetProperty("ledgerSeq").GetInt64()}&ledgerHash={digest.GetProperty("ledgerHash").GetString()}" +
                    $"&auditSeq={digest.GetProperty("auditSeq").GetInt64()}&auditHash={digest.GetProperty("auditHash").GetString()}";
        async Task<(string Ledger, string Audit)> Verify()
        {
            var r = await w.Send(HttpMethod.Get, $"{w.Root}/verify{query}", w.Approver);
            Assert.True(r.Status == HttpStatusCode.OK, r.Text);
            return (r.Body.GetProperty("ledger").GetString()!, r.Body.GetProperty("audit").GetString()!);
        }
        Assert.Equal("OK", (await Verify()).Ledger);

        const string off = "SET session_replication_role = replica; ";
        await Exec(off + "UPDATE gl.journal_reference SET label='forged' WHERE journal_id=@j", ("j", second.Id));
        Assert.StartsWith("ROW_MODIFIED", (await Verify()).Ledger);
        await Exec(off + "UPDATE gl.journal_reference SET label='Payroll' WHERE journal_id=@j", ("j", second.Id));

        await Exec(off + "DELETE FROM gl.journal_reference WHERE journal_id=@j", ("j", second.Id));
        await Exec(off + "DELETE FROM gl.journal_line WHERE journal_id=@j", ("j", second.Id));
        await Exec(off + "DELETE FROM gl.journal WHERE id=@j", ("j", second.Id));
        // the owner also rewinds the chain head, so only the externally held digest can notice
        await Exec(off + "UPDATE gl.ledger_chain SET head_seq=1, head_hash=(SELECT row_hash FROM gl.journal WHERE id=@j) WHERE ledger_id=@l", ("j", first), ("l", w.X.Ledger));
        Assert.StartsWith("DIGEST_MISMATCH", (await Verify()).Ledger);
    }

    [SkippableFact(DisplayName = "P4 posting while closing leaves no draft and no gap")]
    public async Task PostCloseRace()
    {
        Need();
        await using var w = await Setup();
        var ids = new List<Guid>();
        for (var i = 0; i < 10; i++) ids.Add(await w.Draft());
        var posts = ids.Select(i => w.Post(i)).ToList();
        var close = w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver);
        var results = await Task.WhenAll(posts.Append(close));
        Assert.All(results, r => Assert.True(r.Status is HttpStatusCode.OK or HttpStatusCode.Conflict, r.Text));
        var closed = await Sql<string>("SELECT status FROM gl.accounting_period WHERE id=@p", ("p", w.X.Period)) == "closed";
        var drafts = await Sql<long>("SELECT count(*) FROM gl.journal WHERE period_id=@p AND status='draft'", ("p", w.X.Period));
        Assert.False(closed && drafts > 0);
        Assert.Equal(await Sql<long>("SELECT count(*) FROM gl.journal WHERE period_id=@p AND status='posted'", ("p", w.X.Period)),
            await Sql<long>("SELECT coalesce(max(journal_number),0) FROM gl.journal WHERE period_id=@p", ("p", w.X.Period)));
    }
}

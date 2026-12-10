using System.Net;
using Ledg.Db.Tests;
using Npgsql;
using Xunit;

namespace Ledg.Api.Tests;

/// S4 cases by type: authorisation, isolation, lifecycle, boundaries, money, retries, concurrency, database privileges.
public partial class PostingTests
{
    private async Task<string> Member(World w, bool mfa = true, TimeSpan? mfaAge = null, bool disabled = false, params string[] roles)
    {
        var sub = "k-" + Guid.NewGuid();
        var id = await Sql<Guid>("INSERT INTO iam.app_user(issuer, subject, is_disabled) VALUES (@i,@s,@d) RETURNING id", ("i", AuthTests.Issuer), ("s", sub), ("d", disabled));
        foreach (var role in roles)
            await Exec("INSERT INTO iam.membership(user_id, legal_entity_id, role) VALUES (@u,@e,@r)", ("u", id), ("e", w.X.Entity), ("r", role));
        return AuthTests.Token(sub, mfa: mfa, mfaAge: mfaAge);
    }

    private static object Edit(World w, int version, decimal amount = 7) => new
    {
        version, accountingDate = "2026-01-16", description = "edit", references = Array.Empty<object>(),
        lines = new object[] { new { accountId = w.X.Cash, debit = amount }, new { accountId = w.X.Revenue, credit = amount } },
    };

    private static (HttpMethod Method, string Url, object? Body)[] Calls(World w, Guid draft, Guid posted) =>
    [
        (HttpMethod.Post, $"{w.Root}/journals", w.Body()),
        (HttpMethod.Put, $"{w.Root}/journals/{draft}", Edit(w, 1)),
        (HttpMethod.Delete, $"{w.Root}/journals/{draft}", null),
        (HttpMethod.Post, $"{w.Root}/journals/{draft}/post", null),
        (HttpMethod.Post, $"{w.Root}/journals/{posted}/reverse?date=2026-01-20", null),
        (HttpMethod.Post, $"{w.Root}/journals/{posted}/correct?date=2026-01-20", null),
        (HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", null),
        (HttpMethod.Get, $"{w.Root}/journals/{draft}", null),
        (HttpMethod.Get, $"{w.Root}/journals/{draft}/preflight", null),
        (HttpMethod.Get, $"{w.Root}/verify", null),
    ];

    [SkippableFact(DisplayName = "K1 every endpoint refuses outsiders, disabled users and missing sign-in; viewers only read")]
    public async Task AuthorisationMatrix()
    {
        Need();
        await using var w = await Setup();
        await using var other = await Setup();
        var posted = await w.Draft(); await w.Post(posted);
        var draft = await w.Draft();
        var calls = Calls(w, draft, posted);
        var viewer = await Member(w, roles: "viewer");
        var disabled = await Member(w, disabled: true, roles: "approver");

        for (var i = 0; i < calls.Length; i++)
        {
            var (method, url, body) = calls[i];
            var read = method == HttpMethod.Get;
            foreach (var (token, expected) in new[] { (other.Approver, HttpStatusCode.Forbidden), (disabled, HttpStatusCode.Forbidden), ("junk", HttpStatusCode.Unauthorized),
                         (viewer, read ? HttpStatusCode.OK : HttpStatusCode.Forbidden) })
            {
                var r = await w.Send(method, url, token, body);
                Assert.True(r.Status == expected, $"{method} {url}: {(int)r.Status} instead of {(int)expected}");
            }
        }
        Assert.Equal(2, await Journals(w));
    }

    [SkippableFact(DisplayName = "K2 post, reverse, correct and close need a recent second factor")]
    public async Task SecondFactor()
    {
        Need();
        await using var w = await Setup();
        var posted = await w.Draft(); await w.Post(posted);
        var draft = await w.Draft();
        var weak = new[] { await Member(w, mfa: false, roles: "approver"), await Member(w, mfaAge: TimeSpan.FromHours(13), roles: "approver") };
        foreach (var token in weak)
            foreach (var (method, url, body) in Calls(w, draft, posted)[3..7])
            {
                var r = await w.Send(method, url, token, body);
                Assert.Equal((HttpStatusCode.Forbidden, "mfa_required"), (r.Status, r.Title));
            }
        Assert.Equal(2, await Journals(w));
    }

    [SkippableFact(DisplayName = "K3 another entity's journals, periods and accounts cannot be reached or used")]
    public async Task Isolation()
    {
        Need();
        await using var w = await Setup();
        await using var other = await Setup();
        var posted = await other.Draft(); await other.Post(posted);
        var draft = await other.Draft();
        // own entity in the path, the other entity's records
        var calls = Calls(w, draft, posted).Skip(1).Take(8)
            .Select(c => (c.Method, Url: c.Url.Replace(w.X.Period.ToString(), other.X.Period.ToString()), c.Body));
        foreach (var (method, url, body) in calls)
        {
            var r = await w.Send(method, url, w.Both, body);
            Assert.True(r.Status == HttpStatusCode.NotFound, $"{method} {url}: {(int)r.Status} {r.Text}");
        }
        foreach (var account in new[] { other.X.Cash, Guid.NewGuid() })
        {
            var r = await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer,
                new { accountingDate = "2026-01-15", lines = new[] { new { accountId = account, debit = 1 } } });
            Assert.Equal((HttpStatusCode.Conflict, "invalid_reference"), (r.Status, r.Title));
        }
    }

    [SkippableFact(DisplayName = "K4 discarding frees the source key; repeats and wrong states are refused")]
    public async Task Lifecycles()
    {
        Need();
        await using var w = await Setup();
        var url = w.Root + "/journals";
        var body = w.Body(sourceId: "K4", references: [new { system = "s", id = "1", label = "l" }]);
        var first = await w.Send(HttpMethod.Post, url, w.Preparer, body);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Delete, $"{url}/{first.Id}", w.Preparer)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Send(HttpMethod.Delete, $"{url}/{first.Id}", w.Preparer)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Get(first.Id)).Status);
        var second = await w.Send(HttpMethod.Post, url, w.Preparer, body);
        Assert.Equal(HttpStatusCode.OK, second.Status);

        foreach (var action in new[] { "reverse", "correct" })   // not posted yet
            Assert.Equal(HttpStatusCode.Conflict, (await w.Send(HttpMethod.Post, $"{url}/{second.Id}/{action}?date=2026-01-20", w.Approver)).Status);
        Assert.Equal(1, (await w.Post(second.Id)).Body.GetProperty("result").GetInt64());
        Assert.Equal(1, (await w.Post(second.Id)).Body.GetProperty("result").GetInt64());   // repeat
        Assert.Equal(HttpStatusCode.Conflict, (await w.Send(HttpMethod.Post, $"{url}/{second.Id}/correct?date=2026-01-01", w.Approver)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"{url}/{second.Id}/correct?date=nonsense", w.Approver)).Status);
        Assert.Equal(1, await Journals(w));
    }

    [SkippableFact(DisplayName = "K5 a correction after close lands in the next open period and can be edited, discarded or posted")]
    public async Task CorrectAfterClose()
    {
        Need();
        await using var w = await Setup();
        var a = await w.Draft(); await w.Post(a);
        var b = await w.Draft(); await w.Post(b);
        await _pg.AddPeriod(w.X, "2026-02-01", "2026-02-28");
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver)).Status);

        async Task<Guid> Correct(Guid id) => (await w.Send(HttpMethod.Post, $"{w.Root}/journals/{id}/correct?date=2026-01-20", w.Approver)).Body.GetProperty("draftId").GetGuid();
        var kept = await Correct(a);
        Assert.Equal("2026-02-01", (await w.Get(kept)).Body.GetProperty("accountingDate").GetString());
        var edit = new { version = 1, accountingDate = "2026-02-02", description = "right amount", references = Array.Empty<object>(),
            lines = new object[] { new { accountId = w.X.Cash, debit = 3 }, new { accountId = w.X.Revenue, credit = 3 } } };
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Put, $"{w.Root}/journals/{kept}", w.Preparer, edit)).Status);
        Assert.Equal(a, (await w.Get(kept)).Body.GetProperty("correctsJournalId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await w.Post(kept)).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Delete, $"{w.Root}/journals/{await Correct(b)}", w.Preparer)).Status);
        Assert.Equal("OK", (await w.Send(HttpMethod.Get, $"{w.Root}/verify", w.Approver)).Body.GetProperty("ledger").GetString());
    }

    [SkippableFact(DisplayName = "K6 values at the limits are accepted and one step beyond is refused")]
    public async Task Boundaries()
    {
        Need();
        await using var w = await Setup();
        async Task<HttpStatusCode> Create(string date = "2026-01-15", int lines = 2, int description = 0, decimal amount = 1, int references = 0)
            => (await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, new
            {
                accountingDate = date, description = new string('d', description),
                references = Enumerable.Range(0, references).Select(i => new { system = "s", id = $"{i}", label = "l" }),
                lines = Enumerable.Range(0, lines).Select(i => new { accountId = w.X.Cash, debit = amount }),
            })).Status;
        const HttpStatusCode ok = HttpStatusCode.OK, bad = HttpStatusCode.BadRequest;
        Assert.Equal(ok, await Create(date: "2026-01-01"));
        Assert.Equal(ok, await Create(date: "2026-01-31"));
        Assert.Equal(HttpStatusCode.Conflict, await Create(date: "2025-12-31"));
        Assert.Equal(HttpStatusCode.Conflict, await Create(date: "2026-02-01"));
        Assert.Equal(ok, await Create(lines: 1000));
        Assert.Equal(bad, await Create(lines: 1001));
        Assert.Equal(ok, await Create(references: 100));
        Assert.Equal(bad, await Create(references: 101));
        Assert.Equal(ok, await Create(description: 1000));
        Assert.Equal(ok, await Create(amount: 0.0001m));
        Assert.Equal(ok, await Create(amount: 999_999_999_999.9999m));
        Assert.Equal(bad, await Create(amount: 1_000_000_000_000m));
    }

    [SkippableFact(DisplayName = "K7 a foreign-currency journal with a rounding difference posts only with the rounding line")]
    public async Task ForeignCurrency()
    {
        Need();
        await using var w = await Setup();
        object Usd(Guid account, int debit, int credit) => new { accountId = account, debit, credit, currency = "USD", rate = 0.333m };
        var lines = new List<object> { Usd(w.X.Cash, 1, 0), Usd(w.X.Cash, 1, 0), Usd(w.X.Cash, 1, 0), Usd(w.X.Revenue, 0, 3) };
        async Task<Guid> Create() => (await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, new { accountingDate = "2026-01-15", lines })).Id;
        Assert.Equal("unbalanced", (await w.Post(await Create())).Title);
        lines.Add(new { accountId = w.X.Cash, debit = 0.01m, isRounding = true });
        var id = await Create();
        var read = (await w.Get(id)).Body.GetProperty("lines");
        Assert.Equal(0.33m, read[0].GetProperty("funcDebit").GetDecimal());
        Assert.Equal(1.00m, read[3].GetProperty("funcCredit").GetDecimal());
        Assert.Equal(HttpStatusCode.OK, (await w.Post(id)).Status);
    }

    [SkippableFact(DisplayName = "K8 draft keys: reuse is refused, a failure does not use one up, correct requires one")]
    public async Task Keys()
    {
        Need();
        await using var w = await Setup();
        var url = w.Root + "/journals";
        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.Conflict, (await w.Send(HttpMethod.Post, url, w.Preparer, w.Body(date: "2027-01-01"), key)).Status);
        var made = await w.Send(HttpMethod.Post, url, w.Preparer, w.Body(), key);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.Send(HttpMethod.Post, url, w.Preparer, w.Body(debit: 5), key)).Status);
        await w.Post(made.Id);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"{url}/{made.Id}/correct?date=2026-01-20", w.Approver, key: null)).Status);
        Assert.Equal(1, await Journals(w));
    }

    [SkippableFact(DisplayName = "K9 concurrent edits, post against edit, and double corrections each have one winner")]
    public async Task Races()
    {
        Need();
        await using var w = await Setup();
        var url = w.Root + "/journals";
        var id = await w.Draft();
        var edits = await Task.WhenAll(Enumerable.Range(1, 10).Select(i => w.Send(HttpMethod.Put, $"{url}/{id}", w.Preparer, Edit(w, 1, i))));
        Assert.Single(edits, r => r.Status == HttpStatusCode.OK);
        Assert.All(edits.Where(r => r.Status != HttpStatusCode.OK), r => Assert.Equal("stale_version", r.Title));

        for (var i = 0; i < 5; i++)
        {
            var raced = await w.Draft();
            var both = await Task.WhenAll(w.Send(HttpMethod.Put, $"{url}/{raced}", w.Preparer, Edit(w, 1)),
                w.Send(HttpMethod.Post, $"{url}/{raced}/post?version=1", w.Approver));
            Assert.Single(both, r => r.Status == HttpStatusCode.OK);
        }

        var posted = await w.Draft(); await w.Post(posted);
        var before = await Journals(w);
        var corrections = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => w.Send(HttpMethod.Post, $"{url}/{posted}/correct?date=2026-01-20", w.Approver)));
        Assert.Single(corrections, r => r.Status == HttpStatusCode.OK);
        Assert.All(corrections.Where(r => r.Status != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.Status));
        Assert.Equal(before + 2, await Journals(w));
    }

    [SkippableFact(DisplayName = "K10 the database refuses forged authorship and links, and keeps posted references")]
    public async Task Privileges()
    {
        Need();
        await using var w = await Setup();
        var id = (await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, w.Body(references: [new { system = "s", id = "1", label = "l" }]))).Id;
        await w.Post(id);
        await using var app = await _pg.App();
        const string insert = "INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type, created_by, {0}) VALUES (@j,@e,@l,@p,'2026-01-15','manual','someone', {1})";
        var forged = Guid.NewGuid();
        (string, object?)[] Ps(Guid journal) => [("j", journal), ("e", w.X.Entity), ("l", w.X.Ledger), ("p", w.X.Period), ("o", id)];
        await _pg.Exec(app, string.Format(insert, "version", "9"), Ps(forged));
        Assert.Equal(1, await Sql<long>("SELECT count(*) FROM gl.journal WHERE id=@j AND created_by IS NULL AND version=1", ("j", forged)));

        async Task Refused(string state, Func<Task> act) => Assert.Equal(state, (await Assert.ThrowsAsync<PostgresException>(act)).SqlState);
        await Refused("P0004", () => _pg.Exec(app, string.Format(insert, "corrects_journal_id", "@o"), Ps(Guid.NewGuid())));
        await Refused("42501", () => _pg.Exec(app, "UPDATE gl.journal_reference SET label='x' WHERE journal_id=@j", ("j", id)));
        await Refused("42501", () => _pg.Exec(app, "UPDATE gl.legal_entity SET name='x' WHERE id=@e", ("e", w.X.Entity)));
        await using var owner = await _pg.Owner();
        await Refused("P0001", () => _pg.Exec(owner, "UPDATE gl.journal_reference SET label='x' WHERE journal_id=@j", ("j", id)));
        await Refused("P0001", () => _pg.Exec(owner, "DELETE FROM gl.journal_reference WHERE journal_id=@j", ("j", id)));
    }

    [SkippableFact(DisplayName = "K11 reopen and settings refuse everyone but the right role with a recent second factor")]
    public async Task ReopenAndSettings()
    {
        Need();
        await using var w = await Setup();
        await using var other = await Setup();
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver)).Status);
        var reopen = (Url: $"{w.Root}/periods/{w.X.Period}/reopen", Method: HttpMethod.Post, Body: (object)new { reason = "late" });
        var settings = (Url: $"{w.Root}/settings", Method: HttpMethod.Put, Body: (object)new { makerChecker = true });
        var common = new[] { other.Approver, await Member(w, roles: "viewer"), await Member(w, disabled: true, roles: "approver"), w.Preparer };
        var refused = new[]
        {
            (reopen, common.Append(w.Admin).Append(await Member(w, mfa: false, roles: "approver")).Append(await Member(w, mfaAge: TimeSpan.FromHours(13), roles: "approver"))),
            (settings, common.Append(w.Approver)),
        };
        foreach (var (call, tokens) in refused)
        {
            foreach (var token in tokens)
                Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(call.Method, call.Url, token, call.Body)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await w.Send(call.Method, call.Url, "junk", call.Body)).Status);
        }
        Assert.Equal("closed", await Sql<string>("SELECT status FROM gl.accounting_period WHERE id=@p", ("p", w.X.Period)));
        Assert.False(await Sql<bool>("SELECT maker_checker FROM gl.legal_entity WHERE id=@e", ("e", w.X.Entity)));
        var elsewhere = await w.Send(HttpMethod.Post, $"{w.Root}/periods/{other.X.Period}/reopen", w.Approver, reopen.Body);
        Assert.Equal(HttpStatusCode.NotFound, elsewhere.Status);
    }
}

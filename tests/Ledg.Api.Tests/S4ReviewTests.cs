using System.Net;
using Xunit;

namespace Ledg.Api.Tests;

/// Gaps looked for by re-checking S4 a second time.
public partial class PostingTests
{
    private static object Two(World w, object first, object? references = null, string? description = null) => new
    {
        accountingDate = "2026-01-15", description, references,
        lines = new[] { first, new { accountId = w.X.Revenue, credit = 10 } },
    };

    [SkippableFact(DisplayName = "V1 a foreign-currency line without a rate is refused, not translated at 1")]
    public async Task ForeignNeedsRate()
    {
        Need();
        await using var w = await Setup();
        var url = w.Root + "/journals";
        var r = await w.Send(HttpMethod.Post, url, w.Preparer, Two(w, new { accountId = w.X.Cash, debit = 10, currency = "USD" }));
        Assert.True(r.Status == HttpStatusCode.BadRequest, r.Text);
        Assert.Equal(0, await Journals(w));
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, url, w.Preparer, Two(w, new { accountId = w.X.Cash, debit = 10, currency = "USD", rate = 58 }))).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, url, w.Preparer, Two(w, new { accountId = w.X.Cash, debit = 10, currency = "PHP" }))).Status);
    }

    [SkippableFact(DisplayName = "V2 input mistakes are a 400 that says what is wrong")]
    public async Task InputMistakes()
    {
        Need();
        await using var w = await Setup();
        var cash = new { accountId = w.X.Cash, debit = 10 };
        var reference = new { system = "s", id = "1", label = "l" };
        var bodies = new Dictionary<string, object>
        {
            ["incomplete source key"] = new { accountingDate = "2026-01-15", sourceSystem = "expens", sourceId = "1", lines = new[] { cash } },
            ["blank source key"] = new { accountingDate = "2026-01-15", sourceSystem = "expens", sourceId = " ", eventType = "x", lines = new[] { cash } },
            ["repeated reference"] = Two(w, cash, new[] { reference, reference }),
            ["long description"] = Two(w, cash, description: new string('d', 1001)),
            ["long label"] = Two(w, cash, new[] { new { system = "s", id = "1", label = new string('l', 201) } }),
            ["translates to zero"] = Two(w, new { accountId = w.X.Cash, debit = 0.0001m, currency = "USD", rate = 0.001m }),
        };
        foreach (var (name, body) in bodies)
        {
            var r = await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, body);
            Assert.True(r.Status == HttpStatusCode.BadRequest, $"{name}: {(int)r.Status} {r.Text}");
        }
        Assert.Equal(0, await Journals(w));
    }

    [SkippableFact(DisplayName = "V3 the digest of a ledger with nothing posted can be sent back to verify")]
    public async Task EmptyDigest()
    {
        Need();
        await using var w = await Setup();
        var d = (await w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver)).Body.GetProperty("digest");
        var r = await w.Send(HttpMethod.Get, $"{w.Root}/verify?ledgerSeq={d.GetProperty("ledgerSeq").GetInt64()}", w.Approver);
        Assert.True(r.Status == HttpStatusCode.OK, r.Text);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Get, $"{w.Root}/verify?ledgerSeq=1", w.Approver)).Status);
    }

    [SkippableFact(DisplayName = "V4 whoever may read a draft may preflight it")]
    public async Task AdminPreflight()
    {
        Need();
        await using var w = await Setup();
        var id = await w.Draft();
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Get, $"{w.Root}/journals/{id}", w.Admin)).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Get, $"{w.Root}/journals/{id}/preflight", w.Admin)).Status);
    }

    [SkippableFact(DisplayName = "V5 every refusal has a readable title, not a database code")]
    public async Task ReadableTitles()
    {
        Need();
        await using var w = await Setup();
        var year = await w.Send(HttpMethod.Post, w.Root + "/fiscal-years", w.Admin, new { fiscalYear = 2030, startDate = "2030-01-01" });
        Assert.Equal((HttpStatusCode.Conflict, "ledger_rule"), (year.Status, year.Title));
        var role = await w.Send(HttpMethod.Put, $"{w.Root}/members/{Guid.NewGuid()}/owner", w.Admin);
        Assert.Equal((HttpStatusCode.Conflict, "rule_violation"), (role.Status, role.Title));
    }

    [SkippableFact(DisplayName = "V6 a null body is a bad request")]
    public async Task NullBody()
    {
        Need();
        await using var w = await Setup();
        using var client = w.App.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, w.Root + "/journals") { Content = new StringContent("null", System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Add("Authorization", "Bearer " + w.Preparer);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode);
    }

    [SkippableFact(DisplayName = "V7 drafting, editing, posting and correcting alongside account changes all succeed")]
    public async Task NoDeadlock()
    {
        Need();
        await using var w = await Setup();
        var toCorrect = new List<Guid>();
        for (var i = 0; i < 8; i++) { var id = await w.Draft(); await w.Post(id); toCorrect.Add(id); }
        var toEdit = new List<Guid>();
        for (var i = 0; i < 8; i++) toEdit.Add(await w.Draft());

        var calls = new List<Task<Reply>>();
        for (var i = 0; i < 8; i++)
        {
            calls.Add(w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, w.Body()));
            calls.Add(w.Send(HttpMethod.Put, $"{w.Root}/journals/{toEdit[i]}", w.Preparer, new { version = 1, accountingDate = "2026-01-16", description = "e",
                references = Array.Empty<object>(), lines = new object[] { new { accountId = w.X.Cash, debit = 1 }, new { accountId = w.X.Revenue, credit = 1 } } }));
            calls.Add(w.Send(HttpMethod.Post, $"{w.Root}/journals/{toCorrect[i]}/correct?date=2026-01-20", w.Approver));
            // a child under an unused account locks the parent while posting goes on
            calls.Add(w.Send(HttpMethod.Post, w.Root + "/accounts", w.Admin, new { code = "9" + i, name = "n", accountType = "asset" }));
            calls.Add(w.Send(HttpMethod.Put, $"{w.Root}/accounts/{w.X.Cash}", w.Admin, new { name = "Cash " + i, isActive = true, parentId = (Guid?)null, description = (string?)null }));
        }
        Assert.All(await Task.WhenAll(calls), r => Assert.True(r.Status == HttpStatusCode.OK, r.Text));
    }
}

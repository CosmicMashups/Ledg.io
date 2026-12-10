using System.Net;
using System.Text.Json;
using Xunit;

namespace Ledg.Api.Tests;

/// S7 server changes. Test ids follow docs/delivery/S7_RULE_MATRIX.md.
public partial class PostingTests
{
    private static object SentLine(JsonElement l) => new
    {
        accountId = l.GetProperty("accountId").GetGuid(),
        currency = l.GetProperty("currency").GetString(),
        rate = l.GetProperty("rate").GetDecimal(),
        debit = l.GetProperty("debit").GetDecimal(),
        credit = l.GetProperty("credit").GetDecimal(),
        isRounding = l.GetProperty("isRounding").GetBoolean(),
    };

    [SkippableFact(DisplayName = "C1 lines are read with the names they are saved with, so a read draft can be saved back unchanged")]
    public async Task ReadNamesMatchSaveNames()
    {
        Need();
        await using var w = await Setup();
        var created = await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, new
        {
            accountingDate = "2026-01-15",
            description = "foreign sale with rounding",
            lines = new object[]
            {
                new { accountId = w.X.Cash, debit = 10, currency = "USD", rate = 56.125m },
                new { accountId = w.X.Revenue, credit = 561 },
                new { accountId = w.X.Revenue, credit = 0.25m, isRounding = true },
            },
        });
        Assert.True(created.Status == HttpStatusCode.OK, created.Text);
        var first = (await w.Get(created.Id)).Body;
        var lines = first.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal(10m, lines[0].GetProperty("debit").GetDecimal());
        Assert.Equal(561.25m, lines[0].GetProperty("funcDebit").GetDecimal());
        Assert.Equal(0.25m, lines[2].GetProperty("credit").GetDecimal());   // a rounding line is saved with its functional amount
        Assert.False(lines[0].TryGetProperty("txnDebit", out _));

        var edit = new { version = 1, accountingDate = "2026-01-15", description = "foreign sale with rounding",
            references = Array.Empty<object>(), lines = lines.Select(SentLine).ToArray() };
        var saved = await w.Send(HttpMethod.Put, $"{w.Root}/journals/{created.Id}", w.Preparer, edit);
        Assert.True(saved.Status == HttpStatusCode.OK, saved.Text);
        Assert.Equal(first.GetProperty("lines").GetRawText(), (await w.Get(created.Id)).Body.GetProperty("lines").GetRawText());
    }

    private static Guid[] Ids(Reply r) => r.Body.GetProperty("journals").EnumerateArray().Select(j => j.GetProperty("id").GetGuid()).ToArray();

    [SkippableFact(DisplayName = "C2 journals are listed, drafts first, and filtered by status, date, text and number")]
    public async Task ListJournals()
    {
        Need();
        await using var w = await Setup();
        var posted = await w.Draft(debit: 100, credit: 100);
        Assert.Equal(HttpStatusCode.OK, (await w.Post(posted)).Status);
        var rent = await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, new
        {
            accountingDate = "2026-01-10", description = "Rent all% paid_up",
            lines = new object[] { new { accountId = w.X.Cash, debit = 5 } },
        });
        Assert.True(rent.Status == HttpStatusCode.OK, rent.Text);
        Task<Reply> List(string query = "") => w.Send(HttpMethod.Get, $"{w.Root}/journals{query}", w.Approver);

        var all = await List();
        Assert.True(all.Status == HttpStatusCode.OK, all.Text);
        Assert.Equal(new[] { rent.Id, posted }, Ids(all));
        Assert.Equal(2, all.Body.GetProperty("total").GetInt64());
        var row = all.Body.GetProperty("journals")[1];
        Assert.Equal("posted", row.GetProperty("status").GetString());
        Assert.Equal(100m, row.GetProperty("amount").GetDecimal());
        Assert.False(row.GetProperty("reversed").GetBoolean());

        Assert.Equal(new[] { rent.Id }, Ids(await List("?status=draft")));
        Assert.Equal(new[] { posted }, Ids(await List("?status=posted")));
        Assert.Equal(new[] { posted }, Ids(await List("?from=2026-01-12&to=2026-01-31")));
        Assert.Equal(new[] { rent.Id }, Ids(await List("?q=" + Uri.EscapeDataString("all% paid_"))));
        Assert.Empty(Ids(await List("?q=" + Uri.EscapeDataString("%sale"))));   // wildcards are plain text
        Assert.Equal(new[] { posted }, Ids(await List("?q=" + row.GetProperty("journalNumber").GetInt64())));
        var second = await List("?page=2&pageSize=1");
        Assert.Equal(new[] { posted }, Ids(second));
        Assert.Equal(2, second.Body.GetProperty("total").GetInt64());
    }

    [SkippableFact(DisplayName = "C3 the list refuses bad filters and shows nothing to non-members")]
    public async Task ListIsGuarded()
    {
        Need();
        await using var w = await Setup();
        await using var other = await Setup();
        await other.Draft();
        foreach (var query in new[] { "?status=void", "?page=0", "?pageSize=100000", "?from=2026-02-01&to=2026-01-01" })
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Get, w.Root + "/journals" + query, w.Approver)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Get, other.Root + "/journals", w.Approver)).Status);
        Assert.Empty(Ids(await w.Send(HttpMethod.Get, w.Root + "/journals", w.Admin)));
    }

    [SkippableFact(DisplayName = "C4 the trial balance gives each account's type and the totals by type")]
    public async Task TotalsByType()
    {
        Need();
        await using var w = await Setup();
        Assert.Equal(HttpStatusCode.OK, (await w.Post(await w.Draft())).Status);
        var period = await Sql<Guid>("SELECT id FROM gl.accounting_period WHERE legal_entity_id=@e", ("e", w.X.Entity));
        var r = await w.Send(HttpMethod.Get, $"{w.Root}/reports/trial-balance?periodId={period}", w.Approver);
        Assert.True(r.Status == HttpStatusCode.OK, r.Text);
        var types = r.Body.GetProperty("rows").EnumerateArray().Select(x => x.GetProperty("accountType").GetString()).Order().ToArray();
        Assert.Equal(new[] { "asset", "revenue" }, types);
        var by = r.Body.GetProperty("totalsByType");
        Assert.Equal(100m, by.GetProperty("asset").GetDecimal());
        Assert.Equal(-100m, by.GetProperty("revenue").GetDecimal());
        Assert.Equal(0m, by.GetProperty("liability").GetDecimal());
        Assert.Equal(0m, by.GetProperty("equity").GetDecimal());
        Assert.Equal(0m, by.GetProperty("expense").GetDecimal());
    }
}

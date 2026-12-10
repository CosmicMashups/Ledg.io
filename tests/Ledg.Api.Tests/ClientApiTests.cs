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
}

using System.Net;
using System.Text;
using System.Text.Json;
using Ledg.Db.Tests;
using Xunit;

namespace Ledg.Api.Tests;

/// S5. Test ids follow docs/delivery/S5_RULE_MATRIX.md.
public partial class PostingTests
{
    private async Task<Guid> Period(World w, int year, string start, string end)
        => await Sql<Guid>("INSERT INTO gl.accounting_period(legal_entity_id, ledger_id, fiscal_year, start_date, end_date) VALUES (@e,@l,@y,@s::date,@d::date) RETURNING id",
            ("e", w.X.Entity), ("l", w.X.Ledger), ("y", year), ("s", start), ("d", end));

    private static async Task<Guid> Posted(World w, string date, decimal amount, Guid? debit = null, Guid? credit = null, string description = "sale")
    {
        var r = await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer, new
        {
            accountingDate = date, description,
            lines = new object[] { new { accountId = debit ?? w.X.Cash, debit = amount }, new { accountId = credit ?? w.X.Revenue, credit = amount } },
        });
        Assert.True(r.Status == HttpStatusCode.OK, r.Text);
        var posted = await w.Post(r.Id);
        Assert.True(posted.Status == HttpStatusCode.OK, posted.Text);
        return r.Id;
    }

    private static async Task<JsonElement> Report(World w, string path, string? token = null)
    {
        var r = await w.Send(HttpMethod.Get, w.Root + "/reports/" + path, token ?? w.Approver);
        Assert.True(r.Status == HttpStatusCode.OK, $"{(int)r.Status} {r.Text}");
        return r.Body.Clone();
    }

    private static async Task<HttpStatusCode> StatusOf(World w, string path) => (await w.Send(HttpMethod.Get, w.Root + "/reports/" + path, w.Approver)).Status;

    private static decimal Money(JsonElement e, string name) => e.GetProperty(name).GetDecimal();
    private static JsonElement Row(JsonElement tb, string code) => tb.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("code").GetString() == code);
    private static (decimal, decimal, decimal, decimal) Amounts(JsonElement r)
        => (Money(r, "openingBalance"), Money(r, "debit"), Money(r, "credit"), Money(r, "closingBalance"));

    [SkippableFact(DisplayName = "T1 the trial balance equals the sum of posted lines; drafts are left out")]
    public async Task TrialBalance()
    {
        Need();
        await using var w = await Setup();
        await Posted(w, "2026-01-05", 100);
        var wrong = await Posted(w, "2026-01-06", 40);
        await w.Send(HttpMethod.Post, $"{w.Root}/journals/{wrong}/reverse?date=2026-01-07", w.Approver);
        await w.Draft(debit: 999, credit: 999);

        var tb = await Report(w, $"trial-balance?periodId={w.X.Period}");
        Assert.Equal((0m, 140m, 40m, 100m), Amounts(Row(tb, "1000")));
        Assert.Equal((0m, 40m, 140m, -100m), Amounts(Row(tb, "4000")));
        Assert.Equal((0m, 180m, 180m, 0m), Amounts(tb.GetProperty("totals")));
        Assert.Equal(0m, Money(tb, "unclosedEarnings"));
        Assert.Equal(3, tb.GetProperty("asOf").GetInt64());
        Assert.Equal(await Sql<decimal>("SELECT sum(l.func_debit) FROM gl.journal_line l JOIN gl.journal j ON j.id=l.journal_id WHERE j.status='posted' AND j.legal_entity_id=@e", ("e", w.X.Entity)),
            Money(tb.GetProperty("totals"), "debit"));
    }

    [SkippableFact(DisplayName = "T2 balances carry forward; income and expense start at zero each fiscal year")]
    public async Task FiscalYear()
    {
        Need();
        await using var w = await Setup();
        var february = await Period(w, 2026, "2026-02-01", "2026-02-28");
        var next = await Period(w, 2027, "2026-03-01", "2026-03-31");   // the next fiscal year
        await Posted(w, "2026-01-31", 100);
        await Posted(w, "2026-02-01", 25);
        await Posted(w, "2026-03-01", 7);

        var feb = await Report(w, $"trial-balance?periodId={february}");
        Assert.Equal((100m, 25m, 0m, 125m), Amounts(Row(feb, "1000")));
        Assert.Equal((-100m, 0m, 25m, -125m), Amounts(Row(feb, "4000")));
        Assert.Equal(0m, Money(feb, "unclosedEarnings"));

        var jan = await Report(w, $"trial-balance?periodId={next}");
        Assert.Equal((125m, 7m, 0m, 132m), Amounts(Row(jan, "1000")));
        Assert.Equal((0m, 0m, 7m, -7m), Amounts(Row(jan, "4000")));
        Assert.Equal(-125m, Money(jan, "unclosedEarnings"));
        Assert.Equal((0m, 7m, 7m, 0m), Amounts(jan.GetProperty("totals")));
    }

    [SkippableFact(DisplayName = "T3 a report run again at its as-of sequence gives identical numbers, whatever was posted since")]
    public async Task Reproducible()
    {
        Need();
        await using var w = await Setup();
        await Posted(w, "2026-01-10", 100);
        var tbUrl = $"trial-balance?periodId={w.X.Period}";
        var glUrl = $"general-ledger?accountId={w.X.Cash}&from=2026-01-01&to=2026-01-31";
        var tb = await Report(w, tbUrl);
        var asOf = tb.GetProperty("asOf").GetInt64();
        var gl = await Report(w, glUrl);

        await Posted(w, "2026-01-02", 50);   // back-dated
        Assert.Equal(tb.GetRawText(), (await Report(w, $"{tbUrl}&asOf={asOf}")).GetRawText());
        Assert.Equal(gl.GetRawText(), (await Report(w, $"{glUrl}&asOf={asOf}")).GetRawText());
        Assert.Equal(150m, Money(Row(await Report(w, tbUrl), "1000"), "closingBalance"));
        Assert.Equal(0, (await Report(w, $"{tbUrl}&asOf=0")).GetProperty("rows").GetArrayLength());
        foreach (var bad in new[] { "-1", "3", "abc" })
            Assert.Equal(HttpStatusCode.BadRequest, await StatusOf(w, $"{tbUrl}&asOf={bad}"));
    }

    [SkippableFact(DisplayName = "T4 the general ledger is paged with a running balance; bad ranges and unknown accounts are refused")]
    public async Task Ledger()
    {
        Need();
        await using var w = await Setup();
        await Period(w, 2027, "2026-02-01", "2026-02-28");
        await Posted(w, "2026-01-01", 1);
        await Posted(w, "2026-01-02", 2);
        await Posted(w, "2026-01-31", 4);
        await w.Draft();

        var url = $"general-ledger?accountId={w.X.Cash}&from=2026-01-02&to=2026-01-31&pageSize=1";
        var first = await Report(w, url);
        var second = await Report(w, url + "&page=2");
        Assert.Equal(2, first.GetProperty("total").GetInt64());
        Assert.Equal((1m, 6m, 0m, 7m), Amounts(first));
        Assert.Equal(3m, Money(first.GetProperty("rows")[0], "balance"));
        Assert.Equal(7m, Money(second.GetProperty("rows")[0], "balance"));
        Assert.Equal(0, (await Report(w, url + "&page=3")).GetProperty("rows").GetArrayLength());

        var all = $"general-ledger?accountId={w.X.Cash}";
        foreach (var bad in new[] { "&from=2026-01-02&to=2026-01-01", "&from=2026-01-01", "&to=2026-01-31",
                     "&from=2026-01-01&to=2026-01-31&page=0", "&from=2026-01-01&to=2026-01-31&pageSize=0", "&from=2026-01-01&to=2026-01-31&pageSize=501" })
            Assert.Equal(HttpStatusCode.BadRequest, await StatusOf(w, all + bad));
        Assert.Equal(HttpStatusCode.OK, await StatusOf(w, all + "&from=2026-01-01&to=2026-02-28&pageSize=500"));
        // income and expense restart each fiscal year, so a running balance cannot cross one
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOf(w, $"general-ledger?accountId={w.X.Revenue}&from=2026-01-01&to=2026-02-28"));
        var restarted = await Report(w, $"general-ledger?accountId={w.X.Revenue}&from=2026-02-01&to=2026-02-28");
        Assert.Equal(0m, Money(restarted, "openingBalance"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOf(w, $"general-ledger?accountId={Guid.NewGuid()}&from=2026-01-01&to=2026-01-31"));
    }

    [SkippableFact(DisplayName = "T5 drill down from the trial balance to the account, the journal and its source and references")]
    public async Task DrillDown()
    {
        Need();
        await using var w = await Setup();
        var created = await w.Send(HttpMethod.Post, w.Root + "/journals", w.Preparer,
            w.Body(sourceId: "E-5", references: [new { system = "hris", id = "P-5", label = "Payroll 5" }]));
        await w.Post(created.Id);

        var tb = await Report(w, $"trial-balance?periodId={w.X.Period}");
        var account = Row(tb, "1000").GetProperty("accountId").GetGuid();
        var gl = await Report(w, $"general-ledger?accountId={account}&from={tb.GetProperty("from").GetString()}&to={tb.GetProperty("to").GetString()}&asOf={tb.GetProperty("asOf")}");
        var line = gl.GetProperty("rows")[0];
        var journal = (await w.Get(line.GetProperty("journalId").GetGuid())).Body;
        Assert.Equal(line.GetProperty("journalNumber").GetInt64(), journal.GetProperty("journalNumber").GetInt64());
        Assert.Equal("E-5", journal.GetProperty("sourceId").GetString());
        Assert.Equal("Payroll 5", journal.GetProperty("references")[0].GetProperty("label").GetString());
    }

    [SkippableFact(DisplayName = "T6 changes since the last close list only what was posted after it")]
    public async Task ChangesSinceClose()
    {
        Need();
        await using var w = await Setup();
        await Period(w, 2026, "2026-02-01", "2026-02-28");
        await Posted(w, "2026-01-10", 10);
        var none = await Report(w, "changes-since-close");
        Assert.Equal(JsonValueKind.Null, none.GetProperty("lastClose").ValueKind);
        Assert.Equal(0, none.GetProperty("journals").GetArrayLength());

        await w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver);
        var later = await Posted(w, "2026-02-03", 20);
        var changes = await Report(w, "changes-since-close");
        Assert.Equal(1, changes.GetProperty("lastClose").GetProperty("asOf").GetInt64());
        Assert.Equal(w.X.Period, changes.GetProperty("lastClose").GetProperty("periodId").GetGuid());
        Assert.Equal(1, changes.GetProperty("total").GetInt64());
        var row = changes.GetProperty("journals")[0];
        Assert.Equal((later, 20m), (row.GetProperty("journalId").GetGuid(), Money(row, "amount")));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOf(w, "changes-since-close?pageSize=0"));
    }

    [SkippableFact(DisplayName = "T13 only the administrator with a recent second factor exports the audit trail")]
    public async Task AuditTrailAccess()
    {
        Need();
        await using var w = await Setup();
        var viewer = "s5av-" + Guid.NewGuid();
        var id = await Sql<Guid>("INSERT INTO iam.app_user(issuer, subject) VALUES (@i,@s) RETURNING id", ("i", AuthTests.Issuer), ("s", viewer));
        await Exec("INSERT INTO iam.membership(user_id, legal_entity_id, role) VALUES (@u,@e,'viewer')", ("u", id), ("e", w.X.Entity));
        var admin = "s5aa-" + Guid.NewGuid();
        await Ledg.Migrations.Provisioning.CreateAdminAsync(_pg.OwnerConn, AuthTests.Issuer, admin, null);

        foreach (var format in new[] { "csv", "xlsx", "html", "pdf" })
        {
            var path = "books/audit-trail?from=2000-01-01&to=2999-12-31&format=" + format;
            foreach (var token in new[] { AuthTests.Token(viewer), w.Preparer, w.Approver, w.Both, AuthTests.Token(admin, mfa: false) })
                Assert.Equal(HttpStatusCode.Forbidden, (await Download(w, path, token)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Download(w, path, "not-a-token")).Status);
            Assert.Equal(HttpStatusCode.OK, (await Download(w, path, AuthTests.Token(admin))).Status);
        }
    }

    [SkippableFact(DisplayName = "T16 every report downloads as an Excel workbook")]
    public async Task Workbooks()
    {
        Need();
        await using var w = await Setup();
        await Posted(w, "2026-01-10", 10);
        foreach (var path in Books(w))
        {
            var r = await Download(w, path + "&format=xlsx");
            Assert.True(r.Status == HttpStatusCode.OK, path);
            Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", r.Type);
        }
    }

    [SkippableFact(DisplayName = "T15 changes since close at an older as-of use the close that existed then")]
    public async Task ChangesAtOlderAsOf()
    {
        Need();
        await using var w = await Setup();
        var february = await Period(w, 2026, "2026-02-01", "2026-02-28");
        await Posted(w, "2026-01-10", 10);
        await w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver);   // at 1
        await Posted(w, "2026-02-03", 20);                                                   // 2
        await Posted(w, "2026-02-04", 30);                                                   // 3
        await w.Send(HttpMethod.Post, $"{w.Root}/periods/{february}/close", w.Approver);     // at 3
        var then = await Report(w, "changes-since-close?asOf=2");
        Assert.Equal(1, then.GetProperty("lastClose").GetProperty("asOf").GetInt64());
        Assert.Equal(1, then.GetProperty("total").GetInt64());
    }

    [SkippableFact(DisplayName = "T16 PDF export copes with long text beyond the basic plane, and with several at once")]
    public async Task PdfHardText()
    {
        Need();
        await using var w = await Setup();
        await Posted(w, "2026-01-10", 100, description: "x" + string.Concat(Enumerable.Repeat("\U00020000", 400)));
        var all = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Download(w, Books(w)[i % 4] + "&format=pdf")));
        Assert.All(all, r => Assert.True(r.Status == HttpStatusCode.OK, Encoding.UTF8.GetString(r.Bytes.Take(2000).ToArray())));
    }

    [SkippableFact(DisplayName = "T11 changes since a close can be run again after a later close")]
    public async Task ChangesRerun()
    {
        Need();
        await using var w = await Setup();
        var february = await Period(w, 2026, "2026-02-01", "2026-02-28");
        await Posted(w, "2026-01-10", 10);
        await w.Send(HttpMethod.Post, $"{w.Root}/periods/{w.X.Period}/close", w.Approver);
        await Posted(w, "2026-02-03", 20);
        var before = await Report(w, "changes-since-close");
        var closeId = before.GetProperty("lastClose").GetProperty("id").GetInt64();
        var asOf = before.GetProperty("asOf").GetInt64();

        await w.Send(HttpMethod.Post, $"{w.Root}/periods/{february}/close", w.Approver);
        Assert.Equal(before.GetRawText(), (await Report(w, $"changes-since-close?asOf={asOf}&closeId={closeId}")).GetRawText());
        Assert.Equal(0, (await Report(w, "changes-since-close")).GetProperty("total").GetInt64());
        Assert.Equal(HttpStatusCode.NotFound, await StatusOf(w, "changes-since-close?closeId=999999"));
    }

    [SkippableFact(DisplayName = "T12 income and expense are not reported for dates after the last fiscal year")]
    public async Task PastLastFiscalYear()
    {
        Need();
        await using var w = await Setup();
        await Posted(w, "2026-01-10", 10);
        const string range = "&from=2030-01-01&to=2030-01-31";
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOf(w, $"general-ledger?accountId={w.X.Revenue}{range}"));
        Assert.Equal(HttpStatusCode.BadRequest, (await Download(w, "books/general-ledger?format=csv" + range)).Status);
        Assert.Equal(10m, Money(await Report(w, $"general-ledger?accountId={w.X.Cash}{range}"), "openingBalance"));
    }

    private static async Task<(HttpStatusCode Status, string? Type, byte[] Bytes)> Download(World w, string path, string? token = null)
    {
        using var client = w.App.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", "Bearer " + (token ?? (path.StartsWith("books/audit-trail") ? w.Admin : w.Approver)));
        var r = await client.GetAsync(w.Root + "/reports/" + path);
        return (r.StatusCode, r.Content.Headers.ContentType?.MediaType, await r.Content.ReadAsByteArrayAsync());
    }

    private static string[] Books(World w) =>
    [
        $"trial-balance/export?periodId={w.X.Period}",
        "books/general-journal?from=2026-01-01&to=2026-01-31",
        "books/general-ledger?from=2026-01-01&to=2026-01-31",
        "books/audit-trail?from=2000-01-01&to=2999-12-31",
    ];

    private static string Unstamped(string csv) => string.Join('\n', csv.Split('\n').Where(l => !l.StartsWith("Generated")));

    [SkippableFact(DisplayName = "T14 every export carries the header and book columns of RMC 5-2021 Annex B")]
    public async Task BirHeader()
    {
        Need();
        await using var w = await Setup();
        await Posted(w, "2026-01-10", 100);
        var tb = await Csv(w, Books(w)[0]);
        Assert.Contains("Registered address,(not set)", tb);
        Assert.Contains("TIN,(not set)", tb);

        var settings = w.Root + "/settings";
        foreach (var bad in new object[] { new { tin = "123456789" }, new { tin = "123-456-789-000" , registeredAddress = " " } })
            Assert.NotEqual(HttpStatusCode.OK, (await w.Send(HttpMethod.Put, settings, w.Admin, bad)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Put, settings, w.Approver, new { registeredAddress = "x" })).Status);
        var set = await w.Send(HttpMethod.Put, settings, w.Admin, new { registeredAddress = "1 Rizal St, Manila", tin = "123-456-789-00000" });
        Assert.True(set.Status == HttpStatusCode.OK, set.Text);
        async Task Tax(string value) => Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, w.Root + "/profile/entries", w.Admin,
            new { setting = "business_tax", effectiveFrom = "2026-01-01", value })).Status);
        await Tax("vat");

        foreach (var path in Books(w))
        {
            var book = await Csv(w, path);
            Assert.Contains("Registered name,", book);
            Assert.Contains("Registered address,\"1 Rizal St, Manila\"", book);
            Assert.Contains("VAT REG TIN,123-456-789-00000", book);
            Assert.Contains("Software,Ledg.io ", book);
            Assert.Matches(@"Generated by,\S+", book);
            Assert.Matches(@"Generated at,\d{4}-\d\d-\d\d \d\d:\d\d:\d\d \+08:00", book);
        }
        Assert.Contains("Date,Reference,Account Code,Account Title,Brief Description/Explanation,Debit,Credit", await Csv(w, Books(w)[1]));
        var ledger = await Csv(w, Books(w)[2]);
        Assert.Contains("Account Code,Account Title,Date,Reference,Brief Description/Explanation,Debit,Credit,Balance", ledger);
        Assert.Contains(",Total,100.00,100.00,", ledger);

        await Tax("percentage");
        Assert.Contains("NON-VAT REG TIN,123-456-789-00000", await Csv(w, Books(w)[0]));
    }

    private static async Task<string> Csv(World w, string path)
    {
        var r = await Download(w, path + "&format=csv");
        Assert.True(r.Status == HttpStatusCode.OK, Encoding.UTF8.GetString(r.Bytes));
        Assert.Equal("text/csv", r.Type);
        return Encoding.UTF8.GetString(r.Bytes);
    }

    [SkippableFact(DisplayName = "T7 the books export as CSV with posted entries only and no live formulas")]
    public async Task CsvExports()
    {
        Need();
        await using var w = await Setup();
        await using var other = await Setup();
        var theirs = await other.Draft();
        await Posted(w, "2026-01-10", 100, description: "=HYPERLINK(\"x\"), \"quoted\"");
        await Posted(w, "2026-01-11", 5, debit: w.X.Revenue, credit: w.X.Cash, description: "@cmd");
        var draft = await w.Draft(debit: 777, credit: 777);

        var books = new List<string>();
        foreach (var path in Books(w)) books.Add(await Csv(w, path));
        var (tb, journal, ledger, audit) = (books[0], books[1], books[2], books[3]);

        Assert.Contains("As of sequence,2", tb);
        Assert.Contains("-95", tb);                       // a negative number stays a number
        Assert.DoesNotContain("'-95", tb);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\"), \"\"quoted\"\"\"", journal);
        Assert.Contains("'@cmd", ledger);
        Assert.DoesNotContain("777", journal + ledger + tb);
        Assert.Contains("post", audit);
        Assert.Contains(draft.ToString(), audit);         // the audit trail does show draft activity
        Assert.DoesNotContain(theirs.ToString(), audit);
        Assert.DoesNotContain(other.X.Entity.ToString(), audit);
        Assert.Equal(Unstamped(journal), Unstamped(await Csv(w, Books(w)[1] + "&asOf=2")));   // same numbers
    }

    [SkippableFact(DisplayName = "T8 the books export as a printable web page and as PDF; other formats are refused")]
    public async Task PrintableExports()
    {
        Need();
        await using var w = await Setup();
        await Posted(w, "2026-01-10", 100, description: "<script>alert(1)</script> Peña ₱");

        foreach (var path in Books(w))
        {
            var html = await Download(w, path + "&format=html");
            Assert.Equal((HttpStatusCode.OK, "text/html"), (html.Status, html.Type));
            Assert.DoesNotContain("<script>", Encoding.UTF8.GetString(html.Bytes));

            var pdf = await Download(w, path + "&format=pdf");
            Assert.True(pdf.Status == HttpStatusCode.OK, Encoding.UTF8.GetString(pdf.Bytes));
            Assert.Equal("application/pdf", pdf.Type);
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf.Bytes, 0, 5));

            foreach (var format in new[] { "&format=xml", "" })
                Assert.Equal(HttpStatusCode.BadRequest, (await Download(w, path + format)).Status);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Download(w, "books/general-journal?from=2026-02-01&to=2026-01-01&format=csv")).Status);
    }

    [SkippableFact(DisplayName = "T9 an export over the row limit is refused, not cut short")]
    public async Task ExportLimit()
    {
        Need();
        await using var w = await Setup();
        await Posted(w, "2026-01-10", 1);
        await Posted(w, "2026-01-11", 1);
        await using var app = _auth.App().WithWebHostBuilder(b => b.UseSetting("LEDG_EXPORT_MAX_ROWS", "4"));
        var limited = new World { App = app, X = w.X, Preparer = w.Preparer, Approver = w.Approver, Both = w.Both, Admin = w.Admin };
        var url = "books/general-journal?from=2026-01-01&to=2026-01-31&format=csv";
        Assert.Equal(HttpStatusCode.OK, (await Download(limited, url)).Status);       // 4 lines
        await Posted(w, "2026-01-12", 1);
        var over = await Download(limited, url);                                       // 6 lines
        Assert.Equal(HttpStatusCode.BadRequest, over.Status);
        Assert.Contains("export_too_large", Encoding.UTF8.GetString(over.Bytes));
    }

    [SkippableFact(DisplayName = "T10 every report needs a sign-in and membership of that entity")]
    public async Task ReportAccess()
    {
        Need();
        await using var w = await Setup();
        await using var other = await Setup();
        await Posted(w, "2026-01-10", 1);
        var viewerSub = "s5v-" + Guid.NewGuid();
        var viewer = await Sql<Guid>("INSERT INTO iam.app_user(issuer, subject) VALUES (@i,@s) RETURNING id", ("i", AuthTests.Issuer), ("s", viewerSub));
        await Exec("INSERT INTO iam.membership(user_id, legal_entity_id, role) VALUES (@u,@e,'viewer')", ("u", viewer), ("e", w.X.Entity));
        var goneSub = "s5g-" + Guid.NewGuid();
        await Exec("INSERT INTO iam.app_user(issuer, subject, is_disabled) VALUES (@i,@s,true)", ("i", AuthTests.Issuer), ("s", goneSub));

        var paths = Books(w).Where(p => !p.StartsWith("books/audit-trail")).Select(p => p + "&format=csv")
            .Append($"trial-balance?periodId={w.X.Period}")
            .Append($"general-ledger?accountId={w.X.Cash}&from=2026-01-01&to=2026-01-31")
            .Append("changes-since-close").ToArray();
        foreach (var path in paths)
        {
            var url = w.Root + "/reports/" + path;
            using (var anonymous = w.App.CreateClient())
                Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Download(w, path, "not-a-token")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Download(w, path, AuthTests.Token(goneSub))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Download(w, path, other.Approver)).Status);
            foreach (var token in new[] { AuthTests.Token(viewerSub), w.Preparer, w.Approver, w.Admin, AuthTests.Token(viewerSub, mfa: false) })
                Assert.Equal(HttpStatusCode.OK, (await Download(w, path, token)).Status);
        }

        // another entity's identifiers under this entity's path
        Assert.Equal(HttpStatusCode.NotFound, await StatusOf(w, $"trial-balance?periodId={other.X.Period}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOf(w, $"trial-balance/export?periodId={other.X.Period}&format=csv"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOf(w, $"general-ledger?accountId={other.X.Cash}&from=2026-01-01&to=2026-01-31"));
    }
}

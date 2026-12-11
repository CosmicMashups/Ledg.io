using System.Net;
using System.Text.Json;
using Ledg.Migrations;
using Npgsql;
using Xunit;

namespace Ledg.Api.Tests;

/// Company profile, stage 1. Plan: docs/superpowers/plans/2026-12-11-company-profile-stage1.md.
public partial class PostingTests
{
    private static async Task<Guid> Enter(World w, string setting, string from, string value)
    {
        var r = await w.Send(HttpMethod.Post, w.Root + "/profile/entries", w.Admin, new { setting, effectiveFrom = from, value });
        Assert.True(r.Status == HttpStatusCode.OK, r.Text);
        return r.Id;
    }

    private static async Task<JsonElement> ProfileOn(World w, string on)
    {
        var r = await w.Send(HttpMethod.Get, w.Root + "/profile?on=" + on, w.Approver);
        Assert.True(r.Status == HttpStatusCode.OK, r.Text);
        return r.Body;
    }

    private static async Task<string?> InForce(World w, string setting, string on)
        => (await ProfileOn(w, on)).GetProperty("entries").EnumerateArray()
            .Where(e => e.GetProperty("setting").GetString() == setting && e.GetProperty("inForce").GetBoolean())
            .Select(e => e.GetProperty("value").GetString()).SingleOrDefault();

    private static Task<Reply> Withdraw(World w, string kind, Guid id, string reason = "entered wrongly")
        => w.Send(HttpMethod.Post, $"{w.Root}/profile/{kind}/{id}/withdraw", w.Admin, new { reason });

    [SkippableFact(DisplayName = "CP1 the value in force is the latest effective on or before the date; the later save wins a tie")]
    public async Task ProfileByDate()
    {
        Need();
        await using var w = await Setup();
        await Enter(w, "business_tax", "2026-01-01", "percentage");
        await Enter(w, "business_tax", "2026-07-01", "neither");
        await Enter(w, "business_tax", "2026-07-01", "vat");
        Assert.Null(await InForce(w, "business_tax", "2025-12-31"));
        Assert.Equal("percentage", await InForce(w, "business_tax", "2026-06-30"));
        Assert.Equal("vat", await InForce(w, "business_tax", "2026-07-01"));
    }

    [SkippableFact(DisplayName = "CP2 a wrong date is withdrawn once, stays in history, and leaves later entries alone")]
    public async Task ProfileWithdraw()
    {
        Need();
        await using var w = await Setup();
        await Enter(w, "books", "2026-01-01", "manual");
        var wrong = await Enter(w, "books", "2026-07-01", "loose_leaf");
        await Enter(w, "books", "2027-01-01", "computerized");
        Assert.Equal(HttpStatusCode.BadRequest, (await Withdraw(w, "entries", wrong, " ")).Status);
        Assert.Equal(HttpStatusCode.OK, (await Withdraw(w, "entries", wrong)).Status);
        Assert.Equal("manual", await InForce(w, "books", "2026-08-01"));
        Assert.Equal("computerized", await InForce(w, "books", "2027-01-01"));
        Assert.Equal(3, (await ProfileOn(w, "2027-01-01")).GetProperty("entries").GetArrayLength());
        Assert.Equal(HttpStatusCode.Conflict, (await Withdraw(w, "entries", wrong)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Withdraw(w, "entries", Guid.NewGuid())).Status);
        Assert.Equal(4, await Sql<long>("SELECT count(*) FROM gl.audit_event WHERE action LIKE 'profile_entry_%' AND detail->>'legal_entity_id' = @e", ("e", w.X.Entity.ToString())));
        await Assert.ThrowsAsync<PostgresException>(() => Exec("UPDATE gl.profile_entry SET value = 'x' WHERE legal_entity_id = @e", ("e", w.X.Entity)));
        await Assert.ThrowsAsync<PostgresException>(() => Exec("DELETE FROM gl.profile_entry WHERE legal_entity_id = @e", ("e", w.X.Entity)));
    }

    [SkippableFact(DisplayName = "CP3 bad settings, values, dates and amounts are refused and nothing is written")]
    public async Task ProfileRefusals()
    {
        Need();
        await using var w = await Setup();
        foreach (var body in new object[]
        {
            new { setting = "nonsense", effectiveFrom = "2026-01-01", value = "yes" },
            new { setting = "listed", effectiveFrom = "2026-01-01", value = "maybe" },
            new { setting = "industry", effectiveFrom = "2026-01-01", value = "  " },
            new { setting = "industry", effectiveFrom = "2026-01-01", value = new string('x', 201) },
            new { setting = "employee_count", effectiveFrom = "2026-01-01", value = "-3" },
            new { setting = "listed", effectiveFrom = "1800-01-01", value = "yes" },
            new { setting = "listed", value = "yes" },
        })
        {
            var r = await w.Send(HttpMethod.Post, w.Root + "/profile/entries", w.Admin, body);
            Assert.True(r.Status == HttpStatusCode.BadRequest, r.Text);
        }
        foreach (var body in new object[]
        {
            new { fiscalYear = 2026, isFinal = true },
            new { fiscalYear = 2026, totalAssets = -1, isFinal = true },
            new { fiscalYear = 2026, totalAssets = 1.005, isFinal = true },
            new { fiscalYear = 2026, grossSales = 1000000000000000m, isFinal = true },
            new { fiscalYear = 26, totalAssets = 1, isFinal = true },
            new { fiscalYear = 2026, totalAssets = 1 },
        })
        {
            var r = await w.Send(HttpMethod.Post, w.Root + "/profile/figures", w.Admin, body);
            Assert.True(r.Status == HttpStatusCode.BadRequest, r.Text);
        }
        Assert.Equal(0, await Sql<long>("SELECT (SELECT count(*) FROM gl.profile_entry WHERE legal_entity_id = @e) + (SELECT count(*) FROM gl.yearly_figures WHERE legal_entity_id = @e)", ("e", w.X.Entity)));
    }

    [SkippableFact(DisplayName = "CP4 only an administrator writes; members read; outsiders do neither")]
    public async Task ProfileAccess()
    {
        Need();
        await using var w = await Setup();
        await using var other = await Setup();
        var body = new { setting = "listed", effectiveFrom = "2026-01-01", value = "yes" };
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, w.Root + "/profile/entries", w.Approver, body)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Get, w.Root + "/profile", other.Approver)).Status);
        // an entry of one company cannot be withdrawn through another
        var mine = await Enter(w, "listed", "2026-01-01", "yes");
        Assert.Equal(HttpStatusCode.NotFound, (await Withdraw(other, "entries", mine)).Status);
    }

    [SkippableFact(DisplayName = "CP5 the same request sent twice makes one entry")]
    public async Task ProfileRetry()
    {
        Need();
        await using var w = await Setup();
        var body = new { setting = "listed", effectiveFrom = "2026-01-01", value = "no" };
        var key = Guid.NewGuid().ToString();
        var first = await w.Send(HttpMethod.Post, w.Root + "/profile/entries", w.Admin, body, key);
        var second = await w.Send(HttpMethod.Post, w.Root + "/profile/entries", w.Admin, body, key);
        Assert.Equal(first.Id, second.Id);
        Assert.Single((await ProfileOn(w, "2026-01-01")).GetProperty("entries").EnumerateArray());
    }

    [SkippableFact(DisplayName = "CP6 yearly figures: the latest saved for a year is in force; sales above the threshold warn a non-VAT company")]
    public async Task ProfileFigures()
    {
        Need();
        await using var w = await Setup();
        async Task<Guid> Figures(decimal sales)
        {
            var r = await w.Send(HttpMethod.Post, w.Root + "/profile/figures", w.Admin,
                new { fiscalYear = 2025, grossSales = sales, netTaxableIncome = -5m, isFinal = true });
            Assert.True(r.Status == HttpStatusCode.OK, r.Text);
            return r.Id;
        }
        async Task<int> Warnings() => (await ProfileOn(w, "2026-01-01")).GetProperty("warnings").GetArrayLength();
        await Figures(3_000_000m);
        Assert.Equal(0, await Warnings());
        var higher = await Figures(3_000_000.01m);
        Assert.Equal(1, await Warnings());
        await Enter(w, "business_tax", "2026-01-01", "vat");
        Assert.Equal(0, await Warnings());
        await Withdraw(w, "figures", higher);
        var current = (await ProfileOn(w, "2026-01-01")).GetProperty("figures").EnumerateArray().Single(f => f.GetProperty("inForce").GetBoolean());
        Assert.Equal(3_000_000m, current.GetProperty("grossSales").GetDecimal());
    }

    [SkippableFact(DisplayName = "CP7 locations and company dates are saved, changed and checked")]
    public async Task ProfilePlaces()
    {
        Need();
        await using var w = await Setup();
        var made = await w.Send(HttpMethod.Post, w.Root + "/profile/locations", w.Admin, new { name = "Head office", city = "Pasig", isHeadOffice = true });
        Assert.True(made.Status == HttpStatusCode.OK, made.Text);
        var url = $"{w.Root}/profile/locations/{made.Id}";
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, url, w.Admin, new { name = "Head office", city = "Pasig", openedOn = "2026-02-01", closedOn = "2026-01-01" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Put, url, w.Admin, new { name = "Main", city = "Makati", openedOn = "2020-01-01" })).Status);
        var dates = w.Root + "/profile/dates";
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, dates, w.Admin, new { registeredOn = "2026-01-01", closedOn = "2025-01-01" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Put, dates, w.Admin, new { registeredOn = "2020-01-05" })).Status);
        var profile = await ProfileOn(w, "2026-01-01");
        Assert.Equal("2020-01-05", profile.GetProperty("registeredOn").GetString());
        Assert.Equal("Makati", profile.GetProperty("locations")[0].GetProperty("city").GetString());
    }

    [SkippableFact(DisplayName = "CP8 a report shows the VAT status in force at its end date")]
    public async Task ProfileReportHeader()
    {
        Need();
        await using var w = await Setup();
        await Posted(w, "2026-01-10", 100);
        await w.Send(HttpMethod.Put, w.Root + "/settings", w.Admin, new { tin = "123-456-789-00000" });
        await Enter(w, "business_tax", "2026-02-01", "vat");
        Assert.Contains("TIN,123-456-789-00000", await Csv(w, Books(w)[0]));
        Assert.DoesNotContain("VAT REG TIN", await Csv(w, Books(w)[0]));
        await Enter(w, "business_tax", "2025-01-01", "non_vat");
        Assert.Contains("NON-VAT REG TIN", await Csv(w, Books(w)[0]));
    }

    [SkippableFact(DisplayName = "CP9 upgrading carries the VAT setting into the profile")]
    public async Task ProfileMigration()
    {
        Need();
        var name = "ledg_poc_" + Guid.NewGuid().ToString("N")[..10];
        await using var admin = new NpgsqlConnection(Ledg.Db.Tests.PgFixture.AdminConn);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin)) await create.ExecuteNonQueryAsync();
        var cs = new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Database = name, Password = new NpgsqlConnectionStringBuilder(Ledg.Db.Tests.PgFixture.AdminConn!).Password, Pooling = false }.ConnectionString;
        await MigrationRunner.ApplyAsync(cs, upTo: "0018_job_runs");
        await using var db = new NpgsqlConnection(cs);
        await db.OpenAsync();
        await using (var seed = new NpgsqlCommand("INSERT INTO gl.legal_entity (name, functional_currency, vat_registered) VALUES ('a','PHP',true), ('b','PHP',false), ('c','PHP',NULL)", db))
            await seed.ExecuteNonQueryAsync();
        await MigrationRunner.ApplyAsync(cs);
        await using var read = new NpgsqlCommand("SELECT string_agg(e.name || '=' || coalesce(p.value, '-'), ',' ORDER BY e.name) FROM gl.legal_entity e LEFT JOIN gl.profile_entry p ON p.legal_entity_id = e.id", db);
        Assert.Equal("a=vat,b=non_vat,c=-", await read.ExecuteScalarAsync());
    }
}

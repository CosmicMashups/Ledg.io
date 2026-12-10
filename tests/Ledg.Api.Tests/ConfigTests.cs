using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ledg.Db.Tests;
using Ledg.Migrations;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;

namespace Ledg.Api.Tests;

/// S3. Test ids follow docs/delivery/S3_RULE_MATRIX.md.
[Collection("api")]
public class ConfigTests
{
    private readonly PgFixture _pg;
    private readonly AuthTests _auth;
    public ConfigTests(PgFixture pg) { _pg = pg; _auth = new AuthTests(pg); }
    private void Need() => Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");

    private sealed record Reply(HttpStatusCode Status, JsonElement Body);

    private static async Task<Reply> Send(WebApplicationFactory<Program> app, HttpMethod method, string url, string token, object? json = null, string? csv = null)
    {
        using var client = app.CreateClient();
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Headers.Add("Authorization", "Bearer " + token);
        if (json is not null) request.Content = JsonContent.Create(json);
        if (csv is not null) request.Content = new StringContent(csv, Encoding.UTF8, "text/csv");
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return new Reply(response.StatusCode, text.StartsWith('{') || text.StartsWith('[') ? JsonDocument.Parse(text).RootElement.Clone() : default);
    }

    private async Task<(string Token, Guid Id)> Admin()
    {
        var sub = "admin-" + Guid.NewGuid();
        var id = await Provisioning.CreateAdminAsync(_pg.OwnerConn, AuthTests.Issuer, sub, null);
        return (AuthTests.Token(sub), id);
    }

    private static async Task<Guid> Entity(WebApplicationFactory<Program> app, string admin, string name = "Acme")
    {
        var r = await Send(app, HttpMethod.Post, "/api/entities", admin, new { legalName = name, functionalCurrency = "PHP" });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        return r.Body.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> Account(WebApplicationFactory<Program> app, string admin, Guid entity, string code, string type, Guid? parent = null)
    {
        var r = await Send(app, HttpMethod.Post, $"/api/entities/{entity}/accounts", admin, new { code, name = code, accountType = type, parentId = parent });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        return r.Body.GetProperty("id").GetGuid();
    }

    private async Task<Guid> Draft(Guid entity, Guid debit, Guid credit)
    {
        await using var o = await _pg.Owner();
        var ledger = await _pg.Scalar<Guid>(o, "SELECT id FROM gl.ledger WHERE legal_entity_id=@e AND is_leading", ("e", entity));
        var period = await _pg.Scalar<Guid>(o, "SELECT id FROM gl.accounting_period WHERE ledger_id=@l AND DATE '2026-01-15' BETWEEN start_date AND end_date", ("l", ledger));
        return await _pg.Draft(new PgFixture.Ctx(entity, ledger, period, debit, credit), 10, 10);
    }

    [SkippableFact(DisplayName = "C1 an administrator can set up a usable entity and an approver can post in it")]
    public async Task EndToEnd()
    {
        Need();
        await using var app = _auth.App();
        var (admin, _) = await Admin();
        var entity = await Entity(app, admin);
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Post, $"/api/entities/{entity}/fiscal-years", admin, new { fiscalYear = 2026, startDate = "2026-01-01" })).Status);
        var cash = await Account(app, admin, entity, "1000", "asset");
        var revenue = await Account(app, admin, entity, "4000", "revenue");
        var subject = "approver-" + Guid.NewGuid();
        var user = await Send(app, HttpMethod.Post, "/api/users", admin, new { subject, email = "a@example.test" });
        Assert.Equal(HttpStatusCode.OK, user.Status);
        var userId = user.Body.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Put, $"/api/entities/{entity}/members/{userId}/approver", admin)).Status);

        var journal = await Draft(entity, cash, revenue);
        var approver = AuthTests.Token(subject);
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Post, $"/api/entities/{entity}/journals/{journal}/post", approver)).Status);
        Assert.Equal(12, (await Send(app, HttpMethod.Get, $"/api/entities/{entity}/periods", approver)).Body.GetArrayLength());
        Assert.Equal(2, (await Send(app, HttpMethod.Get, $"/api/entities/{entity}/accounts", approver)).Body.GetArrayLength());
        Assert.Contains((await Send(app, HttpMethod.Get, "/api/entities", approver)).Body.EnumerateArray(), e => e.GetProperty("id").GetGuid() == entity);

        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Delete, $"/api/entities/{entity}/members/{userId}/approver", admin)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(app, HttpMethod.Get, $"/api/entities/{entity}/accounts", approver)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Put, $"/api/users/{userId}/disabled", admin, new { disabled = true })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(app, HttpMethod.Get, "/api/me", approver)).Status);
    }

    [SkippableFact(DisplayName = "C2 configuration needs an administrator with recent MFA")]
    public async Task OnlyAdmin()
    {
        Need();
        await using var app = _auth.App();
        var (admin, adminId) = await Admin();
        var entity = await Entity(app, admin);
        var subject = "appr-" + Guid.NewGuid();
        var userId = (await Send(app, HttpMethod.Post, "/api/users", admin, new { subject })).Body.GetProperty("id").GetGuid();
        await Send(app, HttpMethod.Put, $"/api/entities/{entity}/members/{userId}/approver", admin);
        await using var o = await _pg.Owner();
        var adminSub = await _pg.Scalar<string>(o, "SELECT subject FROM iam.app_user WHERE id=@i", ("i", adminId));

        foreach (var token in new[] { AuthTests.Token(subject), AuthTests.Token(adminSub, mfa: false) })
        {
            var calls = new (HttpMethod, string, object?)[]
            {
                (HttpMethod.Post, "/api/entities", new { legalName = "X", functionalCurrency = "PHP" }),
                (HttpMethod.Post, $"/api/entities/{entity}/accounts", new { code = "1", name = "1", accountType = "asset" }),
                (HttpMethod.Post, $"/api/entities/{entity}/fiscal-years", new { fiscalYear = 2026, startDate = "2026-01-01" }),
                (HttpMethod.Post, "/api/users", new { subject = "z" }),
                (HttpMethod.Put, $"/api/entities/{entity}/members/{userId}/viewer", null),
                (HttpMethod.Put, $"/api/users/{userId}/disabled", new { disabled = true }),
            };
            foreach (var (method, url, body) in calls)
                Assert.Equal(HttpStatusCode.Forbidden, (await Send(app, method, url, token, body)).Status);
        }
    }

    [SkippableFact(DisplayName = "C3 account type, code and hierarchy rules")]
    public async Task AccountRules()
    {
        Need();
        await using var app = _auth.App();
        var (admin, _) = await Admin();
        var entity = await Entity(app, admin); var other = await Entity(app, admin, "Other");
        var url = $"/api/entities/{entity}/accounts";
        var parent = await Account(app, admin, entity, "A", "asset");
        var child = await Account(app, admin, entity, "A1", "asset", parent);
        var foreign = await Account(app, admin, other, "A", "asset");
        async Task<HttpStatusCode> Create(object body) => (await Send(app, HttpMethod.Post, url, admin, body)).Status;

        Assert.Equal(HttpStatusCode.Conflict, await Create(new { code = "a", name = "dup", accountType = "asset" }));
        Assert.Equal(HttpStatusCode.Conflict, await Create(new { code = "  ", name = "blank", accountType = "asset" }));
        Assert.Equal(HttpStatusCode.Conflict, await Create(new { code = "B", name = "B", accountType = "bogus" }));
        Assert.Equal(HttpStatusCode.Conflict, await Create(new { code = "B", name = "B", accountType = "revenue", parentId = parent }));
        Assert.Equal(HttpStatusCode.Conflict, await Create(new { code = "B", name = "B", accountType = "asset", parentId = foreign }));
        Assert.Equal(HttpStatusCode.Conflict, (await Send(app, HttpMethod.Put, $"{url}/{parent}", admin, new { name = "A", isActive = true, parentId = child, description = (string?)null })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(app, HttpMethod.Put, $"{url}/{foreign}", admin, new { name = "x", isActive = true, parentId = (Guid?)null, description = (string?)null })).Status);
    }

    [SkippableFact(DisplayName = "C4 used accounts keep their identity; posting only to active leaf accounts")]
    public async Task UsedAccounts()
    {
        Need();
        await using var app = _auth.App();
        var (admin, _) = await Admin();
        var entity = await Entity(app, admin);
        await Send(app, HttpMethod.Post, $"/api/entities/{entity}/fiscal-years", admin, new { fiscalYear = 2026, startDate = "2026-01-01" });
        var cash = await Account(app, admin, entity, "1000", "asset");
        var revenue = await Account(app, admin, entity, "4000", "revenue");
        await _pg.Post(await Draft(entity, cash, revenue));

        await using var o = await _pg.Owner();
        await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(o, "UPDATE gl.account SET account_type='expense' WHERE id=@a", ("a", cash)));
        await using (var c = await _pg.App())
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(c, "UPDATE gl.account SET code='9' WHERE id=@a", ("a", cash)))).SqlState);
        // an account with postings cannot become a parent
        Assert.Equal(HttpStatusCode.Conflict, (await Send(app, HttpMethod.Post, $"/api/entities/{entity}/accounts", admin,
            new { code = "1001", name = "sub", accountType = "asset", parentId = cash })).Status);
        // a draft made before the account gained a child cannot be posted
        var spare = await Account(app, admin, entity, "1100", "asset");
        var draft = await Draft(entity, spare, revenue);
        await Account(app, admin, entity, "1101", "asset", spare);
        Assert.Equal("P0007", (await Assert.ThrowsAsync<PostgresException>(() => _pg.Post(draft))).SqlState);
    }

    [SkippableFact(DisplayName = "C5 CSV import is all or nothing, with row errors and a preview")]
    public async Task Import()
    {
        Need();
        await using var app = _auth.App();
        var (admin, _) = await Admin();
        var entity = await Entity(app, admin);
        var url = $"/api/entities/{entity}/accounts";
        async Task<int> Count() => (await Send(app, HttpMethod.Get, url, admin)).Body.GetArrayLength();
        const string good = "code,name,type,parent_code,contra\n1100,\"Cash, on hand\",asset,1000,false\n1000,Cash,asset,,\n";

        var preview = await Send(app, HttpMethod.Post, url + "/import?dryRun=true", admin, csv: good);
        Assert.Equal(HttpStatusCode.OK, preview.Status);
        Assert.Equal(0, await Count());
        var bad = await Send(app, HttpMethod.Post, url + "/import", admin, csv: good + "2000,Bad,nonsense,,\n3000,Orphan,asset,9999,\n1000,Again,asset,,\n");
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        Assert.Equal(3, bad.Body.GetProperty("errors").GetArrayLength());
        Assert.Equal(0, await Count());
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Post, url + "/import", admin, csv: good)).Status);
        Assert.Equal(2, await Count());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(app, HttpMethod.Post, url + "/import", admin, csv: good)).Status);
    }

    [SkippableFact(DisplayName = "C6 fiscal years do not repeat or overlap; reopening needs an approver and a reason")]
    public async Task Periods()
    {
        Need();
        await using var app = _auth.App();
        var (admin, _) = await Admin();
        var entity = await Entity(app, admin);
        var years = $"/api/entities/{entity}/fiscal-years";
        async Task<HttpStatusCode> Year(int y, string start) => (await Send(app, HttpMethod.Post, years, admin, new { fiscalYear = y, startDate = start })).Status;

        Assert.Equal(HttpStatusCode.Conflict, await Year(2026, "2026-01-15"));
        Assert.Equal(HttpStatusCode.OK, await Year(2026, "2026-04-01"));
        Assert.Equal(HttpStatusCode.Conflict, await Year(2026, "2028-04-01"));
        Assert.Equal(HttpStatusCode.Conflict, await Year(2027, "2027-03-01"));
        var periods = (await Send(app, HttpMethod.Get, $"/api/entities/{entity}/periods", admin)).Body;
        Assert.Equal(12, periods.GetArrayLength());
        Assert.Equal("2027-03-31", periods[11].GetProperty("endDate").GetString());

        var subject = "appr-" + Guid.NewGuid();
        var userId = (await Send(app, HttpMethod.Post, "/api/users", admin, new { subject })).Body.GetProperty("id").GetGuid();
        await Send(app, HttpMethod.Put, $"/api/entities/{entity}/members/{userId}/approver", admin);
        var approver = AuthTests.Token(subject);
        var period = periods[0].GetProperty("id").GetGuid();
        var root = $"/api/entities/{entity}/periods/{period}";
        Assert.Equal(HttpStatusCode.Conflict, (await Send(app, HttpMethod.Post, root + "/reopen", approver, new { reason = "x" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Post, root + "/close", approver)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(app, HttpMethod.Post, root + "/reopen", admin, new { reason = "x" })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(app, HttpMethod.Post, root + "/reopen", approver, new { reason = "  " })).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Post, root + "/reopen", approver, new { reason = "late invoice" })).Status);
        await using var o = await _pg.Owner();
        Assert.Equal("late invoice", await _pg.Scalar<string>(o, "SELECT detail->>'reason' FROM gl.audit_event WHERE action='reopen_period' AND detail->>'period'=@p", ("p", period.ToString())));
    }

    [SkippableFact(DisplayName = "C8 a request with a missing field is refused, never read as false or a default date")]
    public async Task MissingFields()
    {
        Need();
        await using var app = _auth.App();
        var (admin, _) = await Admin();
        var entity = await Entity(app, admin);
        var account = await Account(app, admin, entity, "1000", "asset");
        var userId = (await Send(app, HttpMethod.Post, "/api/users", admin, new { subject = "u-" + Guid.NewGuid() })).Body.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.BadRequest, (await Send(app, HttpMethod.Put, $"/api/entities/{entity}/accounts/{account}", admin, new { name = "x" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(app, HttpMethod.Put, $"/api/users/{userId}/disabled", admin, new { })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(app, HttpMethod.Post, $"/api/entities/{entity}/fiscal-years", admin, new { fiscalYear = 2026 })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(app, HttpMethod.Post, $"/api/entities/{entity}/fiscal-years", admin, new { fiscalYear = 1999, startDate = "2026-01-01" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(app, HttpMethod.Post, $"/api/entities/{entity}/accounts/import", admin, csv: "")).Status);
        var users = (await Send(app, HttpMethod.Get, "/api/users", admin)).Body;
        Assert.Contains(users.EnumerateArray(), u => u.GetProperty("id").GetGuid() == userId);
    }

    [SkippableFact(DisplayName = "C7 configuration and role changes are audited with the actor")]
    public async Task Audited()
    {
        Need();
        await using var app = _auth.App();
        var (admin, adminId) = await Admin();
        var entity = await Entity(app, admin);
        var account = await Account(app, admin, entity, "1000", "asset");
        await Send(app, HttpMethod.Put, $"/api/entities/{entity}/accounts/{account}", admin, new { name = "Renamed", isActive = false, parentId = (Guid?)null, description = (string?)null });
        var userId = (await Send(app, HttpMethod.Post, "/api/users", admin, new { subject = "u-" + Guid.NewGuid() })).Body.GetProperty("id").GetGuid();
        await Send(app, HttpMethod.Put, $"/api/entities/{entity}/members/{userId}/viewer", admin);
        await Send(app, HttpMethod.Delete, $"/api/entities/{entity}/members/{userId}/viewer", admin);

        await using var o = await _pg.Owner();
        foreach (var action in new[] { "legal_entity_insert", "account_insert", "account_update", "app_user_insert", "membership_insert", "membership_delete" })
            Assert.True(await _pg.Scalar<long>(o, "SELECT count(*) FROM gl.audit_event WHERE action=@a AND actor=@u", ("a", action), ("u", adminId.ToString())) > 0, action);
    }
}

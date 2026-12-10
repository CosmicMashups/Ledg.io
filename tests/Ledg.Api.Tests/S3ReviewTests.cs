using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ledg.Db.Tests;
using Ledg.Migrations;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Ledg.Api.Tests;

/// Gaps found by re-checking S3 and the audit chain before S4.
[Collection("api")]
public class S3ReviewTests
{
    private readonly PgFixture _pg;
    private readonly AuthTests _auth;
    public S3ReviewTests(PgFixture pg) { _pg = pg; _auth = new AuthTests(pg); }
    private void Need() => Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");

    private static async Task<(HttpStatusCode Status, string Text)> Send(WebApplicationFactory<Program> app, HttpMethod method, string url, string token, object? json = null, string? csv = null)
    {
        using var client = app.CreateClient();
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Headers.Add("Authorization", "Bearer " + token);
        if (json is not null) request.Content = JsonContent.Create(json);
        if (csv is not null) request.Content = new StringContent(csv, Encoding.UTF8, "text/csv");
        var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Guid Id(string json) => JsonDocument.Parse(json).RootElement.GetProperty("id").GetGuid();

    private async Task<(WebApplicationFactory<Program> App, string Admin, Guid Entity)> Setup()
    {
        var app = _auth.App();
        var sub = "admin-" + Guid.NewGuid();
        await Provisioning.CreateAdminAsync(_pg.OwnerConn, AuthTests.Issuer, sub, null);
        var admin = AuthTests.Token(sub);
        var entity = Id((await Send(app, HttpMethod.Post, "/api/entities", admin, new { legalName = "R", functionalCurrency = "PHP" })).Text);
        return (app, admin, entity);
    }

    private static async Task<Guid> Account(WebApplicationFactory<Program> app, string admin, Guid entity, string code, Guid? parent = null)
    {
        var r = await Send(app, HttpMethod.Post, $"/api/entities/{entity}/accounts", admin, new { code, name = code, accountType = "asset", parentId = parent });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        return Id(r.Text);
    }

    [SkippableFact(DisplayName = "C9 an account update that does not state parentId is refused, not read as 'no parent'")]
    public async Task ParentMustBeStated()
    {
        Need();
        var (app, admin, entity) = await Setup(); await using var _ = app;
        var parent = await Account(app, admin, entity, "1");
        var child = await Account(app, admin, entity, "11", parent);
        var url = $"/api/entities/{entity}/accounts/{child}";
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(app, HttpMethod.Put, url, admin, new { name = "x", isActive = true })).Status);
        Assert.Contains(parent.ToString(), (await Send(app, HttpMethod.Get, $"/api/entities/{entity}/accounts", admin)).Text.Split("\"code\":\"11\"")[1]);
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Put, url, admin, new { name = "x", isActive = true, parentId = (Guid?)null, description = (string?)null })).Status);
    }

    [SkippableFact(DisplayName = "C10 an active account cannot sit under an inactive parent")]
    public async Task InactiveParent()
    {
        Need();
        var (app, admin, entity) = await Setup(); await using var _ = app;
        var parent = await Account(app, admin, entity, "1");
        var child = await Account(app, admin, entity, "11", parent);
        Task<(HttpStatusCode Status, string Text)> Set(Guid id, bool active, Guid? parentId)
            => Send(app, HttpMethod.Put, $"/api/entities/{entity}/accounts/{id}", admin, new { name = "n", isActive = active, parentId, description = (string?)null });
        Assert.Equal(HttpStatusCode.Conflict, (await Set(parent, false, null)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Set(child, false, parent)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Set(parent, false, null)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Set(child, true, parent)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(app, HttpMethod.Post, $"/api/entities/{entity}/accounts", admin,
            new { code = "12", name = "12", accountType = "asset", parentId = parent })).Status);
    }

    [SkippableFact(DisplayName = "C11 fiscal years are contiguous: no gaps in the calendar")]
    public async Task Contiguous()
    {
        Need();
        var (app, admin, entity) = await Setup(); await using var _ = app;
        async Task<HttpStatusCode> Year(int y, string start) => (await Send(app, HttpMethod.Post, $"/api/entities/{entity}/fiscal-years", admin, new { fiscalYear = y, startDate = start })).Status;
        Assert.Equal(HttpStatusCode.OK, await Year(2026, "2026-01-01"));
        Assert.Equal(HttpStatusCode.Conflict, await Year(2028, "2028-01-01"));
        Assert.Equal(HttpStatusCode.Conflict, await Year(2027, "2027-02-01"));
        Assert.Equal(HttpStatusCode.OK, await Year(2027, "2027-01-01"));
        Assert.Equal(HttpStatusCode.OK, await Year(2025, "2025-01-01"));
    }

    [SkippableFact(DisplayName = "C12 import errors name the physical line, even after blank lines")]
    public async Task ImportLineNumbers()
    {
        Need();
        var (app, admin, entity) = await Setup(); await using var _ = app;
        var r = await Send(app, HttpMethod.Post, $"/api/entities/{entity}/accounts/import", admin,
            csv: "code,name,type,parent_code,contra\n1,Cash,asset,,\n\n\n2,Bad,nonsense,,\n");
        Assert.Equal(HttpStatusCode.BadRequest, r.Status);
        Assert.Contains("\"line\":5", r.Text);
    }

    [SkippableFact(DisplayName = "C13 the administrator can see who holds which role")]
    public async Task Members()
    {
        Need();
        var (app, admin, entity) = await Setup(); await using var _ = app;
        var user = Id((await Send(app, HttpMethod.Post, "/api/users", admin, new { subject = "m-" + Guid.NewGuid() })).Text);
        await Send(app, HttpMethod.Put, $"/api/entities/{entity}/members/{user}/viewer", admin);
        var r = await Send(app, HttpMethod.Get, $"/api/entities/{entity}/members", admin);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Contains(user.ToString(), r.Text);
        Assert.Contains("viewer", r.Text);
    }

    [SkippableFact(DisplayName = "C14 create-admin re-enables a disabled administrator instead of reporting a false success")]
    public async Task CreateAdminReEnables()
    {
        Need();
        var sub = "re-" + Guid.NewGuid();
        var id = await Provisioning.CreateAdminAsync(_pg.OwnerConn, AuthTests.Issuer, sub, null);
        await using var o = await _pg.Owner();
        await _pg.Exec(o, "UPDATE iam.app_user SET is_disabled = true WHERE id = @i", ("i", id));
        await Provisioning.CreateAdminAsync(_pg.OwnerConn, AuthTests.Issuer, sub, null);
        Assert.False(await _pg.Scalar<bool>(o, "SELECT is_disabled FROM iam.app_user WHERE id = @i", ("i", id)));
    }

    [SkippableFact(DisplayName = "C15 a value out of range is a bad request, not a server error")]
    public async Task OutOfRange()
    {
        Need();
        var (app, admin, entity) = await Setup(); await using var _ = app;
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(app, HttpMethod.Post, $"/api/entities/{entity}/fiscal-years", admin, new { fiscalYear = 9999, startDate = "9999-12-01" })).Status);
    }

    [SkippableFact(DisplayName = "C17 a posting waits for a concurrent child account and is then refused")]
    public async Task PostWhileAddingChild()
    {
        Need();
        var x = await _pg.SeedEntity("C17");
        var draft = await _pg.Draft(x, 1, 1);
        await using var o = await _pg.Owner();
        await using var tx = await o.BeginTransactionAsync();
        await _pg.Exec(o, "INSERT INTO gl.account(legal_entity_id, code, name, account_type, parent_id) SELECT @e, 'child', 'c', account_type, id FROM gl.account WHERE id=@p",
            ("e", x.Entity), ("p", x.Cash));
        var post = _pg.Post(draft);
        await Task.Delay(500);
        await tx.CommitAsync();
        var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => post);
        Assert.Equal("P0007", ex.SqlState);
    }

    [SkippableFact(DisplayName = "C16 posting while configuration changes: no deadlock, audit chain intact")]
    public async Task ConcurrentConfigAndPosting()
    {
        Need();
        var (app, admin, entity) = await Setup(); await using var _ = app;
        await Send(app, HttpMethod.Post, $"/api/entities/{entity}/fiscal-years", admin, new { fiscalYear = 2026, startDate = "2026-01-01" });
        var a = await Account(app, admin, entity, "1");
        var b = await Account(app, admin, entity, "2");
        var user = Id((await Send(app, HttpMethod.Post, "/api/users", admin, new { subject = "c-" + Guid.NewGuid() })).Text);
        await using var o = await _pg.Owner();
        var ledger = await _pg.Scalar<Guid>(o, "SELECT id FROM gl.ledger WHERE legal_entity_id=@e", ("e", entity));
        var period = await _pg.Scalar<Guid>(o, "SELECT id FROM gl.accounting_period WHERE ledger_id=@l AND start_date='2026-01-01'", ("l", ledger));
        var drafts = new List<Guid>();
        for (var i = 0; i < 30; i++) drafts.Add(await _pg.Draft(new PgFixture.Ctx(entity, ledger, period, a, b), 1, 1));

        var posts = drafts.Select(d => _pg.Post(d));
        var changes = Enumerable.Range(0, 30).Select(async i =>
        {
            var r = i % 2 == 0
                ? await Send(app, HttpMethod.Post, $"/api/entities/{entity}/accounts", admin, new { code = "N" + i, name = "n", accountType = "asset" })
                : await Send(app, i % 4 == 1 ? HttpMethod.Put : HttpMethod.Delete, $"/api/entities/{entity}/members/{user}/viewer", admin);
            Assert.NotEqual(HttpStatusCode.InternalServerError, r.Status);
        });
        await Task.WhenAll(posts.Cast<Task>().Concat(changes));
        Assert.Equal("OK", await _pg.Scalar<string>(o, "SELECT gl.verify_audit()"));
    }
}

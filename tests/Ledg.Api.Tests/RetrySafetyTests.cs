using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ledg.Db.Tests;
using Ledg.Migrations;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Ledg.Api.Tests;

/// Retries and concurrent duplicates take effect at most once.
[Collection("api")]
public class RetrySafetyTests
{
    private readonly PgFixture _pg;
    private readonly AuthTests _auth;
    public RetrySafetyTests(PgFixture pg) { _pg = pg; _auth = new AuthTests(pg); }
    private void Need() => Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");

    private static async Task<(HttpStatusCode Status, string Text)> Send(WebApplicationFactory<Program> app, HttpMethod method, string url, string token, object? json = null, string? key = null)
    {
        using var client = app.CreateClient();
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Authorization", "Bearer " + token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (json is not null) request.Content = JsonContent.Create(json);
        var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string NewKey() => Guid.NewGuid().ToString();

    private async Task<(WebApplicationFactory<Program> App, string Admin)> Setup()
    {
        var app = _auth.App();
        var sub = "retry-" + Guid.NewGuid();
        await Provisioning.CreateAdminAsync(_pg.OwnerConn, AuthTests.Issuer, sub, null);
        return (app, AuthTests.Token(sub));
    }

    private async Task<long> Entities(string name)
    {
        await using var o = await _pg.Owner();
        return await _pg.Scalar<long>(o, "SELECT count(*) FROM gl.legal_entity WHERE name = @n", ("n", name));
    }

    [SkippableFact(DisplayName = "R1 a retried create returns the first answer and creates nothing more")]
    public async Task Replay()
    {
        Need();
        var (app, admin) = await Setup(); await using var _ = app;
        var name = NewKey(); var key = NewKey();
        var body = new { legalName = name, functionalCurrency = "PHP" };
        var first = await Send(app, HttpMethod.Post, "/api/entities", admin, body, key);
        var again = await Send(app, HttpMethod.Post, "/api/entities", admin, body, key);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(first.Text, again.Text);
        Assert.Equal(1, await Entities(name));
    }

    [SkippableFact(DisplayName = "R2 twenty identical requests at once create one record")]
    public async Task Concurrent()
    {
        Need();
        var (app, admin) = await Setup(); await using var _ = app;
        var name = NewKey(); var key = NewKey();
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            Send(app, HttpMethod.Post, "/api/entities", admin, new { legalName = name, functionalCurrency = "PHP" }, key)));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.Single(results.Select(r => r.Text).Distinct());
        Assert.Equal(1, await Entities(name));
    }

    [SkippableFact(DisplayName = "R3 a key reused for a different request is refused")]
    public async Task Reused()
    {
        Need();
        var (app, admin) = await Setup(); await using var _ = app;
        var key = NewKey(); var other = NewKey();
        await Send(app, HttpMethod.Post, "/api/entities", admin, new { legalName = NewKey(), functionalCurrency = "PHP" }, key);
        var r = await Send(app, HttpMethod.Post, "/api/entities", admin, new { legalName = other, functionalCurrency = "PHP" }, key);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.Status);
        Assert.Equal(0, await Entities(other));
    }

    [SkippableFact(DisplayName = "R4 a refused request does not use up its key")]
    public async Task FailureNotStored()
    {
        Need();
        var (app, admin) = await Setup(); await using var _ = app;
        var name = NewKey(); var key = NewKey();
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(app, HttpMethod.Post, "/api/entities", admin, new { legalName = name, functionalCurrency = "peso" }, key)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Post, "/api/entities", admin, new { legalName = name, functionalCurrency = "PHP" }, key)).Status);
    }

    [SkippableFact(DisplayName = "R5 operations that are not repeatable by nature require a key")]
    public async Task KeyRequired()
    {
        Need();
        var (app, admin) = await Setup(); await using var _ = app;
        var name = NewKey();
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(app, HttpMethod.Post, "/api/entities", admin, new { legalName = name, functionalCurrency = "PHP" })).Status);
        Assert.Equal(0, await Entities(name));
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(app, HttpMethod.Post, "/api/entities", admin, new { legalName = name, functionalCurrency = "PHP" }, new string('k', 201))).Status);
    }

    [SkippableFact(DisplayName = "R6 a late retry cannot reopen a period again; a retried reversal gives the same journal")]
    public async Task ReopenAndReverse()
    {
        Need();
        var (app, admin) = await Setup(); await using var _ = app;
        var x = await _pg.SeedEntity("R6");
        var sub = "ap-" + Guid.NewGuid();
        var user = JsonDocument.Parse((await Send(app, HttpMethod.Post, "/api/users", admin, new { subject = sub })).Text).RootElement.GetProperty("id").GetGuid();
        await Send(app, HttpMethod.Put, $"/api/entities/{x.Entity}/members/{user}/approver", admin);
        var approver = AuthTests.Token(sub);
        var draft = await _pg.Draft(x, 1, 1);
        await _pg.Post(draft);

        var key = NewKey();
        var url = $"/api/entities/{x.Entity}/journals/{draft}/reverse?date=2026-01-20";
        var first = await Send(app, HttpMethod.Post, url, approver, key: key);
        var again = await Send(app, HttpMethod.Post, url, approver, key: key);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(first.Text, again.Text);

        var period = $"/api/entities/{x.Entity}/periods/{x.Period}";
        await Send(app, HttpMethod.Post, period + "/close", approver);
        var reopen = NewKey();
        var reason = new { reason = "late invoice" };
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Post, period + "/reopen", approver, reason, reopen)).Status);
        await Send(app, HttpMethod.Post, period + "/close", approver);
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Post, period + "/reopen", approver, reason, reopen)).Status);
        await using var o = await _pg.Owner();
        Assert.Equal("closed", await _pg.Scalar<string>(o, "SELECT status FROM gl.accounting_period WHERE id=@i", ("i", x.Period)));
    }

    [SkippableFact(DisplayName = "R7 concurrent reversals without keys produce one reversal")]
    public async Task ConcurrentReverse()
    {
        Need();
        var x = await _pg.SeedEntity("R7");
        var draft = await _pg.Draft(x, 1, 1);
        await _pg.Post(draft);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            await using var c = await _pg.App();
            try { await _pg.Exec(c, "SELECT gl.reverse_journal(@j, '2026-01-20')", ("j", draft)); }
            catch (Npgsql.PostgresException e) when (e.SqlState.StartsWith("23") || e.SqlState.StartsWith("P000")) { }
        }));
        await using var o = await _pg.Owner();
        Assert.Equal(1, await _pg.Scalar<long>(o, "SELECT count(*) FROM gl.journal WHERE reverses_journal_id=@j", ("j", draft)));
    }
}

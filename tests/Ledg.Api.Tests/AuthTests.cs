using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Ledg.Api.Auth;
using Ledg.Db.Tests;
using Ledg.Migrations;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Xunit;

namespace Ledg.Api.Tests;

[CollectionDefinition("api")]
public class ApiCollection : ICollectionFixture<PgFixture> { }

[Collection("api")]
public class AuthTests
{
    internal const string Issuer = "https://test.invalid/auth/v1";
    private static readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly PgFixture _pg;
    public AuthTests(PgFixture pg) => _pg = pg;

    /// Serves the public key as a JWKS document, so the real key-set parsing is exercised.
    private sealed class Jwks : IDocumentRetriever
    {
        public Task<string> GetDocumentAsync(string address, CancellationToken cancel)
        {
            var p = Key.ExportParameters(false);
            return Task.FromResult(JsonSerializer.Serialize(new { keys = new[] { new { kty = "EC", crv = "P-256", use = "sig", alg = "ES256", kid = "k1",
                x = Base64UrlEncoder.Encode(p.Q.X!), y = Base64UrlEncoder.Encode(p.Q.Y!) } } }));
        }
    }

    internal WebApplicationFactory<Program> App(Action<IServiceCollection>? services = null) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseSetting("LEDG_DB_CONNECTION", _pg.AppConn);
        b.UseSetting("LEDG_AUTH_ISSUER", Issuer);
        b.UseSetting("LEDG_OPENAPI", "true");
        b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, ContractCheck>());
        b.ConfigureTestServices(s => s.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            o.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>("https://test.invalid/keys", new TokenAuthentication.KeySetRetriever(), new Jwks())));
        if (services is not null) b.ConfigureTestServices(services);
    });

    internal static string Token(string sub, bool mfa = true, string issuer = Issuer, string audience = "authenticated",
        int expiresInMinutes = 30, TimeSpan? mfaAge = null, SigningCredentials? signing = null)
    {
        var at = DateTimeOffset.UtcNow.Subtract(mfaAge ?? TimeSpan.Zero).ToUnixTimeSeconds();
        var claims = new Dictionary<string, object> { ["sub"] = sub, ["aal"] = mfa ? "aal2" : "aal1" };
        claims["amr"] = mfa ? new object[] { new Dictionary<string, object> { ["method"] = "totp", ["timestamp"] = at } }
                            : new object[] { new Dictionary<string, object> { ["method"] = "password", ["timestamp"] = at } };
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer, Audience = audience, Claims = claims,
            IssuedAt = now.AddHours(-2), NotBefore = now.AddHours(-2), Expires = now.AddMinutes(expiresInMinutes),
            SigningCredentials = signing ?? new SigningCredentials(new ECDsaSecurityKey(Key) { KeyId = "k1" }, SecurityAlgorithms.EcdsaSha256)
        });
    }

    private async Task<Guid> User(string sub, Guid? entity = null, string? role = null)
    {
        await using var o = await _pg.Owner();
        var id = await _pg.Scalar<Guid>(o, "INSERT INTO iam.app_user(issuer, subject) VALUES (@i,@s) RETURNING id", ("i", Issuer), ("s", sub));
        if (role is not null)
            await _pg.Exec(o, "INSERT INTO iam.membership(user_id, legal_entity_id, role) VALUES (@u,@e,@r)", ("u", id), ("e", entity!.Value), ("r", role));
        return id;
    }

    private static async Task<HttpStatusCode> Send(WebApplicationFactory<Program> app, HttpMethod method, string url, string? token)
    {
        using var client = app.CreateClient();
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        if (token is not null) request.Headers.Add("Authorization", "Bearer " + token);
        return (await client.SendAsync(request)).StatusCode;
    }

    private void Need() => Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");

    [SkippableFact(DisplayName = "A1 bad tokens are rejected; a good token for a known user is accepted")]
    public async Task Tokens()
    {
        Need();
        var sub = "a1-" + Guid.NewGuid();
        await User(sub);
        await using var app = App();
        async Task<HttpStatusCode> Me(string? t) => await Send(app, HttpMethod.Get, "/api/me", t);

        Assert.Equal(HttpStatusCode.OK, await Me(Token(sub)));
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(null));
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(Token(sub, issuer: "https://evil.invalid/auth/v1")));
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(Token(sub, audience: "anon")));
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(Token(sub, expiresInMinutes: -5)));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(Token(sub, signing: new SigningCredentials(new ECDsaSecurityKey(other) { KeyId = "k1" }, SecurityAlgorithms.EcdsaSha256))));
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(Token(sub, signing: new SigningCredentials(new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)), SecurityAlgorithms.HmacSha256))));
        Assert.Equal(HttpStatusCode.Forbidden, await Me(Token("nobody-" + Guid.NewGuid())));
    }

    [SkippableFact(DisplayName = "A2 a disabled user is refused at once")]
    public async Task Disabled()
    {
        Need();
        var sub = "a2-" + Guid.NewGuid();
        var id = await User(sub);
        await using var app = App();
        var token = Token(sub);
        Assert.Equal(HttpStatusCode.OK, await Send(app, HttpMethod.Get, "/api/me", token));
        await using var o = await _pg.Owner();
        await _pg.Exec(o, "UPDATE iam.app_user SET is_disabled=true WHERE id=@i", ("i", id));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(app, HttpMethod.Get, "/api/me", token));
    }

    [SkippableFact(DisplayName = "A3 posting needs the approver role on that entity and recent MFA; the actor is recorded")]
    public async Task PostMatrix()
    {
        Need();
        var x = await _pg.SeedEntity("A3");
        var other = await _pg.SeedEntity("A3-other");
        var approver = "a3a-" + Guid.NewGuid(); var preparer = "a3p-" + Guid.NewGuid();
        var viewer = "a3v-" + Guid.NewGuid(); var elsewhere = "a3e-" + Guid.NewGuid(); var admin = "a3d-" + Guid.NewGuid();
        var approverId = await User(approver, x.Entity, "approver");
        await User(preparer, x.Entity, "preparer"); await User(viewer, x.Entity, "viewer"); await User(elsewhere, other.Entity, "approver");
        await Provisioning.CreateAdminAsync(_pg.OwnerConn, Issuer, admin, null);
        var j = await _pg.Draft(x, 10, 10);
        await using var app = App();
        var url = $"/api/entities/{x.Entity}/journals/{j}/post";

        foreach (var sub in new[] { preparer, viewer, elsewhere, admin })
            Assert.Equal(HttpStatusCode.Forbidden, await Send(app, HttpMethod.Post, url, Token(sub)));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(app, HttpMethod.Post, url, Token(approver, mfa: false)));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(app, HttpMethod.Post, url, Token(approver, mfaAge: TimeSpan.FromHours(13))));
        // own entity in the URL, someone else's journal
        Assert.Equal(HttpStatusCode.NotFound, await Send(app, HttpMethod.Post, $"/api/entities/{other.Entity}/journals/{j}/post", Token(elsewhere)));

        Assert.Equal(HttpStatusCode.OK, await Send(app, HttpMethod.Post, url, Token(approver)));
        await using var o = await _pg.Owner();
        Assert.Equal(approverId.ToString(), await _pg.Scalar<string>(o, "SELECT actor FROM gl.audit_event WHERE journal_id=@j", ("j", j)));
    }

    [SkippableFact(DisplayName = "A4 discard, reverse and close follow the matrix; ledger rules come back as 409")]
    public async Task OtherActions()
    {
        Need();
        var x = await _pg.SeedEntity("A4");
        var approver = "a4a-" + Guid.NewGuid(); var preparer = "a4p-" + Guid.NewGuid();
        await User(approver, x.Entity, "approver"); await User(preparer, x.Entity, "preparer");
        var posted = await _pg.Draft(x, 10, 10); await _pg.Post(posted);
        var draft = await _pg.Draft(x, 10, 10);
        await using var app = App();
        var root = $"/api/entities/{x.Entity}";

        Assert.Equal(HttpStatusCode.Conflict, await Send(app, HttpMethod.Post, $"{root}/periods/{x.Period}/close", Token(approver)));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(app, HttpMethod.Post, $"{root}/journals/{posted}/reverse?date=2026-01-20", Token(preparer)));
        Assert.Equal(HttpStatusCode.OK, await Send(app, HttpMethod.Delete, $"{root}/journals/{draft}", Token(preparer, mfa: false)));
        Assert.Equal(HttpStatusCode.OK, await Send(app, HttpMethod.Post, $"{root}/journals/{posted}/reverse?date=2026-01-20", Token(approver)));
        Assert.Equal(HttpStatusCode.Conflict, await Send(app, HttpMethod.Post, $"{root}/journals/{posted}/reverse?date=2026-01-20", Token(approver)));
        Assert.Equal(HttpStatusCode.OK, await Send(app, HttpMethod.Post, $"{root}/periods/{x.Period}/close", Token(approver)));
    }

    [SkippableFact(DisplayName = "A5 the app role cannot make administrators or delete users")]
    public async Task IdentityTablesReadOnly()
    {
        Need();
        await using var c = await _pg.App();
        foreach (var sql in new[] { "INSERT INTO iam.app_user(issuer, subject, is_admin) VALUES ('i','s',true)", "UPDATE iam.app_user SET is_admin=true", "DELETE FROM iam.app_user" })
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(c, sql))).SqlState);
    }
}

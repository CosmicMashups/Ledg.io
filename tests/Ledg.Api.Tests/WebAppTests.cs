using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Xunit;

namespace Ledg.Api.Tests;

/// Serving the built web client. Needs no database.
public class WebAppTests
{
    private static HttpClient Client(string key, bool built = true)
    {
        var root = Directory.CreateTempSubdirectory("ledg-web").FullName;
        if (built)
        {
            File.WriteAllText(Path.Combine(root, "index.html"), "<p>the app</p>");
            Directory.CreateDirectory(Path.Combine(root, "assets"));
            File.WriteAllText(Path.Combine(root, "assets", "a.js"), "1");
        }
        return new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("LEDG_AUTH_ISSUER", "https://abc.supabase.co/auth/v1");
            b.UseSetting("LEDG_AUTH_PUBLISHABLE_KEY", key);
            b.UseWebRoot(root);
        }).CreateClient();
    }

    private static string ServiceKey => "eyJhbGciOiJIUzI1NiJ9." + Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"role\":\"service_role\"}")).TrimEnd('=') + ".sig";

    [Fact(DisplayName = "S2-6 config.json gives the identity project's address and publishable key, without sign-in")]
    public async Task Config()
    {
        using var client = Client("sb_publishable_x");
        Assert.Equal("{\"supabaseUrl\":\"https://abc.supabase.co\",\"publishableKey\":\"sb_publishable_x\"}", await client.GetStringAsync("/config.json"));
    }

    [Fact(DisplayName = "S2-7 a secret or service key set by mistake is never sent to browsers")]
    public async Task NeverASecret()
    {
        foreach (var key in new[] { "sb_secret_abc", ServiceKey })
        {
            using var client = Client(key);
            Assert.DoesNotContain(key, await client.GetStringAsync("/config.json"));
        }
    }

    [Fact(DisplayName = "S2-8 app addresses open the app; unknown API and file addresses stay 404")]
    public async Task Pages()
    {
        using var client = Client("k");
        foreach (var path in new[] { "/", "/journals", "/reports/trial-balance", "/sign-in?next=%2Fjournals" })
            Assert.Equal("<p>the app</p>", await client.GetStringAsync(path));
        foreach (var path in new[] { "/api/nothing", "/api/entities/x/nothing", "/assets/missing.js" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        Assert.Equal("1", await client.GetStringAsync("/assets/a.js"));
    }

    [Fact(DisplayName = "S2-17 the page itself is checked with the server each time, so an update is not hidden by a cache")]
    public async Task NoStalePage()
    {
        using var client = Client("k");
        foreach (var path in new[] { "/", "/journals", "/index.html" })
            Assert.True((await client.GetAsync(path)).Headers.CacheControl?.NoCache, path);
    }

    [Fact(DisplayName = "S2-9 pages may load only their own code and talk only to this server and the identity project")]
    public async Task Policy()
    {
        using var client = Client("k");
        var response = await client.GetAsync("/journals");
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", policy);
        Assert.Contains("connect-src 'self' https://abc.supabase.co", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }
}

using System.Net;
using System.Text.Json;
using Xunit;

namespace Ledg.Api.Tests;

/// Server behaviour the setup screens rely on.
public partial class PostingTests
{
    [SkippableFact(DisplayName = "S3-1 the account list gives the description, so an edit does not erase it")]
    public async Task AccountDescription()
    {
        Need();
        await using var w = await Setup();
        var made = await w.Send(HttpMethod.Post, w.Root + "/accounts", w.Admin,
            new { code = "1010", name = "Petty cash", accountType = "asset", isContra = false, description = "Kept by the cashier" });
        Assert.True(made.Status == HttpStatusCode.OK, made.Text);
        var list = await w.Send(HttpMethod.Get, w.Root + "/accounts", w.Admin);
        var account = list.Body.EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == made.Id);
        Assert.Equal("Kept by the cashier", account.GetProperty("description").GetString());
    }

    [SkippableFact(DisplayName = "S3-25 a blank TIN or address clears it; one that is not sent stays")]
    public async Task ClearCompanyDetails()
    {
        Need();
        await using var w = await Setup();
        async Task<(string? Tin, string? Address)> Put(object body)
        {
            var saved = await w.Send(HttpMethod.Put, w.Root + "/settings", w.Admin, body);
            Assert.True(saved.Status == HttpStatusCode.OK, saved.Text);
            var list = await w.Send(HttpMethod.Get, "/api/entities", w.Admin);
            var company = list.Body.EnumerateArray().Single(e => w.Root.Contains(e.GetProperty("id").GetString()!));
            return (company.GetProperty("tin").GetString(), company.GetProperty("registeredAddress").GetString());
        }
        Assert.Equal(("123-456-789-0000", "Manila"), await Put(new { tin = "123-456-789-0000", registeredAddress = "Manila" }));
        Assert.Equal(("123-456-789-0000", "Manila"), await Put(new { makerChecker = false }));
        Assert.Equal((null, null), await Put(new { tin = "", registeredAddress = "  " }));
    }

    [SkippableFact(DisplayName = "S3-2 an administrator whose code is too old is told to give it again; others are only refused")]
    public async Task StaleAdminCode()
    {
        Need();
        await using var w = await Setup();
        var sub = await Sql<string>("SELECT subject FROM iam.app_user WHERE is_admin ORDER BY created_at DESC LIMIT 1");
        var stale = AuthTests.Token(sub, mfaAge: TimeSpan.FromHours(13));
        foreach (var (method, url, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, "/api/users", null),
            (HttpMethod.Get, w.Root + "/members", null),
            (HttpMethod.Post, w.Root + "/accounts", new { code = "9", name = "x", accountType = "asset", isContra = false }),
        })
        {
            var asAdmin = await w.Send(method, url, stale, body);
            Assert.Equal(HttpStatusCode.Forbidden, asAdmin.Status);
            Assert.Equal("mfa_required", asAdmin.Body.GetProperty("title").GetString());
            var other = await w.Send(method, url, w.Approver, body);
            Assert.Equal(HttpStatusCode.Forbidden, other.Status);
            Assert.DoesNotContain("mfa_required", other.Text);
        }
    }
}

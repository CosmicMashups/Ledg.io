using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;

namespace Ledg.Api.Tests;

public partial class PostingTests
{
    private static string SnapshotPath([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(here, "../../../docs/openapi.json"));

    [SkippableFact(DisplayName = "W6 every API operation describes its response, and the committed description is current")]
    public async Task Description()
    {
        Need();
        await using var w = await Setup();
        var reply = await w.Send(HttpMethod.Get, "/openapi/v1.json", w.Approver);
        Assert.True(reply.Status == System.Net.HttpStatusCode.OK, reply.Status.ToString());
        var bare = new List<string>();
        foreach (var path in reply.Body.GetProperty("paths").EnumerateObject())
        {
            Assert.StartsWith("/api/", path.Name);
            foreach (var op in path.Value.EnumerateObject())
                if (!op.Value.GetProperty("responses").GetProperty("200").TryGetProperty("content", out _)
                    && !op.Value.GetProperty("responses").GetProperty("200").GetProperty("description").GetString()!.StartsWith("Empty"))
                    bare.Add($"{op.Name} {path.Name}");
        }
        Assert.Empty(bare);

        static string Plain(string json) => JsonSerializer.Serialize(JsonDocument.Parse(json).RootElement, new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n");
        if (Environment.GetEnvironmentVariable("LEDG_UPDATE_OPENAPI") == "1") File.WriteAllText(SnapshotPath(), Plain(reply.Text) + "\n");
        Assert.True(File.Exists(SnapshotPath()) && Plain(File.ReadAllText(SnapshotPath())) == Plain(reply.Text),
            "docs/openapi.json is out of date: run this test with LEDG_UPDATE_OPENAPI=1.");
    }

    [SkippableFact(DisplayName = "W5 a discarded draft leaves the list")]
    public async Task DiscardedNotListed()
    {
        Need();
        await using var w = await Setup();
        var draft = await w.Draft();
        var gone = await w.Send(HttpMethod.Delete, $"{w.Root}/journals/{draft}", w.Preparer);
        Assert.True(gone.Status == System.Net.HttpStatusCode.OK, gone.Text);
        Assert.Empty(Ids(await w.Send(HttpMethod.Get, w.Root + "/journals", w.Approver)));
    }

    [SkippableFact(DisplayName = "W7 the description is served only when switched on")]
    public async Task DescriptionIsOffByDefault()
    {
        Need();
        await using var app = new AuthTests(_pg).App().WithWebHostBuilder(b => b.UseSetting("LEDG_OPENAPI", ""));
        using var client = app.CreateClient();
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await client.GetAsync("/openapi/v1.json")).StatusCode);
    }
}

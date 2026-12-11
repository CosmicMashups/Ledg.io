using System.Net;
using Xunit;

namespace Ledg.Api.Tests;

public partial class PostingTests
{
    [SkippableFact(DisplayName = "O19 the administrator reads the alarms in the app, and an alarm leaves when its cause does")]
    public async Task AlarmsInTheApp()
    {
        Need();
        await using var w = await Setup();
        async Task<List<string>> Keys()
        {
            var r = await w.Send(HttpMethod.Get, "/api/alarms", w.Admin);
            Assert.True(r.Status == HttpStatusCode.OK, r.Text);
            return r.Body.EnumerateArray().Select(a => a.GetProperty("key").GetString()!).ToList();
        }
        await Exec("DELETE FROM ops.job_run");
        Assert.Contains("no-backup", await Keys());
        await Exec("INSERT INTO ops.job_run(job, run_key, status, finished_at, detail) VALUES ('backup','a','succeeded', now(), ''), ('objects','a','failed', now(), 'disk full')");
        Assert.Equal(["failed:objects"], await Keys());
        await Exec("UPDATE ops.job_run SET status = 'succeeded' WHERE job = 'objects'");
        Assert.Empty(await Keys());
        // what failed and why is the operator's business, not a company user's
        foreach (var other in new[] { w.Approver, w.Preparer })
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Get, "/api/alarms", other)).Status);
        await Exec("DELETE FROM ops.job_run");
    }
}

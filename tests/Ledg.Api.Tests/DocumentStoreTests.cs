using System.Net;
using System.Text;
using Ledg.Api;
using Xunit;

namespace Ledg.Api.Tests;

/// S6. The requests sent to Supabase Storage, against a stand-in. Not proof that the real service accepts them.
public class DocumentStoreTests
{
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<string> Seen = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Seen.Add($"{r.Method} {r.RequestUri!.AbsoluteUri} {r.Headers.Authorization} {(r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct))}".Trim());
            return answer(r);
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string body = "") => new(status) { Content = new StringContent(body) };
    private static SupabaseDocumentStore Store(Stub stub) => new(new HttpClient(stub), "https://p.invalid/", "k", "docs");

    [Fact(DisplayName = "X13 signed URLs use the bucket and the service key")]
    public async Task Requests()
    {
        var stub = new Stub(r => r.RequestUri!.AbsolutePath.Contains("/upload/sign/") ? Reply(HttpStatusCode.OK, """{"url":"/object/upload/sign/docs/e/a?token=t"}""")
            : Reply(HttpStatusCode.OK, """{"signedURL":"/object/sign/docs/e/a?token=t"}"""));
        var store = Store(stub);
        Assert.Equal("https://p.invalid/storage/v1/object/upload/sign/docs/e/a?token=t", await store.SignUpload("e/a", default));
        Assert.Equal("https://p.invalid/storage/v1/object/sign/docs/e/a?token=t&download=a%20%26b.pdf", await store.SignDownload("e/a", "a &b.pdf", 60, default));
        Assert.Equal("POST https://p.invalid/storage/v1/object/upload/sign/docs/e/a Bearer k {}", stub.Seen[0]);
        Assert.Equal("POST https://p.invalid/storage/v1/object/sign/docs/e/a Bearer k {\"expiresIn\":60}", stub.Seen[1]);
    }

    [Fact(DisplayName = "X14 a restored file is posted to the bucket with its type, replacing what is there")]
    public async Task Putting()
    {
        HttpRequestMessage? sent = null;
        var stub = new Stub(r => { sent = r; return Reply(HttpStatusCode.OK); });
        await Store(stub).Put("e/a", new MemoryStream("abc"u8.ToArray()), "text/csv", default);
        Assert.Equal("POST https://p.invalid/storage/v1/object/docs/e/a Bearer k abc", stub.Seen[0]);
        Assert.Equal("true", sent!.Headers.GetValues("x-upsert").Single());
        await Assert.ThrowsAsync<HttpRequestException>(() => Store(new Stub(_ => Reply(HttpStatusCode.Forbidden))).Put("e/a", new MemoryStream(), "text/csv", default));
    }

    [Fact(DisplayName = "X13 a missing file reads as null; other failures throw")]
    public async Task Failures()
    {
        Assert.Null(await Store(new Stub(_ => Reply(HttpStatusCode.NotFound))).Open("e/a", default));
        Assert.Null(await Store(new Stub(_ => Reply(HttpStatusCode.BadRequest, """{"error":"not_found"}"""))).Open("e/a", default));
        await Store(new Stub(_ => Reply(HttpStatusCode.NotFound))).Delete("e/a", default);
        await Assert.ThrowsAsync<HttpRequestException>(() => Store(new Stub(_ => Reply(HttpStatusCode.Forbidden))).Open("e/a", default));
        await Assert.ThrowsAsync<HttpRequestException>(() => Store(new Stub(_ => Reply(HttpStatusCode.InternalServerError))).Delete("e/a", default));
        using var read = new MemoryStream();
        await (await Store(new Stub(_ => Reply(HttpStatusCode.OK, "abc"))).Open("e/a", default))!.CopyToAsync(read);
        Assert.Equal("abc", Encoding.UTF8.GetString(read.ToArray()));
    }

    [Fact(DisplayName = "X13 an unreadable signing answer is a storage failure, not a crash")]
    public async Task BadAnswer()
    {
        foreach (var body in new[] { "<html>gateway</html>", "{}", """{"url":null}""", "[]" })
            await Assert.ThrowsAsync<HttpRequestException>(() => Store(new Stub(_ => Reply(HttpStatusCode.OK, body))).SignUpload("e/a", default));
    }
}

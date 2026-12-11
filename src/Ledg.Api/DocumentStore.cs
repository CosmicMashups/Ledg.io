using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Ledg.Api;

/// <summary>The private bucket holding document files. Ledg's own tables decide who may reach a file.</summary>
public interface IDocumentStore
{
    /// <summary>A short-lived URL that accepts one PUT of the file at <paramref name="path"/>.</summary>
    Task<string> SignUpload(string path, CancellationToken ct);
    /// <summary>A short-lived URL that downloads the file under <paramref name="fileName"/>.</summary>
    Task<string> SignDownload(string path, string fileName, int seconds, CancellationToken ct);
    /// <summary>The stored bytes, or null when there is no such file.</summary>
    Task<Stream?> Open(string path, CancellationToken ct);
    /// <summary>Removes the file. Removing a missing file succeeds.</summary>
    Task Delete(string path, CancellationToken ct);
    /// <summary>Stores a file from the server, for a restore. Putting the same path again replaces it.</summary>
    Task Put(string path, Stream content, string contentType, CancellationToken ct);
}

/// <summary>
/// Supabase Storage over its HTTP API with the service key, which never leaves the server.
/// NOT YET RUN against a real project: the tests check the requests against a stand-in.
/// </summary>
public sealed class SupabaseDocumentStore(HttpClient http, string projectUrl, string serviceKey, string bucket) : IDocumentStore
{
    private readonly string _base = projectUrl.TrimEnd('/') + "/storage/v1";

    public async Task<string> SignUpload(string path, CancellationToken ct)
        => _base + await Signed($"/object/upload/sign/{bucket}/{path}", new { }, "url", ct);

    public async Task<string> SignDownload(string path, string fileName, int seconds, CancellationToken ct)
        => _base + await Signed($"/object/sign/{bucket}/{path}", new { expiresIn = seconds }, "signedURL", ct)
            + "&download=" + Uri.EscapeDataString(fileName);

    public async Task<Stream?> Open(string path, CancellationToken ct)
    {
        var response = await Send(HttpMethod.Get, $"/object/{bucket}/{path}", null, HttpCompletionOption.ResponseHeadersRead, ct);
        if (await Missing(response, ct)) { response.Dispose(); return null; }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStreamAsync(ct);
    }

    public async Task Delete(string path, CancellationToken ct)
    {
        using var response = await Send(HttpMethod.Delete, $"/object/{bucket}/{path}", null, HttpCompletionOption.ResponseContentRead, ct);
        if (!await Missing(response, ct)) response.EnsureSuccessStatusCode();
    }

    public async Task Put(string path, Stream content, string contentType, CancellationToken ct)
    {
        var body = new StreamContent(content);
        body.Headers.TryAddWithoutValidation("Content-Type", contentType);
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_base}/object/{bucket}/{path}") { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", serviceKey);
        request.Headers.Add("apikey", serviceKey);
        request.Headers.Add("x-upsert", "true");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    private async Task<string> Signed(string url, object body, string property, CancellationToken ct)
    {
        using var response = await Send(HttpMethod.Post, url, JsonContent.Create(body), HttpCompletionOption.ResponseContentRead, ct);
        response.EnsureSuccessStatusCode();
        // anything but the expected shape (a gateway page, a changed API) is a storage failure
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty(property, out var value)
                && value.ValueKind == JsonValueKind.String)
                return value.GetString()!;
        }
        catch (JsonException) { /* reported below */ }
        throw new HttpRequestException("Storage returned no URL.");
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string url, HttpContent? content, HttpCompletionOption option, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, _base + url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", serviceKey);
        request.Headers.Add("apikey", serviceKey);
        return http.SendAsync(request, option, ct);
    }

    /// <summary>Storage answers a missing object with 404, or with 400 and "not_found" in the body.</summary>
    private static async Task<bool> Missing(HttpResponseMessage response, CancellationToken ct)
        => response.StatusCode == HttpStatusCode.NotFound
           || response.StatusCode == HttpStatusCode.BadRequest && (await response.Content.ReadAsStringAsync(ct)).Contains("not_found", StringComparison.OrdinalIgnoreCase);
}

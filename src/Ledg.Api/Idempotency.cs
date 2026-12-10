using System.Security.Cryptography;
using System.Text;

namespace Ledg.Api;

/// <summary>An <c>Idempotency-Key</c> header and a fingerprint of the request it came with.</summary>
public sealed record RequestKey(string Key, string Hash)
{
    private const int MaxBodyBytes = 4_000_000;

    /// <summary>Reads the body before model binding does, so the fingerprint covers exactly what was sent.</summary>
    public static async Task Capture(HttpContext http, RequestDelegate next)
    {
        var request = http.Request;
        var key = request.Headers["Idempotency-Key"].ToString();
        if (key.Length > 0 && !HttpMethods.IsGet(request.Method))
        {
            if (key.Length > 200)
            {
                await Results.Problem("Idempotency-Key is longer than 200 characters.", statusCode: 400).ExecuteAsync(http);
                return;
            }
            request.EnableBuffering();
            using var body = new MemoryStream();
            var chunk = new byte[16_384];
            int read;
            while ((read = await request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
            {
                body.Write(chunk, 0, read);
                if (body.Length > MaxBodyBytes)
                {
                    await Results.Problem("The request is too large.", statusCode: 413).ExecuteAsync(http);
                    return;
                }
            }
            request.Body.Position = 0;
            var head = Encoding.UTF8.GetBytes($"{request.Method} {request.Path}{request.QueryString}\n");
            http.Items[typeof(RequestKey)] = new RequestKey(key, Convert.ToHexString(SHA256.HashData([.. head, .. body.ToArray()])));
        }
        await next(http);
    }
}

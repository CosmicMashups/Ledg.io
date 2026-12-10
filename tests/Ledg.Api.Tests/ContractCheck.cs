using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.Swagger;

namespace Ledg.Api.Tests;

/// <summary>
/// Holds every successful JSON answer the API gives in any test against the published description, so the
/// web client's generated types cannot drift from what is sent.
/// </summary>
internal sealed class ContractCheck : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (HttpContext http, RequestDelegate rest) =>
        {
            var real = http.Response.Body;
            using var buffer = new MemoryStream();
            http.Response.Body = buffer;
            try { await rest(http); }
            finally { http.Response.Body = real; }

            var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
            if (route is not null && route.StartsWith("/api/") && http.Response.StatusCode == 200
                && http.Response.ContentType?.StartsWith("application/json") == true)
            {
                var document = http.RequestServices.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
                var path = Regex.Replace(route, @":\w+", "").TrimEnd('/');
                var method = Enum.Parse<OperationType>(http.Request.Method, ignoreCase: true);
                var content = document.Paths[path].Operations[method].Responses["200"].Content;
                if (!content.TryGetValue("application/json", out var media))
                    throw new InvalidOperationException($"{method} {path} has no described JSON response.");
                using var json = JsonDocument.Parse(buffer.ToArray());
                Check(document, media.Schema, json.RootElement, $"{method} {path}: body");
            }
            buffer.Position = 0;
            await buffer.CopyToAsync(real);
        });
        next(app);
    };

    private static void Check(OpenApiDocument document, OpenApiSchema schema, JsonElement value, string at)
    {
        var nullable = schema.Nullable;
        if (schema.AllOf.Count == 1) schema = schema.AllOf[0];
        if (schema.Reference is not null) schema = document.Components.Schemas[schema.Reference.Id];
        void Fail(string what) => throw new InvalidOperationException($"{at} {what}");
        if (value.ValueKind == JsonValueKind.Null)
        {
            if (!nullable && !schema.Nullable) Fail("is null but not described as nullable");
            return;
        }
        var type = value.ValueKind switch
        {
            JsonValueKind.Object => "object", JsonValueKind.Array => "array", JsonValueKind.String => "string",
            JsonValueKind.Number => schema.Type == "integer" && value.TryGetInt64(out _) ? "integer" : "number", _ => "boolean",
        };
        if (schema.Type != type) Fail($"is {type}, described as {schema.Type ?? "nothing"}");
        if (value.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var item in value.EnumerateArray()) Check(document, schema.Items, item, $"{at}[{i++}]");
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>();
            foreach (var p in value.EnumerateObject())
            {
                seen.Add(p.Name);
                if (schema.Properties.TryGetValue(p.Name, out var described)) Check(document, described, p.Value, $"{at}.{p.Name}");
                else if (schema.AdditionalProperties is { } any) Check(document, any, p.Value, $"{at}.{p.Name}");
                else Fail($"sends '{p.Name}', which is not described");
            }
            if (schema.Properties.Keys.FirstOrDefault(k => !seen.Contains(k)) is { } missing) Fail($"does not send '{missing}'");
        }
    }
}

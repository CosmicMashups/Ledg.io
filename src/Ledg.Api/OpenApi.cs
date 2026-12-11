using System.Text.RegularExpressions;
using Ledg.Api.Contracts;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Ledg.Api;

/// <summary>The API's own description, from which the web client is generated. Served only when LEDG_OPENAPI is true.</summary>
public static class OpenApi
{
    private const string E = "api/entities/{entityId}";

    /// <summary>Null: the answer has no body.</summary>
    private static readonly Dictionary<string, Type?> Answers = new()
    {
        ["GET api/me"] = typeof(Me),
        ["GET api/alarms"] = typeof(AlarmNotice[]),
        [$"GET {E}/journals"] = typeof(JournalList),
        [$"POST {E}/journals"] = typeof(Created),
        [$"GET {E}/journals/{{id}}"] = typeof(Journal),
        [$"PUT {E}/journals/{{id}}"] = typeof(Created),
        [$"DELETE {E}/journals/{{id}}"] = typeof(NoResult),
        [$"GET {E}/journals/{{id}}/preflight"] = typeof(Preflight),
        [$"POST {E}/journals/{{id}}/post"] = typeof(PostResult),
        [$"POST {E}/journals/{{id}}/reverse"] = typeof(ReverseResult),
        [$"POST {E}/journals/{{id}}/correct"] = typeof(Correction),
        [$"POST {E}/journals/{{id}}/attachments"] = typeof(Created),
        [$"POST {E}/attachments/{{id}}/upload-url"] = typeof(UploadUrl),
        [$"POST {E}/attachments/{{id}}/complete"] = typeof(AttachmentState),
        [$"GET {E}/attachments/{{id}}/download"] = typeof(DownloadUrl),
        [$"DELETE {E}/attachments/{{id}}"] = typeof(Created),
        [$"POST {E}/periods/{{id}}/close"] = typeof(CloseResult),
        [$"POST {E}/periods/{{id}}/reopen"] = typeof(NoResult),
        [$"GET {E}/verify"] = typeof(Verification),
        ["GET api/entities"] = typeof(Entity[]),
        ["POST api/entities"] = typeof(Created),
        [$"PUT {E}/settings"] = null,
        [$"GET {E}/profile"] = typeof(CompanyProfile),
        [$"POST {E}/profile/entries"] = typeof(Created),
        [$"POST {E}/profile/entries/{{id}}/withdraw"] = null,
        [$"POST {E}/profile/figures"] = typeof(Created),
        [$"POST {E}/profile/figures/{{id}}/withdraw"] = null,
        [$"POST {E}/profile/locations"] = typeof(Created),
        [$"PUT {E}/profile/locations/{{id}}"] = null,
        [$"PUT {E}/profile/dates"] = null,
        [$"GET {E}/accounts"] = typeof(Account[]),
        [$"POST {E}/accounts"] = typeof(Created),
        [$"PUT {E}/accounts/{{id}}"] = null,
        [$"POST {E}/accounts/import"] = typeof(ImportDone),
        [$"GET {E}/periods"] = typeof(Period[]),
        [$"POST {E}/fiscal-years"] = null,
        ["GET api/users"] = typeof(User[]),
        ["POST api/users"] = typeof(Created),
        ["PUT api/users/{userId}/disabled"] = null,
        [$"GET {E}/members"] = typeof(Member[]),
        [$"PUT {E}/members/{{userId}}/{{role}}"] = null,
        [$"DELETE {E}/members/{{userId}}/{{role}}"] = null,
        [$"GET {E}/reports/trial-balance"] = typeof(TrialBalance),
        [$"GET {E}/reports/general-ledger"] = typeof(GeneralLedger),
        [$"GET {E}/reports/changes-since-close"] = typeof(ChangesSinceClose),
        [$"GET {E}/reports/trial-balance/export"] = typeof(FileResult),
        [$"GET {E}/reports/books/general-journal"] = typeof(FileResult),
        [$"GET {E}/reports/books/general-ledger"] = typeof(FileResult),
        [$"GET {E}/reports/books/audit-trail"] = typeof(FileResult),
    };

    private sealed class FileResult;

    public static void AddLedgOpenApi(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(o =>
        {
            o.SwaggerDoc("v1", new OpenApiInfo { Title = "Ledg.io", Version = "v1" });
            o.DocInclusionPredicate((_, api) => api.RelativePath?.StartsWith("api/") == true);
            o.SupportNonNullableReferenceTypes();
            o.UseAllOfToExtendReferenceSchemas();
            o.MapType<DateOnly>(() => new OpenApiSchema { Type = "string", Format = "date" });
            o.SchemaFilter<EverythingIsSent>();
            o.OperationFilter<DescribeAnswers>();
        });
    }

    /// <summary>An answer always carries every property, null or not.</summary>
    private sealed class EverythingIsSent : ISchemaFilter
    {
        public void Apply(OpenApiSchema schema, SchemaFilterContext context)
        {
            if (context.Type.Namespace == typeof(Me).Namespace) schema.Required = schema.Properties.Keys.ToHashSet();
        }
    }

    private sealed class DescribeAnswers : IOperationFilter
    {
        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            // the path as the route declares it, without constraints such as {id:guid}
            var path = Regex.Replace(context.ApiDescription.RelativePath!, @":\w+", "").TrimEnd('/');
            var key = $"{context.ApiDescription.HttpMethod} {path}";
            // an endpoint not listed keeps its bare response, which a test refuses
            if (!Answers.TryGetValue(key, out var type)) return;
            OpenApiMediaType Json(Type t) => new() { Schema = context.SchemaGenerator.GenerateSchema(t, context.SchemaRepository) };
            var ok = operation.Responses["200"];
            if (type is null) ok.Description = "Empty";
            else if (type == typeof(FileResult))
                ok.Content["application/octet-stream"] = new() { Schema = new OpenApiSchema { Type = "string", Format = "binary" } };
            else ok.Content["application/json"] = Json(type);

            if (type == typeof(ImportDone))
            {
                operation.RequestBody = new() { Required = true, Content = { ["text/csv"] = new() { Schema = new OpenApiSchema { Type = "string" } } } };
                operation.Responses["400"] = new() { Description = "Rows with faults", Content = { ["application/json"] = Json(typeof(ImportFailed)) } };
            }
        }
    }
}

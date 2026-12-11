using Ledg.Api;
using Ledg.Api.Auth;
using Ledg.Migrations;
using Npgsql;

// "dotnet Ledg.Api.dll migrate" applies pending migrations with the migrator credentials and exits.
if (args.Contains("migrate"))
{
    var migrator = Environment.GetEnvironmentVariable("LEDG_MIGRATOR_CONNECTION")
        ?? throw new InvalidOperationException("LEDG_MIGRATOR_CONNECTION is not set");
    var applied = await MigrationRunner.ApplyAsync(migrator);
    Console.WriteLine(applied.Count == 0 ? "No pending migrations." : "Applied: " + string.Join(", ", applied));
    return;
}

// "dotnet Ledg.Api.dll create-admin <subject> [email]" registers the first administrator of this deployment.
if (args.Length > 0 && args[0] == "create-admin")
{
    var migrator = Environment.GetEnvironmentVariable("LEDG_MIGRATOR_CONNECTION")
        ?? throw new InvalidOperationException("LEDG_MIGRATOR_CONNECTION is not set");
    var issuer = Environment.GetEnvironmentVariable("LEDG_AUTH_ISSUER")
        ?? throw new InvalidOperationException("LEDG_AUTH_ISSUER is not set");
    if (args.Length < 2) throw new InvalidOperationException("usage: create-admin <subject> [email]");
    var userId = await Provisioning.CreateAdminAsync(migrator, issuer, args[1], args.Length > 2 ? args[2] : null);
    Console.WriteLine("Administrator ready: " + userId);
    return;
}

// scheduled jobs, backup, restore, export: the same image, run by a scheduler or an operator
if (Ledg.Api.Ops.OpsCommand.Handles(args)) { Environment.ExitCode = await Ledg.Api.Ops.OpsCommand.Run(args); return; }

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders().AddJsonConsole();   // one JSON object per line for the host's log viewer
var appConn = builder.Configuration["LEDG_DB_CONNECTION"] ?? Environment.GetEnvironmentVariable("LEDG_DB_CONNECTION");
if (!string.IsNullOrWhiteSpace(appConn)) builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(appConn));   // a factory, so shutdown closes the pool

// documents: a private bucket and its service key, which stays on the server
var storageUrl = builder.Configuration["LEDG_STORAGE_URL"];
var storageKey = builder.Configuration["LEDG_STORAGE_SERVICE_KEY"];
if (!string.IsNullOrWhiteSpace(storageUrl) && !string.IsNullOrWhiteSpace(storageKey))
    builder.Services.AddSingleton<IDocumentStore>(_ => new SupabaseDocumentStore(
        new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }),
        storageUrl, storageKey, builder.Configuration["LEDG_STORAGE_BUCKET"] ?? "ledg-documents"));

builder.Services.AddLedgTokens(builder.Configuration);
builder.Services.AddAuthorization();
builder.Services.AddLedgOpenApi();

var app = builder.Build();
if (string.IsNullOrWhiteSpace(app.Configuration["LEDG_AUTH_ISSUER"]))
    app.Logger.LogWarning("LEDG_AUTH_ISSUER is not set: every request that needs sign-in will be rejected.");
if (app.Configuration["LEDG_OPENAPI"] == "true") app.UseSwagger(o => o.RouteTemplate = "openapi/{documentName}.json");
app.UseWebApp();
app.UseAuthentication();
app.UseAuthorization();
app.Use(next => http => RequestKey.Capture(http, next));

// the commit lets a release check that the new build is the one answering (Render sets the variable)
app.MapGet("/health/live", () => Results.Ok(new { status = "live", commit = Environment.GetEnvironmentVariable("RENDER_GIT_COMMIT") }));
app.MapGet("/health/ready", async (IServiceProvider sp, CancellationToken ct) =>
{
    var ds = sp.GetService<NpgsqlDataSource>();
    if (ds is null) return Results.Json(new { status = "not ready", reason = "database not configured" }, statusCode: 503);
    try
    {
        await using var cmd = ds.CreateCommand("SELECT 1");
        await cmd.ExecuteScalarAsync(ct);
        return Results.Ok(new { status = "ready" });
    }
    catch (Exception) { return Results.Json(new { status = "not ready", reason = "database unreachable" }, statusCode: 503); }
});

app.MapLedger();
app.MapConfiguration();
app.MapProfile();
app.MapJournals();
app.MapReports();
app.MapDocuments();
app.MapWebApp();

app.Run();

public partial class Program;

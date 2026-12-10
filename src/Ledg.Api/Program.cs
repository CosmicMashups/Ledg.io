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

var builder = WebApplication.CreateBuilder(args);
var appConn = builder.Configuration["LEDG_DB_CONNECTION"] ?? Environment.GetEnvironmentVariable("LEDG_DB_CONNECTION");
if (!string.IsNullOrWhiteSpace(appConn)) builder.Services.AddSingleton(NpgsqlDataSource.Create(appConn));

var app = builder.Build();

app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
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

app.Run();

public partial class Program;

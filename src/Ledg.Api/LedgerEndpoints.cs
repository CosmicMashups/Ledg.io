using System.Security.Claims;
using Ledg.Api.Auth;
using Npgsql;

namespace Ledg.Api;

public sealed record ReopenRequest(string? Reason);

public static class LedgerEndpoints
{
    public static void MapLedger(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        api.MapGet("/me", async (ClaimsPrincipal principal, IServiceProvider sp, CancellationToken ct) =>
        {
            var user = await Permissions.FindAsync(sp.GetRequiredService<NpgsqlDataSource>(), principal, ct);
            return user is null ? Results.StatusCode(403)
                : Results.Ok(new { user.Id, user.IsAdmin, entities = user.Roles.Select(r => new { legalEntityId = r.Key, roles = r.Value }) });
        });

        var entity = api.MapGroup("/entities/{entityId:guid}");

        entity.MapPost("/journals/{id:guid}/post", (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
            Write(http, entityId, LedgerAction.Post, "journal", id, "SELECT gl.post_journal(@id)", null, ct));

        entity.MapPost("/journals/{id:guid}/reverse", (Guid entityId, Guid id, DateOnly date, HttpContext http, CancellationToken ct) =>
            Write(http, entityId, LedgerAction.Reverse, "journal", id, "SELECT gl.reverse_journal(@id, @arg)", date, ct));

        entity.MapDelete("/journals/{id:guid}", (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
            Write(http, entityId, LedgerAction.DiscardDraft, "journal", id, "SELECT gl.discard_draft(@id)", null, ct));

        entity.MapPost("/periods/{id:guid}/close", (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
            Write(http, entityId, LedgerAction.ClosePeriod, "accounting_period", id, "SELECT gl.close_period(@id)", null, ct));

        entity.MapPost("/periods/{id:guid}/reopen", (Guid entityId, Guid id, ReopenRequest body, HttpContext http, CancellationToken ct) =>
            Write(http, entityId, LedgerAction.ReopenPeriod, "accounting_period", id, "SELECT gl.reopen_period(@id, @arg)", body.Reason ?? "", ct));
    }

    /// <summary>
    /// The one path for ledger writes: identify, authorise, require MFA, confirm the record belongs to the entity,
    /// then call the database function with the actor set for that transaction only.
    /// </summary>
    private static async Task<IResult> Write(HttpContext http, Guid entityId, LedgerAction action, string table, Guid id,
        string sql, object? argument, CancellationToken ct)
    {
        var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
        var user = await Permissions.FindAsync(db, http.User, ct);
        if (user is null || !Permissions.Can(user, entityId, action)) return Results.StatusCode(403);
        if (Permissions.RequiresMfa(action) && !Permissions.HasRecentMfa(http))
            return Results.Problem("Sign in again with your second factor.", statusCode: 403, title: "mfa_required");

        return await Db.Write(http, user.Id, async (conn, tx) =>
        {
            await using (var owns = Db.Command(conn, tx, $"SELECT 1 FROM gl.{table} WHERE id = @id AND legal_entity_id = @e", ("id", id), ("e", entityId)))
                if (await owns.ExecuteScalarAsync(ct) is null) return Results.NotFound();
            await using var cmd = Db.Command(conn, tx, sql, ("id", id));
            if (argument is not null) cmd.Parameters.AddWithValue("arg", argument);
            var result = await cmd.ExecuteScalarAsync(ct);
            return Results.Ok(new { result = result is DBNull ? null : result });
        }, requireKey: action == LedgerAction.ReopenPeriod);
    }
}

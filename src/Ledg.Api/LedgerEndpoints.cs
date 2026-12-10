using System.Security.Claims;
using Ledg.Api.Auth;
using Npgsql;

namespace Ledg.Api;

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
            Write(http, entityId, LedgerAction.Reverse, "journal", id, "SELECT gl.reverse_journal(@id, @date)", date, ct));

        entity.MapDelete("/journals/{id:guid}", (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
            Write(http, entityId, LedgerAction.DiscardDraft, "journal", id, "SELECT gl.discard_draft(@id)", null, ct));

        entity.MapPost("/periods/{id:guid}/close", (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
            Write(http, entityId, LedgerAction.ClosePeriod, "accounting_period", id, "SELECT gl.close_period(@id)", null, ct));
    }

    /// <summary>
    /// The one path for ledger writes: identify, authorise, require MFA, confirm the record belongs to the entity,
    /// then call the database function with the actor set for that transaction only.
    /// </summary>
    private static async Task<IResult> Write(HttpContext http, Guid entityId, LedgerAction action, string table, Guid id,
        string sql, DateOnly? date, CancellationToken ct)
    {
        var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
        var user = await Permissions.FindAsync(db, http.User, ct);
        if (user is null || !Permissions.Can(user, entityId, action)) return Results.StatusCode(403);
        if (Permissions.RequiresMfa(action))
        {
            var hours = http.RequestServices.GetRequiredService<IConfiguration>().GetValue("LEDG_MFA_MAX_AGE_HOURS", 12.0);
            if (!Permissions.HasRecentMfa(http.User, DateTimeOffset.UtcNow, TimeSpan.FromHours(hours)))
                return Results.Problem("Sign in again with your second factor.", statusCode: 403, title: "mfa_required");
        }

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var owns = new NpgsqlCommand($"SELECT 1 FROM gl.{table} WHERE id = @id AND legal_entity_id = @e", conn, tx))
        {
            owns.Parameters.AddWithValue("id", id);
            owns.Parameters.AddWithValue("e", entityId);
            if (await owns.ExecuteScalarAsync(ct) is null) return Results.NotFound();
        }
        try
        {
            await using (var actor = new NpgsqlCommand("SELECT set_config('ledg.actor', @a, true)", conn, tx))
            {
                actor.Parameters.AddWithValue("a", user.Id.ToString());
                await actor.ExecuteNonQueryAsync(ct);
            }
            object? result;
            await using (var cmd = new NpgsqlCommand(sql, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                if (date is not null) cmd.Parameters.AddWithValue("date", date.Value);
                result = await cmd.ExecuteScalarAsync(ct);
            }
            await tx.CommitAsync(ct);   // deferred balance checks run here
            return Results.Ok(new { result = result is DBNull ? null : result });
        }
        catch (PostgresException e) when (e.SqlState.StartsWith("P000") || e.SqlState.StartsWith("23"))
        {
            // P000x are ledger rules; 23xxx are constraint violations. Constraint detail is not returned.
            var detail = e.SqlState.StartsWith("P000") ? e.MessageText : "The change conflicts with existing data.";
            return Results.Problem(detail, statusCode: 409, title: e.SqlState);
        }
    }
}

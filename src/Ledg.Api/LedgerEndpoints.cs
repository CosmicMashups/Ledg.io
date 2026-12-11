using System.Security.Claims;
using System.Text.Json;
using Ledg.Api.Auth;
using Ledg.Api.Ops;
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

        entity.MapPost("/journals/{id:guid}/post", (Guid entityId, Guid id, int? version, HttpContext http, CancellationToken ct) =>
            version is null
                ? Call(http, entityId, LedgerAction.Post, "journal", id, "SELECT gl.post_journal(@id)", null, ct)
                : Call(http, entityId, LedgerAction.Post, "journal", id, "SELECT gl.post_journal(@id, @arg)", version, ct));

        entity.MapPost("/journals/{id:guid}/reverse", (Guid entityId, Guid id, DateOnly date, HttpContext http, CancellationToken ct) =>
            Call(http, entityId, LedgerAction.Reverse, "journal", id, "SELECT gl.reverse_journal(@id, @arg)", date, ct));

        entity.MapDelete("/journals/{id:guid}", async (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
        {
            var files = new List<string>();   // of the draft's documents, removed from storage once the discard commits
            var result = await Write(http, entityId, LedgerAction.DiscardDraft, "journal", id, async (conn, tx) =>
            {
                await using (var find = Db.Command(conn, tx, "SELECT object_path FROM gl.attachment WHERE journal_id = @id", ("id", id)))
                await using (var r = await find.ExecuteReaderAsync(ct))
                    while (await r.ReadAsync(ct)) files.Add(r.GetString(0));
                await using var cmd = Db.Command(conn, tx, "SELECT gl.discard_draft(@id)", ("id", id));
                await cmd.ExecuteScalarAsync(ct);
                return Results.Ok(new { result = (object?)null });
            });
            if (result is IStatusCodeHttpResult { StatusCode: 200 }) await DocumentEndpoints.Discard(http, files);
            return result;
        });

        // E1: the close hands back the chain heads and logs them, so a copy exists outside the database
        entity.MapPost("/periods/{id:guid}/close", async (Guid entityId, Guid id, HttpContext http, ILoggerFactory logs, CancellationToken ct) =>
        {
            object? digest = null;
            var result = await Write(http, entityId, LedgerAction.ClosePeriod, "accounting_period", id, async (conn, tx) =>
            {
                await using (var close = Db.Command(conn, tx, "SELECT gl.close_period(@id)", ("id", id)))
                    await close.ExecuteNonQueryAsync(ct);
                await using var cmd = Db.Command(conn, tx,
                    """
                    SELECT coalesce(c.head_seq, 0), encode(c.head_hash, 'hex'), a.head_seq, encode(a.head_hash, 'hex')
                      FROM gl.ledger l LEFT JOIN gl.ledger_chain c ON c.ledger_id = l.id, gl.audit_chain a
                     WHERE l.legal_entity_id = @e AND l.is_leading
                    """, ("e", entityId));
                await using var r = await cmd.ExecuteReaderAsync(ct);
                await r.ReadAsync(ct);
                digest = new { ledgerSeq = r.GetInt64(0), ledgerHash = r.IsDBNull(1) ? null : r.GetString(1), auditSeq = r.GetInt64(2), auditHash = r.GetString(3) };
                return Results.Ok(new { digest });
            });
            if (digest is not null && result is IStatusCodeHttpResult { StatusCode: 200 })
            {
                var log = logs.CreateLogger("Ledg.Digest");
                log.LogInformation("Period {Period} of entity {Entity} closed with digest {Digest}", id, entityId, JsonSerializer.Serialize(digest));
                await StoreDigests(http, log);
            }
            return result;
        });

        entity.MapPost("/periods/{id:guid}/reopen", (Guid entityId, Guid id, ReopenRequest body, HttpContext http, CancellationToken ct) =>
            Call(http, entityId, LedgerAction.ReopenPeriod, "accounting_period", id, "SELECT gl.reopen_period(@id, @arg)", body.Reason ?? "", ct));
    }

    /// <summary>
    /// Writes the close's digest to the vault straight away, when one is configured. The period is already closed, so a
    /// failure is recorded for the alarms and the nightly job writes it again; the request still succeeds.
    /// </summary>
    private static async Task StoreDigests(HttpContext http, ILogger log)
    {
        var target = http.RequestServices.GetRequiredService<IConfiguration>()["LEDG_VAULT"];
        if (string.IsNullOrWhiteSpace(target)) return;
        var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
        try
        {
            await Jobs.Once(db, "digests", DateTimeOffset.UtcNow.ToString("O"),
                async () => $"{await Digests.Export(db, Vault.Open(target))} new").WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception e) { log.LogError(e, "The close digest was not stored outside the database."); }
    }

    /// <summary>One database function on one record.</summary>
    private static Task<IResult> Call(HttpContext http, Guid entityId, LedgerAction action, string table, Guid id,
        string sql, object? argument, CancellationToken ct)
        => Write(http, entityId, action, table, id, async (conn, tx) =>
        {
            await using var cmd = Db.Command(conn, tx, sql, ("id", id));
            if (argument is not null) cmd.Parameters.AddWithValue("arg", argument);
            var result = await cmd.ExecuteScalarAsync(ct);
            return Results.Ok(new { result = result is DBNull ? null : result });
        }, requireKey: action == LedgerAction.ReopenPeriod);

    /// <summary>
    /// The one path for ledger writes: identify, authorise, require MFA, confirm the record belongs to the entity,
    /// then run the work with the actor set for that transaction only. A null <paramref name="id"/> creates a record.
    /// </summary>
    internal static async Task<IResult> Write(HttpContext http, Guid entityId, LedgerAction action, string table, Guid? id,
        Func<NpgsqlConnection, NpgsqlTransaction, Task<IResult>> work, bool requireKey = false)
    {
        var ct = http.RequestAborted;
        var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
        var user = await Permissions.FindAsync(db, http.User, ct);
        if (user is null || !Permissions.Can(user, entityId, action)) return Results.StatusCode(403);
        if (Permissions.RequiresMfa(action) && !Permissions.HasRecentMfa(http))
            return Results.Problem("Sign in again with your second factor.", statusCode: 403, title: "mfa_required");

        return await Db.Write(http, user.Id, async (conn, tx) =>
        {
            if (id is not null)
            {
                await using var owns = Db.Command(conn, tx, $"SELECT 1 FROM gl.{table} WHERE id = @id AND legal_entity_id = @e", ("id", id), ("e", entityId));
                if (await owns.ExecuteScalarAsync(ct) is null) return Results.NotFound();
            }
            return await work(conn, tx);
        }, requireKey: requireKey);
    }
}

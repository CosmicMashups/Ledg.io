using System.Data;
using System.Text.Json;
using Npgsql;

namespace Ledg.Api;

public static class Db
{
    /// <summary>
    /// The one write path. The change, its audit rows and any idempotency record commit together or not at all.
    /// A repeat of a keyed request returns the stored answer. Ledger and constraint violations become 409.
    /// Set <paramref name="commit"/> to false for a preview.
    /// </summary>
    public static async Task<IResult> Write(HttpContext http, Guid actor,
        Func<NpgsqlConnection, NpgsqlTransaction, Task<IResult>> work, bool commit = true, bool requireKey = false)
    {
        var ct = http.RequestAborted;
        var request = commit ? http.Items[typeof(RequestKey)] as RequestKey : null;
        if (requireKey && request is null) return Results.Problem("This request needs an Idempotency-Key header.", statusCode: 400);
        await using var conn = await http.RequestServices.GetRequiredService<NpgsqlDataSource>().OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            await using (var cmd = Command(conn, tx, "SELECT set_config('ledg.actor', @a, true)", ("a", actor.ToString())))
                await cmd.ExecuteNonQueryAsync(ct);

            if (request is not null)
            {
                // a concurrent duplicate waits here until the first one commits or rolls back
                await using var claim = Command(conn, tx, "INSERT INTO iam.idempotency_key(actor, key, request_hash) VALUES (@a, @k, @h) ON CONFLICT DO NOTHING",
                    ("a", actor), ("k", request.Key), ("h", request.Hash));
                if (await claim.ExecuteNonQueryAsync(ct) == 0) return await Replay(http, conn, tx, actor, request);
            }

            var result = await work(conn, tx);
            var status = (result as IStatusCodeHttpResult)?.StatusCode ?? 200;
            if (!commit || status >= 400)
            {
                await tx.RollbackAsync(ct);
                return result;
            }
            if (request is not null)
            {
                var body = result is IValueHttpResult { Value: { } value } ? JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)) : null;
                await using var save = Command(conn, tx, "UPDATE iam.idempotency_key SET status = @s, response = @r WHERE actor = @a AND key = @k",
                    ("s", status), ("r", body), ("a", actor), ("k", request.Key));
                await save.ExecuteNonQueryAsync(ct);
            }
            // not cancellable: a client that disconnects must not leave the outcome undecided
            await tx.CommitAsync(CancellationToken.None);   // deferred balance checks run here
            return result;
        }
        catch (PostgresException e) when (e.SqlState.StartsWith("P00") || e.SqlState.StartsWith("23"))
        {
            // P00xx are ledger rules; 23xxx are constraint violations, whose detail is not returned.
            var detail = e.SqlState.StartsWith("P00") ? e.MessageText : "The change conflicts with existing data or rules.";
            return Results.Problem(detail, statusCode: e.SqlState == "P0009" ? 403 : 409, title: Title(e));
        }
        catch (PostgresException e) when (e.SqlState.StartsWith("22"))
        {
            return Results.Problem("A value is not valid for its field.", statusCode: 400, title: e.SqlState);   // data exceptions
        }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure)
        {
            return Results.Problem("The request collided with another and was not applied. Send it again.", statusCode: 503, title: e.SqlState);
        }
    }

    /// <summary>A stable name a client can act on.</summary>
    private static string Title(PostgresException e) => e.SqlState switch
    {
        "P0001" or "P0004" or "P0005" or "P0006" or "P0008" => "ledger_rule",
        "P0002" => "period_not_open",
        "P0003" => "drafts_in_period",
        "P0007" => "account_not_postable",
        "P0009" => "maker_checker",
        "P0010" => "unbalanced",
        "P0011" => "stale_version",
        "P0012" => "no_period",
        PostgresErrorCodes.UniqueViolation when e.ConstraintName == "uq_journal_source_key" => "duplicate_source",
        PostgresErrorCodes.UniqueViolation when e.ConstraintName == "uq_one_reversal" => "already_reversed",
        PostgresErrorCodes.UniqueViolation => "duplicate",
        PostgresErrorCodes.ForeignKeyViolation => "invalid_reference",
        PostgresErrorCodes.CheckViolation or PostgresErrorCodes.ExclusionViolation or PostgresErrorCodes.NotNullViolation => "rule_violation",
        _ => e.SqlState,
    };

    private static async Task<IResult> Replay(HttpContext http, NpgsqlConnection conn, NpgsqlTransaction tx, Guid actor, RequestKey request)
    {
        await using var cmd = Command(conn, tx, "SELECT request_hash, status, response FROM iam.idempotency_key WHERE actor = @a AND key = @k",
            ("a", actor), ("k", request.Key));
        await using var r = await cmd.ExecuteReaderAsync(http.RequestAborted);
        await r.ReadAsync(http.RequestAborted);
        if (r.GetString(0) != request.Hash)
            return Results.Problem("This Idempotency-Key was used for a different request.", statusCode: 422);
        http.Response.Headers["Idempotency-Replayed"] = "true";
        return r.IsDBNull(2) ? Results.StatusCode(r.GetInt32(1))
            : Results.Text(r.GetString(2), "application/json", statusCode: r.GetInt32(1));
    }

    public static NpgsqlCommand Command(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, params (string Name, object? Value)[] ps)
    {
        var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in ps) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    public static async Task<List<Dictionary<string, object?>>> Query(NpgsqlDataSource db, string sql, CancellationToken ct, params (string Name, object? Value)[] ps)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = Command(conn, null, sql, ps);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<Dictionary<string, object?>>();
        while (await r.ReadAsync(ct))
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < r.FieldCount; i++)
                row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetDataTypeName(i) == "date" ? r.GetFieldValue<DateOnly>(i) : r.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }
}

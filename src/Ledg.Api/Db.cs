using Npgsql;

namespace Ledg.Api;

public static class Db
{
    /// <summary>
    /// Runs a write in one transaction with the acting user recorded for the audit triggers, and turns ledger and
    /// constraint violations into 409 responses. Set <paramref name="commit"/> to false for a preview.
    /// </summary>
    public static async Task<IResult> Write(NpgsqlDataSource db, Guid actor,
        Func<NpgsqlConnection, NpgsqlTransaction, Task<IResult>> work, CancellationToken ct, bool commit = true)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using (var cmd = Command(conn, tx, "SELECT set_config('ledg.actor', @a, true)", ("a", actor.ToString())))
                await cmd.ExecuteNonQueryAsync(ct);
            var result = await work(conn, tx);
            if (commit) await tx.CommitAsync(ct);   // deferred balance checks run here
            else await tx.RollbackAsync(ct);
            return result;
        }
        catch (PostgresException e) when (e.SqlState.StartsWith("P000") || e.SqlState.StartsWith("23"))
        {
            // P000x are ledger rules; 23xxx are constraint violations, whose detail is not returned.
            var detail = e.SqlState.StartsWith("P000") ? e.MessageText : "The change conflicts with existing data or rules.";
            return Results.Problem(detail, statusCode: 409, title: e.SqlState);
        }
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

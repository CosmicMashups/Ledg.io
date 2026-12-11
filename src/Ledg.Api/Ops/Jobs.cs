using Npgsql;

namespace Ledg.Api.Ops;

/// <summary>
/// Runs work at most once per (job, key), recording the outcome where alarms can see it. Reusable by any scheduled or
/// background job. A failed run, or one still "running" after an hour (its process died), may be taken again.
/// </summary>
public static class Jobs
{
    /// <summary>True when this call did the work; false when it was already done or is being done.</summary>
    public static async Task<bool> Once(NpgsqlDataSource db, string job, string key, Func<Task<string?>> work)
    {
        await using (var claim = db.CreateCommand(
            """
            INSERT INTO ops.job_run AS r (job, run_key) VALUES (@j, @k)
            ON CONFLICT (job, run_key) DO UPDATE
               SET status = 'running', attempts = r.attempts + 1, started_at = clock_timestamp(), finished_at = NULL, detail = NULL
             WHERE r.status = 'failed' OR (r.status = 'running' AND r.started_at < clock_timestamp() - interval '1 hour')
            RETURNING attempts
            """))
        {
            claim.Parameters.AddWithValue("j", job);
            claim.Parameters.AddWithValue("k", key);
            if (await claim.ExecuteScalarAsync() is null) return false;
        }
        try
        {
            var detail = await work();
            await Finish(db, job, key, "succeeded", detail);
            return true;
        }
        catch (Exception e)
        {
            await Finish(db, job, key, "failed", e.Message);
            throw;
        }
    }

    private static async Task Finish(NpgsqlDataSource db, string job, string key, string status, string? detail)
    {
        await using var cmd = db.CreateCommand(
            "UPDATE ops.job_run SET status = @s, detail = @d, finished_at = clock_timestamp() WHERE job = @j AND run_key = @k");
        cmd.Parameters.AddWithValue("s", status);
        cmd.Parameters.AddWithValue("d", (object?)(detail?.Length > 2000 ? detail[..2000] : detail) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("j", job);
        cmd.Parameters.AddWithValue("k", key);
        await cmd.ExecuteNonQueryAsync();
    }
}

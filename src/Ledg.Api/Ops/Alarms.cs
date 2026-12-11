using System.Net;
using System.Net.Mail;
using Npgsql;

namespace Ledg.Api.Ops;

public interface IEmailSender
{
    Task Send(string to, string subject, string body, CancellationToken ct = default);
}

/// <summary>Plain SMTP with STARTTLS. Reusable for any message the system sends.</summary>
public sealed class SmtpEmailSender(string host, int port, string? user, string? password, string from) : IEmailSender
{
    public async Task Send(string to, string subject, string body, CancellationToken ct = default)
    {
        using var client = new SmtpClient(host, port) { EnableSsl = true };
        if (!string.IsNullOrEmpty(user)) client.Credentials = new NetworkCredential(user, password);
        using var message = new MailMessage(from, to, subject, body);
        await client.SendMailAsync(message, ct);
    }
}

public sealed record Alarm(string Key, string Text);

public static class Alarms
{
    /// <summary>A nightly job that has not succeeded for this long is overdue.</summary>
    private static readonly TimeSpan Overdue = TimeSpan.FromHours(26);

    public static async Task<IReadOnlyList<Alarm>> Check(NpgsqlDataSource db, long sizeLimitBytes, DateTimeOffset now)
    {
        var alarms = new List<Alarm>();
        await using (var size = db.CreateCommand("SELECT pg_database_size(current_database())"))
        {
            var used = (long)(await size.ExecuteScalarAsync())!;
            if (used >= sizeLimitBytes * 0.8)
                alarms.Add(new("database-size", $"The database is {used / 1048576} MB of a {sizeLimitBytes / 1048576} MB limit."));
        }
        // the latest run of each job; "alert" is left out so a dead mail server does not alarm about itself forever
        await using (var failed = db.CreateCommand(
            """
            SELECT job, run_key, coalesce(detail, 'still running after an hour: its process stopped')
              FROM (SELECT DISTINCT ON (job) * FROM ops.job_run WHERE job <> 'alert' ORDER BY job, started_at DESC) r
             WHERE status = 'failed' OR (status = 'running' AND started_at < clock_timestamp() - interval '1 hour')
            """))
        await using (var r = await failed.ExecuteReaderAsync())
            while (await r.ReadAsync())
                alarms.Add(new("failed:" + r.GetString(0), $"Job {r.GetString(0)} ({r.GetString(1)}) failed: {r.GetString(2)}"));
        await using (var last = db.CreateCommand("SELECT max(finished_at) FROM ops.job_run WHERE job = 'backup' AND status = 'succeeded'"))
        {
            var value = await last.ExecuteScalarAsync();
            if (value is not DateTime at || now - new DateTimeOffset(at, TimeSpan.Zero) > Overdue)
                alarms.Add(new("no-backup", value is DateTime t ? $"The last good backup finished at {t:u}." : "No backup has succeeded."));
        }
        return alarms;
    }

    /// <summary>One message per alarm per day. A message the mail server refused is sent on the next run.</summary>
    public static async Task Send(NpgsqlDataSource db, IEnumerable<Alarm> alarms, IEmailSender mail, string to, DateTimeOffset now)
    {
        Exception? refused = null;
        foreach (var alarm in alarms)
        {
            try
            {
                await Jobs.Once(db, "alert", $"{alarm.Key}:{now.UtcDateTime:yyyy-MM-dd}", async () =>
                {
                    await mail.Send(to, "Ledg.io alarm: " + alarm.Key, alarm.Text);
                    return to;
                });
            }
            catch (Exception e) { refused = e; }   // the others still go out
        }
        if (refused is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(refused);
    }
}

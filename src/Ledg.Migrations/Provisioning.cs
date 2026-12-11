using Npgsql;

namespace Ledg.Migrations;

/// <summary>Operator tasks that need the migrator credentials.</summary>
public static class Provisioning
{
    public static async Task<Guid> CreateAdminAsync(string connectionString, string issuer, string subject, string? email, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO iam.app_user(issuer, subject, email, is_admin) VALUES (@i, @s, @e, true)
              ON CONFLICT (issuer, subject) DO UPDATE SET is_admin = true, is_disabled = false, email = coalesce(EXCLUDED.email, iam.app_user.email)
              RETURNING id", conn);
        cmd.Parameters.AddWithValue("i", issuer);
        cmd.Parameters.AddWithValue("s", subject);
        cmd.Parameters.AddWithValue("e", (object?)email ?? DBNull.Value);
        return (Guid)(await cmd.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// After a restore into a new identity project, points an existing user at their new login. Roles and history stay;
    /// the change is on the audit chain.
    /// </summary>
    /// <paramref name="user"/> is an email, the old login ID or the Ledg user ID: users added by ID have no email.
    public static async Task RelinkAsync(string connectionString, string user, string issuer, string subject, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand("UPDATE iam.app_user SET issuer = @i, subject = @s WHERE lower(email) = lower(@e) OR subject = @e OR id::text = lower(@e)", conn, tx);
        cmd.Parameters.AddWithValue("i", issuer);
        cmd.Parameters.AddWithValue("s", subject);
        cmd.Parameters.AddWithValue("e", user);
        var changed = await cmd.ExecuteNonQueryAsync(ct);
        if (changed != 1) throw new InvalidOperationException($"{changed} users match {user}; nothing was changed.");
        await tx.CommitAsync(ct);
    }
}

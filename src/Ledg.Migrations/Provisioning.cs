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
}

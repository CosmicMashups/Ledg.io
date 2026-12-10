using System.Security.Claims;
using System.Text.Json;
using Npgsql;

namespace Ledg.Api.Auth;

public enum LedgerAction { Read, Draft, DiscardDraft, Post, Reverse, ClosePeriod, ReopenPeriod }

public sealed record LedgUser(Guid Id, bool IsAdmin, IReadOnlyDictionary<Guid, IReadOnlySet<string>> Roles);

public static class Permissions
{
    // PLACEHOLDER matrix, to be confirmed with the CPA (segregation of duties).
    private static readonly Dictionary<LedgerAction, string[]> Allowed = new()
    {
        [LedgerAction.Read] = new[] { "viewer", "preparer", "approver" },
        [LedgerAction.Draft] = new[] { "preparer", "approver" },
        [LedgerAction.DiscardDraft] = new[] { "preparer", "approver" },
        [LedgerAction.Post] = new[] { "approver" },
        [LedgerAction.Reverse] = new[] { "approver" },
        [LedgerAction.ClosePeriod] = new[] { "approver" },
        [LedgerAction.ReopenPeriod] = new[] { "approver" },
    };

    public static bool RequiresMfa(LedgerAction a) => a is LedgerAction.Post or LedgerAction.Reverse or LedgerAction.ClosePeriod or LedgerAction.ReopenPeriod;

    public static bool Can(LedgUser user, Guid legalEntity, LedgerAction action)
        => user.Roles.TryGetValue(legalEntity, out var roles) && Allowed[action].Any(roles.Contains);

    /// <summary>True when the token is aal2 and its second factor was entered within <paramref name="maxAge"/>.</summary>
    public static bool HasRecentMfa(ClaimsPrincipal principal, DateTimeOffset now, TimeSpan maxAge)
    {
        if (principal.FindFirstValue("aal") != "aal2") return false;
        foreach (var claim in principal.FindAll("amr"))
        {
            try
            {
                using var doc = JsonDocument.Parse(claim.Value);
                var e = doc.RootElement;
                if (e.ValueKind == JsonValueKind.Object
                    && e.TryGetProperty("method", out var m) && m.GetString() is "totp" or "mfa/totp"
                    && e.TryGetProperty("timestamp", out var t) && t.TryGetInt64(out var seconds)
                    && now - DateTimeOffset.FromUnixTimeSeconds(seconds) <= maxAge)
                    return true;
            }
            catch (JsonException) { /* a plain-string amr entry carries no time */ }
        }
        return false;
    }

    /// <summary>Recent-MFA check using the configured window (default 12 hours).</summary>
    public static bool HasRecentMfa(HttpContext http)
        => HasRecentMfa(http.User, DateTimeOffset.UtcNow,
            TimeSpan.FromHours(http.RequestServices.GetRequiredService<IConfiguration>().GetValue("LEDG_MFA_MAX_AGE_HOURS", 12.0)));

    /// <summary>Looks the caller up in Ledg's own tables on every request, so disabling a user takes effect at once.</summary>
    public static async Task<LedgUser?> FindAsync(NpgsqlDataSource db, ClaimsPrincipal principal, CancellationToken ct)
    {
        var issuer = principal.FindFirstValue("iss");
        var subject = principal.FindFirstValue("sub");
        if (issuer is null || subject is null) return null;
        await using var cmd = db.CreateCommand(
            @"SELECT u.id, u.is_admin, m.legal_entity_id, m.role FROM iam.app_user u
              LEFT JOIN iam.membership m ON m.user_id = u.id
              WHERE u.issuer = @i AND u.subject = @s AND NOT u.is_disabled");
        cmd.Parameters.AddWithValue("i", issuer);
        cmd.Parameters.AddWithValue("s", subject);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        Guid? id = null; var admin = false;
        var roles = new Dictionary<Guid, HashSet<string>>();
        while (await r.ReadAsync(ct))
        {
            id = r.GetGuid(0); admin = r.GetBoolean(1);
            if (r.IsDBNull(2)) continue;
            if (!roles.TryGetValue(r.GetGuid(2), out var set)) roles[r.GetGuid(2)] = set = new();
            set.Add(r.GetString(3));
        }
        return id is null ? null : new LedgUser(id.Value, admin, roles.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value));
    }
}

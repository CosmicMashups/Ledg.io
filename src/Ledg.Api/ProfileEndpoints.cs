using Ledg.Api.Auth;
using Ledg.Api.Contracts;
using Npgsql;

namespace Ledg.Api;

public sealed record NewProfileEntry(string? Setting, DateOnly? EffectiveFrom, string? Value, string? Note);
public sealed record Withdrawal(string? Reason);
public sealed record NewFigures(int? FiscalYear, decimal? TotalAssets, decimal? TotalLiabilities, decimal? LandAmount, decimal? GrossSales,
    decimal? NetTaxableIncome, bool? IsFinal, string? Note);
public sealed record LocationDetails(string? Name, string? City, bool? IsHeadOffice, DateOnly? OpenedOn, DateOnly? ClosedOn);
public sealed record CompanyDates(DateOnly? RegisteredOn, DateOnly? OperationsBeganOn, DateOnly? ClosedOn);

/// <summary>Administrators change the profile; members of the company and administrators read it.</summary>
public static class ProfileEndpoints
{
    private const decimal MaxAmount = 1_000_000_000_000_000m;

    public static void MapProfile(this WebApplication app)
    {
        var profile = app.MapGroup("/api/entities/{entityId:guid}/profile").RequireAuthorization();

        profile.MapGet("", async (Guid entityId, DateOnly? on, HttpContext http, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
            var user = await Permissions.FindAsync(db, http.User, ct);
            if (user is null || !(user.IsAdmin || Permissions.Can(user, entityId, LedgerAction.Read))) return Results.StatusCode(403);
            // Philippine date, which has no daylight saving
            var at = on ?? DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
            var company = await Db.Query(db,
                "SELECT registered_on, operations_began_on, closed_on FROM gl.legal_entity WHERE id = @e", ct, ("e", entityId));
            if (company.Count == 0) return Results.NotFound();

            var entries = (await Db.Query(db,
                """
                SELECT p.id, p.setting, p.effective_from, p.value, p.note, p.saved_at, p.withdrawn_at, p.withdraw_reason,
                       (SELECT coalesce(u.email, u.subject) FROM iam.app_user u WHERE u.id::text = p.saved_by) AS saved_by,
                       p.id IN (SELECT DISTINCT ON (setting) id FROM gl.profile_entry
                                 WHERE legal_entity_id = @e AND withdrawn_at IS NULL AND effective_from <= @d
                                 ORDER BY setting, effective_from DESC, seq DESC) AS in_force
                  FROM gl.profile_entry p WHERE p.legal_entity_id = @e ORDER BY p.setting, p.effective_from DESC, p.seq DESC
                """, ct, ("e", entityId), ("d", at)))
                .Select(r => new ProfileEntry((Guid)r["id"]!, (string)r["setting"]!, (DateOnly)r["effective_from"]!, (string)r["value"]!,
                    (string?)r["note"], (string?)r["saved_by"], (DateTime)r["saved_at"]!, (DateTime?)r["withdrawn_at"],
                    (string?)r["withdraw_reason"], (bool)r["in_force"]!)).ToArray();

            var figures = (await Db.Query(db,
                """
                SELECT f.*, f.id IN (SELECT DISTINCT ON (fiscal_year) id FROM gl.yearly_figures
                                      WHERE legal_entity_id = @e AND withdrawn_at IS NULL ORDER BY fiscal_year, seq DESC) AS in_force
                  FROM gl.yearly_figures f WHERE f.legal_entity_id = @e ORDER BY f.fiscal_year DESC, f.seq DESC
                """, ct, ("e", entityId)))
                .Select(r => new FigureEntry((Guid)r["id"]!, (int)r["fiscal_year"]!, (decimal?)r["total_assets"], (decimal?)r["total_liabilities"],
                    (decimal?)r["land_amount"], (decimal?)r["gross_sales"], (decimal?)r["net_taxable_income"], (bool)r["is_final"]!,
                    (string?)r["note"], (DateTime)r["saved_at"]!, (DateTime?)r["withdrawn_at"], (string?)r["withdraw_reason"], (bool)r["in_force"]!)).ToArray();

            var locations = (await Db.Query(db,
                "SELECT id, name, city, is_head_office, opened_on, closed_on FROM gl.location WHERE legal_entity_id = @e ORDER BY is_head_office DESC, name",
                ct, ("e", entityId)))
                .Select(r => new Location((Guid)r["id"]!, (string)r["name"]!, (string)r["city"]!, (bool)r["is_head_office"]!,
                    (DateOnly?)r["opened_on"], (DateOnly?)r["closed_on"])).ToArray();

            var warnings = new List<string>();
            var tax = entries.FirstOrDefault(e => e.Setting == Profile.BusinessTax && e.InForce)?.Value;
            var sales = figures.FirstOrDefault(f => f.InForce && f.GrossSales is not null);
            if (tax != "vat" && sales?.GrossSales > Profile.VatThreshold)
                warnings.Add($"Gross sales for {sales.FiscalYear} are above 3,000,000 pesos and the company is not recorded as VAT-registered. Check whether it must register for VAT.");

            return Results.Ok(new CompanyProfile(at, Profile.Settings, entries, figures, locations, (DateOnly?)company[0]["registered_on"],
                (DateOnly?)company[0]["operations_began_on"], (DateOnly?)company[0]["closed_on"], warnings.ToArray()));
        });

        profile.MapPost("/entries", (Guid entityId, NewProfileEntry body, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            if (body.EffectiveFrom is not { } from || !Sensible(from)) return Bad("Give the date this took effect, from 1900 to 2999.");
            if (Profile.Accept(body.Setting ?? "", body.Value) is not { } value) return Bad("That value is not allowed for this setting.");
            return await Insert(c, tx, ct,
                """
                INSERT INTO gl.profile_entry (legal_entity_id, setting, effective_from, value, note, saved_by)
                VALUES (@e, @s, @f, @v, @n, current_setting('ledg.actor', true)) RETURNING id
                """, ("e", entityId), ("s", body.Setting), ("f", from), ("v", value), ("n", Blank(body.Note)));
        }));

        profile.MapPost("/entries/{id:guid}/withdraw", (Guid entityId, Guid id, Withdrawal body, HttpContext http, CancellationToken ct)
            => Withdraw("gl.profile_entry", entityId, id, body, http, ct));

        profile.MapPost("/figures", (Guid entityId, NewFigures body, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            if (body.FiscalYear is not (>= 1900 and <= 2999)) return Bad("Give the fiscal year, from 1900 to 2999.");
            if (body.IsFinal is null) return Bad("Say whether the figures are final.");
            decimal?[] amounts = [body.TotalAssets, body.TotalLiabilities, body.LandAmount, body.GrossSales];
            if (amounts.All(a => a is null) && body.NetTaxableIncome is null) return Bad("Give at least one amount.");
            if (amounts.Any(a => a < 0)) return Bad("Assets, liabilities, land and sales cannot be negative.");
            if (amounts.Append(body.NetTaxableIncome).Any(a => a is { } v && (Math.Abs(v) >= MaxAmount || decimal.Round(v, 2) != v)))
                return Bad("An amount has at most two decimals and 15 digits before them.");
            return await Insert(c, tx, ct,
                """
                INSERT INTO gl.yearly_figures (legal_entity_id, fiscal_year, total_assets, total_liabilities, land_amount, gross_sales,
                    net_taxable_income, is_final, note, saved_by)
                VALUES (@e, @y, @a, @l, @d, @s, @i, @f, @n, current_setting('ledg.actor', true)) RETURNING id
                """, ("e", entityId), ("y", body.FiscalYear), ("a", body.TotalAssets), ("l", body.TotalLiabilities), ("d", body.LandAmount),
                ("s", body.GrossSales), ("i", body.NetTaxableIncome), ("f", body.IsFinal), ("n", Blank(body.Note)));
        }));

        profile.MapPost("/figures/{id:guid}/withdraw", (Guid entityId, Guid id, Withdrawal body, HttpContext http, CancellationToken ct)
            => Withdraw("gl.yearly_figures", entityId, id, body, http, ct));

        profile.MapPost("/locations", (Guid entityId, LocationDetails body, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
            Check(body) ?? await Insert(c, tx, ct,
                "INSERT INTO gl.location (legal_entity_id, name, city, is_head_office, opened_on, closed_on) VALUES (@e, @n, @c, @h, @o, @x) RETURNING id",
                Values(entityId, body))));

        profile.MapPut("/locations/{id:guid}", (Guid entityId, Guid id, LocationDetails body, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            if (Check(body) is { } bad) return bad;
            await using var cmd = Db.Command(c, tx,
                "UPDATE gl.location SET name = @n, city = @c, is_head_office = @h, opened_on = @o, closed_on = @x WHERE id = @id AND legal_entity_id = @e",
                [.. Values(entityId, body), ("id", id)]);
            return await cmd.ExecuteNonQueryAsync(ct) == 0 ? Results.NotFound() : Results.Ok();
        }));

        // all three are sent; null clears
        profile.MapPut("/dates", (Guid entityId, CompanyDates body, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            DateOnly?[] dates = [body.RegisteredOn, body.OperationsBeganOn, body.ClosedOn];
            if (dates.Any(d => d is { } v && !Sensible(v))) return Bad("Dates run from 1900 to 2999.");
            if (body.ClosedOn < body.RegisteredOn || body.ClosedOn < body.OperationsBeganOn)
                return Bad("The closing date cannot be before registration or the start of operations.");
            await using var cmd = Db.Command(c, tx,
                "UPDATE gl.legal_entity SET registered_on = @r, operations_began_on = @o, closed_on = @x WHERE id = @e",
                ("r", body.RegisteredOn), ("o", body.OperationsBeganOn), ("x", body.ClosedOn), ("e", entityId));
            return await cmd.ExecuteNonQueryAsync(ct) == 0 ? Results.NotFound() : Results.Ok();
        }));
    }

    private static Task<IResult> Withdraw(string table, Guid entityId, Guid id, Withdrawal body, HttpContext http, CancellationToken ct)
        => Admin(http, ct, async (c, tx) =>
        {
            if (Blank(body.Reason) is not { } reason) return Bad("Give the reason for withdrawing it.");
            // the trigger refuses a second withdrawal
            await using var cmd = Db.Command(c, tx,
                $"UPDATE {table} SET withdrawn_at = clock_timestamp(), withdrawn_by = current_setting('ledg.actor', true), withdraw_reason = @r WHERE id = @id AND legal_entity_id = @e",
                ("r", reason), ("id", id), ("e", entityId));
            return await cmd.ExecuteNonQueryAsync(ct) == 0 ? Results.NotFound() : Results.Ok();
        });

    private static async Task<IResult> Admin(HttpContext http, CancellationToken ct, Func<NpgsqlConnection, NpgsqlTransaction, Task<IResult>> work)
        => await ConfigEndpoints.AdminUser(http, ct) is { } admin ? await Db.Write(http, admin.Id, work) : await ConfigEndpoints.Refused(http, ct);

    private static async Task<IResult> Insert(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct, string sql, params (string, object?)[] values)
    {
        await using var cmd = Db.Command(c, tx, sql, values);
        return Results.Ok(new { id = (Guid)(await cmd.ExecuteScalarAsync(ct))! });
    }

    private static IResult? Check(LocationDetails l)
        => Blank(l.Name) is null || Blank(l.City) is null ? Bad("Name and city are required.")
            : new[] { l.OpenedOn, l.ClosedOn }.Any(d => d is { } v && !Sensible(v)) ? Bad("Dates run from 1900 to 2999.")
            : l.ClosedOn < l.OpenedOn ? Bad("It cannot close before it opens.") : null;

    private static (string, object?)[] Values(Guid entityId, LocationDetails l)
        => [("e", entityId), ("n", l.Name!.Trim()), ("c", l.City!.Trim()), ("h", l.IsHeadOffice ?? false), ("o", l.OpenedOn), ("x", l.ClosedOn)];

    private static bool Sensible(DateOnly d) => d.Year is >= 1900 and <= 2999;
    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static IResult Bad(string detail) => Results.Problem(detail, statusCode: 400);
}

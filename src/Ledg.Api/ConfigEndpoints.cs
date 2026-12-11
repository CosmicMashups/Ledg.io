using System.Text.Json.Serialization;
using Ledg.Api.Auth;
using Npgsql;

namespace Ledg.Api;

public sealed record NewEntity(string LegalName, string FunctionalCurrency, string? TradeName, string? RegistrationNo);
public sealed record NewAccount(string Code, string Name, string AccountType, bool IsContra, Guid? ParentId, string? Description);
// parentId and description must be sent (null clears them): a missing field must not detach or erase
public sealed record AccountChange(string Name, bool? IsActive, [property: JsonRequired] Guid? ParentId, [property: JsonRequired] string? Description);
public sealed record NewFiscalYear(int? FiscalYear, DateOnly? StartDate);
public sealed record NewUser(string Subject, string? Email);
public sealed record DisabledChange(bool? Disabled);
public sealed record EntitySettings(bool? MakerChecker, string? RegisteredAddress, string? Tin, bool? VatRegistered);

public static class ConfigEndpoints
{
    private const int MaxImportBytes = 1_000_000;

    public static void MapConfiguration(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        api.MapGet("/entities", async (HttpContext http, CancellationToken ct) =>
        {
            if (await Caller(http, ct) is not { } user) return Results.StatusCode(403);
            return Results.Ok(await Db.Query(Source(http),
                "SELECT id, name AS \"legalName\", trade_name AS \"tradeName\", functional_currency AS \"functionalCurrency\", maker_checker AS \"makerChecker\", registered_address AS \"registeredAddress\", tin, vat_registered AS \"vatRegistered\" FROM gl.legal_entity WHERE @all OR id = ANY(@ids) ORDER BY name",
                ct, ("all", user.IsAdmin), ("ids", user.Roles.Keys.ToArray())));
        });

        api.MapPost("/entities", (NewEntity body, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            await using var cmd = Db.Command(c, tx, "SELECT gl.create_entity(@n, @c, @t, @r)",
                ("n", body.LegalName ?? ""), ("c", body.FunctionalCurrency ?? ""), ("t", body.TradeName), ("r", body.RegistrationNo));
            return Results.Ok(new { id = (Guid)(await cmd.ExecuteScalarAsync(ct))! });
        }, requireKey: true));

        var entity = api.MapGroup("/entities/{entityId:guid}");

        entity.MapPut("/settings", (Guid entityId, EntitySettings body, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            if (body is { MakerChecker: null, RegisteredAddress: null, Tin: null, VatRegistered: null })
                return Results.Problem("Send makerChecker, registeredAddress, tin or vatRegistered.", statusCode: 400);
            // only what is sent changes; a blank clears the text
            await using var cmd = Db.Command(c, tx,
                """
                UPDATE gl.legal_entity SET maker_checker = coalesce(@m, maker_checker), registered_address = CASE WHEN @a IS NULL THEN registered_address ELSE nullif(btrim(@a), '') END,
                       tin = CASE WHEN @t IS NULL THEN tin ELSE nullif(btrim(@t), '') END, vat_registered = coalesce(@v, vat_registered) WHERE id = @e
                """, ("e", entityId));
            void Optional(string name, NpgsqlTypes.NpgsqlDbType type, object? value) => cmd.Parameters.Add(new(name, type) { Value = value ?? DBNull.Value });
            Optional("m", NpgsqlTypes.NpgsqlDbType.Boolean, body.MakerChecker);
            Optional("a", NpgsqlTypes.NpgsqlDbType.Text, body.RegisteredAddress);
            Optional("t", NpgsqlTypes.NpgsqlDbType.Text, body.Tin);
            Optional("v", NpgsqlTypes.NpgsqlDbType.Boolean, body.VatRegistered);
            return await cmd.ExecuteNonQueryAsync(ct) == 0 ? Results.NotFound() : Results.Ok();
        }));

        entity.MapGet("/accounts", (Guid entityId, HttpContext http, CancellationToken ct) => Reader(http, entityId, ct,
            "SELECT id, code, name, account_type AS \"accountType\", normal_balance AS \"normalBalance\", is_contra AS \"isContra\", parent_id AS \"parentId\", is_active AS \"isActive\", description FROM gl.account WHERE legal_entity_id = @e ORDER BY code"));

        entity.MapPost("/accounts", (Guid entityId, NewAccount body, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            var id = await Insert(c, tx, entityId, (body.Code ?? "").Trim(), body.Name ?? "", body.AccountType ?? "", body.IsContra, body.ParentId, body.Description, ct);
            return Results.Ok(new { id });
        }));

        entity.MapPut("/accounts/{id:guid}", (Guid entityId, Guid id, AccountChange body, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            if (body.IsActive is null) return Results.Problem("isActive is required.", statusCode: 400);
            await using var cmd = Db.Command(c, tx,
                "UPDATE gl.account SET name = @n, is_active = @a, parent_id = @p, description = @d WHERE id = @id AND legal_entity_id = @e",
                ("n", body.Name ?? ""), ("a", body.IsActive), ("p", body.ParentId), ("d", body.Description), ("id", id), ("e", entityId));
            return await cmd.ExecuteNonQueryAsync(ct) == 0 ? Results.NotFound() : Results.Ok();
        }));

        entity.MapPost("/accounts/import", async (Guid entityId, bool? dryRun, HttpContext http, CancellationToken ct) =>
        {
            if (await AdminUser(http, ct) is not { } admin) return await Refused(http, ct);
            // read at most the limit, whatever the client declares
            var buffer = new char[MaxImportBytes + 1];
            using var reader = new StreamReader(http.Request.Body);
            var length = await reader.ReadBlockAsync(buffer, ct);
            if (length > MaxImportBytes) return Results.Problem("The file is too large.", statusCode: 413);

            var existing = (await Db.Query(Source(http), "SELECT lower(code) AS code FROM gl.account WHERE legal_entity_id = @e", ct, ("e", entityId)))
                .Select(r => (string)r["code"]!).ToHashSet();
            var (rows, errors) = AccountImport.Parse(new string(buffer, 0, length), existing);
            if (errors.Count == 0 && rows.Count == 0) errors.Add(new(1, "The file has no accounts."));
            if (errors.Count > 0) return Results.Json(new { errors }, statusCode: 400);

            // a preview runs the same inserts and rolls them back, so database rules are checked too
            return await Db.Write(http, admin.Id, async (c, tx) =>
            {
                foreach (var row in rows)
                {
                    Guid? parent = null;
                    if (row.ParentCode is not null)
                    {
                        await using var find = Db.Command(c, tx, "SELECT id FROM gl.account WHERE legal_entity_id = @e AND lower(code) = lower(@c)", ("e", entityId), ("c", row.ParentCode));
                        parent = (Guid?)await find.ExecuteScalarAsync(ct);
                    }
                    await Insert(c, tx, entityId, row.Code, row.Name, row.Type, row.Contra, parent, null, ct);
                }
                return Results.Ok(new { accounts = rows.Count, preview = dryRun == true });
            }, commit: dryRun != true);
        });

        entity.MapGet("/periods", (Guid entityId, HttpContext http, CancellationToken ct) => Reader(http, entityId, ct,
            "SELECT id, fiscal_year AS \"fiscalYear\", start_date AS \"startDate\", end_date AS \"endDate\", status FROM gl.accounting_period WHERE legal_entity_id = @e ORDER BY start_date"));

        entity.MapPost("/fiscal-years", (Guid entityId, NewFiscalYear body, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            if (body.FiscalYear is null || body.StartDate is null) return Results.Problem("fiscalYear and startDate are required.", statusCode: 400);
            if (body.StartDate.Value.Year is < 1900 or > 2999) return Results.Problem("startDate is out of range.", statusCode: 400);
            await using var cmd = Db.Command(c, tx, "SELECT gl.create_fiscal_year(@e, @y, @s)", ("e", entityId), ("y", body.FiscalYear.Value), ("s", body.StartDate.Value));
            await cmd.ExecuteNonQueryAsync(ct);
            return Results.Ok();
        }));

        // read on every screen, so no fresh second factor is asked for
        api.MapGet("/alarms", async (HttpContext http, IConfiguration config, CancellationToken ct) =>
            await Caller(http, ct) is not { IsAdmin: true } ? Results.StatusCode(403)
            : Results.Ok((await Ops.Alarms.Check(Source(http), config.GetValue("LEDG_DB_SIZE_LIMIT_MB", 500L) * 1048576, DateTimeOffset.UtcNow))
                .Select(a => new Contracts.AlarmNotice(a.Key, a.Text)).ToArray()));

        api.MapGet("/users", async (HttpContext http, CancellationToken ct) => await AdminUser(http, ct) is null
            ? await Refused(http, ct)
            : Results.Ok(await Db.Query(Source(http), "SELECT id, subject, email, is_admin AS \"isAdmin\", is_disabled AS \"isDisabled\" FROM iam.app_user ORDER BY created_at", ct)));

        api.MapPost("/users", (NewUser body, HttpContext http, IConfiguration config, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            var issuer = config["LEDG_AUTH_ISSUER"];
            if (string.IsNullOrWhiteSpace(body.Subject) || string.IsNullOrWhiteSpace(issuer)) return Results.Problem("A subject is required.", statusCode: 400);
            await using var cmd = Db.Command(c, tx, "INSERT INTO iam.app_user(issuer, subject, email) VALUES (@i, @s, @m) RETURNING id",
                ("i", issuer), ("s", body.Subject.Trim()), ("m", body.Email));
            return Results.Ok(new { id = (Guid)(await cmd.ExecuteScalarAsync(ct))! });
        }));

        api.MapPut("/users/{userId:guid}/disabled", async (Guid userId, DisabledChange body, HttpContext http, CancellationToken ct) =>
        {
            if (await AdminUser(http, ct) is not { } admin) return await Refused(http, ct);
            if (body.Disabled is null) return Results.Problem("disabled is required.", statusCode: 400);
            if (admin.Id == userId) return Results.Problem("You cannot disable your own account.", statusCode: 409);
            return await Db.Write(http, admin.Id, async (c, tx) =>
            {
                await using var cmd = Db.Command(c, tx, "UPDATE iam.app_user SET is_disabled = @d WHERE id = @u", ("d", body.Disabled.Value), ("u", userId));
                return await cmd.ExecuteNonQueryAsync(ct) == 0 ? Results.NotFound() : Results.Ok();
            });
        });

        entity.MapGet("/members", async (Guid entityId, HttpContext http, CancellationToken ct) => await AdminUser(http, ct) is null
            ? await Refused(http, ct)
            : Results.Ok(await Db.Query(Source(http),
                "SELECT m.user_id AS \"userId\", u.email, m.role FROM iam.membership m JOIN iam.app_user u ON u.id = m.user_id WHERE m.legal_entity_id = @e ORDER BY u.email, m.role",
                ct, ("e", entityId))));

        entity.MapPut("/members/{userId:guid}/{role}", (Guid entityId, Guid userId, string role, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            await using var cmd = Db.Command(c, tx, "INSERT INTO iam.membership(user_id, legal_entity_id, role) VALUES (@u, @e, @r) ON CONFLICT DO NOTHING",
                ("u", userId), ("e", entityId), ("r", role));
            await cmd.ExecuteNonQueryAsync(ct);
            return Results.Ok();
        }));

        entity.MapDelete("/members/{userId:guid}/{role}", (Guid entityId, Guid userId, string role, HttpContext http, CancellationToken ct) => Admin(http, ct, async (c, tx) =>
        {
            await using var cmd = Db.Command(c, tx, "DELETE FROM iam.membership WHERE user_id = @u AND legal_entity_id = @e AND role = @r",
                ("u", userId), ("e", entityId), ("r", role));
            return await cmd.ExecuteNonQueryAsync(ct) == 0 ? Results.NotFound() : Results.Ok();
        }));
    }

    private static NpgsqlDataSource Source(HttpContext http) => http.RequestServices.GetRequiredService<NpgsqlDataSource>();

    private static Task<LedgUser?> Caller(HttpContext http, CancellationToken ct) => Permissions.FindAsync(Source(http), http.User, ct);

    /// <summary>Configuration is for the deployment administrator with a recent second factor.</summary>
    internal static async Task<LedgUser?> AdminUser(HttpContext http, CancellationToken ct)
    {
        var user = await Caller(http, ct);
        return user is { IsAdmin: true } && Permissions.HasRecentMfa(http) ? user : null;
    }

    /// <summary>An administrator whose code is too old is told to give it again.</summary>
    internal static async Task<IResult> Refused(HttpContext http, CancellationToken ct)
        => await Caller(http, ct) is { IsAdmin: true }
            ? Results.Problem("Sign in again with your second factor.", statusCode: 403, title: "mfa_required")
            : Results.StatusCode(403);

    private static async Task<IResult> Admin(HttpContext http, CancellationToken ct, Func<NpgsqlConnection, NpgsqlTransaction, Task<IResult>> work, bool requireKey = false)
        => await AdminUser(http, ct) is { } admin ? await Db.Write(http, admin.Id, work, requireKey: requireKey) : await Refused(http, ct);

    private static async Task<IResult> Reader(HttpContext http, Guid entityId, CancellationToken ct, string sql)
    {
        var user = await Caller(http, ct);
        if (user is null || !(user.IsAdmin || Permissions.Can(user, entityId, LedgerAction.Read))) return Results.StatusCode(403);
        return Results.Ok(await Db.Query(Source(http), sql, ct, ("e", entityId)));
    }

    private static async Task<Guid> Insert(NpgsqlConnection c, NpgsqlTransaction tx, Guid entityId, string code, string name, string type,
        bool contra, Guid? parent, string? description, CancellationToken ct)
    {
        await using var cmd = Db.Command(c, tx,
            "INSERT INTO gl.account(legal_entity_id, code, name, account_type, is_contra, parent_id, description) VALUES (@e,@c,@n,@t,@x,@p,@d) RETURNING id",
            ("e", entityId), ("c", code), ("n", name), ("t", type), ("x", contra), ("p", parent), ("d", description));
        return (Guid)(await cmd.ExecuteScalarAsync(ct))!;
    }
}

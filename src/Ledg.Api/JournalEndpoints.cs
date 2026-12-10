using System.Text.Json;
using System.Text.Json.Serialization;
using Ledg.Api.Auth;
using Npgsql;
using NpgsqlTypes;

namespace Ledg.Api;

public sealed record LineInput(Guid? AccountId, decimal Debit, decimal Credit, string? Currency, decimal? Rate, bool IsRounding);
public sealed record ReferenceInput(string? System, string? Id, string? Label);
public sealed record NewJournal(DateOnly? AccountingDate, string? Description, string? SourceSystem, string? SourceId, string? EventType,
    ReferenceInput[]? References, LineInput[]? Lines);
// everything must be sent: an edit replaces the draft, so a missing field must not erase it
public sealed record JournalEdit([property: JsonRequired] int Version, [property: JsonRequired] DateOnly AccountingDate,
    [property: JsonRequired] string? Description, [property: JsonRequired] ReferenceInput[] References, [property: JsonRequired] LineInput[] Lines);

public static class JournalEndpoints
{
    private const int MaxLines = 1000, MaxReferences = 100, MaxDescription = 1000, MaxText = 200;

    public static void MapJournals(this WebApplication app)
    {
        var entity = app.MapGroup("/api/entities/{entityId:guid}").RequireAuthorization();

        entity.MapPost("/journals", (Guid entityId, NewJournal body, HttpContext http, CancellationToken ct) =>
        {
            if (body.AccountingDate is not { } date) return Task.FromResult(Bad("accountingDate is required."));
            string?[] key = [body.SourceSystem, body.SourceId, body.EventType];
            if (key.Any(k => k is not null) && key.Any(k => string.IsNullOrWhiteSpace(k) || k.Length > MaxText))
                return Task.FromResult(Bad($"sourceSystem, sourceId and eventType go together: send all three (at most {MaxText} characters) or none."));
            return Save(http, entityId, null, 0, date, body.Description, body.SourceSystem, body.SourceId, body.EventType,
                body.References ?? [], body.Lines, ct);
        });

        entity.MapPut("/journals/{id:guid}", (Guid entityId, Guid id, JournalEdit body, HttpContext http, CancellationToken ct) =>
            Save(http, entityId, id, body.Version, body.AccountingDate, body.Description, null, null, null, body.References, body.Lines, ct));

        // drafts first, then newest accounting date
        entity.MapGet("/journals", async (Guid entityId, string? status, DateOnly? from, DateOnly? to, string? q, int? page, int? pageSize,
            HttpContext http, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
            if (await Reader(db, http, entityId, ct) is null) return Results.StatusCode(403);
            if (status is not (null or "draft" or "posted")) return Bad("status is draft or posted.");
            if (from > to) return Bad("from is after to.");
            if (q?.Length > MaxText) return Bad($"A search has at most {MaxText} characters.");
            if (ReportEndpoints.Paging(page, pageSize) is not { } paging) return Bad("page starts at 1; pageSize is 1 to 500.");

            // only the filters sent are added, so no parameter is untyped
            var where = "j.legal_entity_id = @e";
            var ps = new List<(string, object?)> { ("e", entityId) };
            void Filter(string sql, string name, object value) { where += " AND " + sql; ps.Add((name, value)); }
            if (status is not null) Filter("j.status = @st", "st", status);
            if (from is { } f) Filter("j.accounting_date >= @from", "from", f);
            if (to is { } t) Filter("j.accounting_date <= @to", "to", t);
            if (!string.IsNullOrWhiteSpace(q))
                // strpos, not LIKE: what the user types is never a pattern
                Filter("(strpos(lower(coalesce(j.description, '')), lower(@q)) > 0 OR strpos(lower(coalesce(j.source_id, '')), lower(@q)) > 0 OR j.journal_number::text = @q)", "q", q.Trim());

            var total = (await Db.Query(db, $"SELECT count(*) AS n FROM gl.journal j WHERE {where}", ct, [.. ps]))[0]["n"];
            var journals = await Db.Query(db,
                $"""
                SELECT j.id, j.status, j.accounting_date AS "accountingDate", j.journal_number AS "journalNumber", j.description,
                       j.source_system AS "sourceSystem", j.source_id AS "sourceId", j.reverses_journal_id AS "reversesJournalId",
                       j.corrects_journal_id AS "correctsJournalId", u.email AS "createdByEmail",
                       EXISTS (SELECT 1 FROM gl.journal r WHERE r.reverses_journal_id = j.id AND r.status = 'posted') AS reversed,
                       (SELECT coalesce(sum(func_debit), 0) FROM gl.journal_line l WHERE l.journal_id = j.id) AS amount
                  FROM gl.journal j LEFT JOIN iam.app_user u ON u.id::text = j.created_by
                 WHERE {where}
                 ORDER BY j.status = 'posted', j.accounting_date DESC, j.journal_number DESC, j.id
                 LIMIT @n OFFSET @o
                """, ct, [.. ps, ("n", paging.Size), ("o", paging.Offset)]);
            return Results.Ok(new { total, page = paging.Page, pageSize = paging.Size, journals });
        });

        entity.MapGet("/journals/{id:guid}", async (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
            if (await Reader(db, http, entityId, ct) is null) return Results.StatusCode(403);
            var rows = await Db.Query(db,
                """
                SELECT id, status, version, accounting_date AS "accountingDate", description, journal_number AS "journalNumber",
                       source_system AS "sourceSystem", source_id AS "sourceId", event_type AS "eventType",
                       reverses_journal_id AS "reversesJournalId", corrects_journal_id AS "correctsJournalId",
                       created_by AS "createdBy", posted_at AS "postedAt"
                  FROM gl.journal WHERE id = @id AND legal_entity_id = @e
                """, ct, ("id", id), ("e", entityId));
            if (rows.Count == 0) return Results.NotFound();
            var journal = rows[0];
            journal["lines"] = await Db.Query(db,
                """
                SELECT line_no AS "lineNo", account_id AS "accountId", txn_currency AS currency, 
                       -- the names a save takes; a rounding line is saved with its functional amount
                       CASE WHEN is_rounding THEN func_debit ELSE txn_debit END AS debit,
                       CASE WHEN is_rounding THEN func_credit ELSE txn_credit END AS credit,
                       rate, func_debit AS "funcDebit", func_credit AS "funcCredit", is_rounding AS "isRounding"
                  FROM gl.journal_line WHERE journal_id = @id ORDER BY line_no
                """, ct, ("id", id));
            journal["references"] = await Db.Query(db,
                "SELECT system, external_id AS id, label FROM gl.journal_reference WHERE journal_id = @id ORDER BY system, external_id", ct, ("id", id));
            journal["attachments"] = await Db.Query(db,
                """
                SELECT id, file_name AS "fileName", content_type AS "contentType", size_bytes AS size, encode(sha256, 'hex') AS sha256,
                       status, uploaded_by AS "uploadedBy", attached_at AS "attachedAt"
                  FROM gl.attachment WHERE journal_id = @id ORDER BY file_name, id
                """, ct, ("id", id));
            return Results.Ok(journal);
        });

        // E2: read-only, so it needs neither a key nor a second factor
        entity.MapGet("/journals/{id:guid}/preflight", async (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
            if (await Reader(db, http, entityId, ct) is not { } user) return Results.StatusCode(403);
            return await Db.Write(http, user.Id, async (c, tx) =>
            {
                await using (var find = Db.Command(c, tx, "SELECT 1 FROM gl.journal WHERE id = @id AND legal_entity_id = @e AND status = 'draft'", ("id", id), ("e", entityId)))
                    if (await find.ExecuteScalarAsync(ct) is null) return Results.NotFound();
                var faults = new List<object>();
                await using var cmd = Db.Command(c, tx, "SELECT code, message FROM gl.preflight_journal(@id)", ("id", id));
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) faults.Add(new { code = r.GetString(0), message = r.GetString(1) });
                return Results.Ok(new { faults });
            }, commit: false);
        });

        // E3: reversal and replacement draft, together or not at all
        entity.MapPost("/journals/{id:guid}/correct", (Guid entityId, Guid id, DateOnly date, HttpContext http, CancellationToken ct) =>
            LedgerEndpoints.Write(http, entityId, LedgerAction.Reverse, "journal", id, async (c, tx) =>
            {
                await using var cmd = Db.Command(c, tx, "SELECT reversal_id, draft_id FROM gl.correct_journal(@id, @d)", ("id", id), ("d", date));
                await using var r = await cmd.ExecuteReaderAsync(ct);
                await r.ReadAsync(ct);
                return Results.Ok(new { reversalId = r.GetGuid(0), draftId = r.GetGuid(1) });
            }, requireKey: true));

        // E1: the stored chains, optionally against digests held outside the database
        entity.MapGet("/verify", async (Guid entityId, long? ledgerSeq, string? ledgerHash, long? auditSeq, string? auditHash, bool? content, HttpContext http, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
            if (await Reader(db, http, entityId, ct) is null) return Results.StatusCode(403);
            if (ledgerSeq == 0 && ledgerHash is null) ledgerSeq = null;   // the digest of a ledger with nothing posted
            byte[]? ledger, audit;
            try
            {
                ledger = ledgerHash is null ? null : Convert.FromHexString(ledgerHash);
                audit = auditHash is null ? null : Convert.FromHexString(auditHash);
            }
            catch (FormatException) { return Bad("A hash is not hexadecimal."); }
            if (ledgerSeq is null != ledger is null || auditSeq is null != audit is null) return Bad("Send each sequence together with its hash.");

            await using var cmd = db.CreateCommand(
                "SELECT gl.verify_chain(l.id, @ls, @lh), gl.verify_audit(@as, @ah), gl.verify_attachments(l.legal_entity_id) FROM gl.ledger l WHERE l.legal_entity_id = @e AND l.is_leading");
            cmd.Parameters.AddWithValue("e", entityId);
            cmd.Parameters.Add(new("ls", NpgsqlDbType.Bigint) { Value = (object?)ledgerSeq ?? DBNull.Value });
            cmd.Parameters.Add(new("lh", NpgsqlDbType.Bytea) { Value = (object?)ledger ?? DBNull.Value });
            cmd.Parameters.Add(new("as", NpgsqlDbType.Bigint) { Value = (object?)auditSeq ?? DBNull.Value });
            cmd.Parameters.Add(new("ah", NpgsqlDbType.Bytea) { Value = (object?)audit ?? DBNull.Value });
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return Results.NotFound();
            var (ledgerState, auditState, documents) = (r.GetString(0), r.GetString(1), r.GetString(2));
            IResult Answer(string files) => Results.Ok(new { ledger = ledgerState, audit = auditState, documents = files });
            // content=true also reads every stored file and compares its hash; slow when there are many
            return content == true && documents == "OK" ? await DocumentEndpoints.VerifyContent(http, db, entityId, Answer, ct) : Answer(documents);
        });
    }

    private static IResult Bad(string detail) => Results.Problem(detail, statusCode: 400);

    /// <summary>Any member of the entity, or the administrator.</summary>
    internal static async Task<LedgUser?> Reader(NpgsqlDataSource db, HttpContext http, Guid entityId, CancellationToken ct)
        => await Permissions.FindAsync(db, http.User, ct) is { } user && (user.IsAdmin || Permissions.Can(user, entityId, LedgerAction.Read)) ? user : null;

    private static Task<IResult> Save(HttpContext http, Guid entityId, Guid? id, int version, DateOnly date, string? description,
        string? sourceSystem, string? sourceId, string? eventType, ReferenceInput[]? references, LineInput[]? lines, CancellationToken ct)
    {
        if (lines is null || references is null) return Task.FromResult(Bad("lines and references are required."));
        if (lines.Length > MaxLines || references.Length > MaxReferences)
            return Task.FromResult(Bad($"A journal has at most {MaxLines} lines and {MaxReferences} references."));
        if (references.Any(r => r is null || string.IsNullOrWhiteSpace(r.System) || string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Label)))
            return Task.FromResult(Bad("Each reference needs system, id and label."));
        if (references.Any(r => r.System!.Length > MaxText || r.Id!.Length > MaxText || r.Label!.Length > MaxText) || description?.Length > MaxDescription)
            return Task.FromResult(Bad($"A description has at most {MaxDescription} characters, a reference field {MaxText}."));
        if (references.DistinctBy(r => (r.System, r.Id)).Count() != references.Length)
            return Task.FromResult(Bad("The same reference is listed twice."));

        var rows = new List<object>(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            if (Row(lines[i], out var row) is { } fault) return Task.FromResult(Bad($"Line {i + 1}: {fault}"));
            rows.Add(row!);
        }

        // a draft create must be keyed: a blind retry would make a second journal. An edit is guarded by its version.
        return LedgerEndpoints.Write(http, entityId, LedgerAction.Draft, "journal", id, async (c, tx) =>
        {
            // without a rate a foreign amount would be booked 1 for 1
            var unrated = lines.Where(l => l is { IsRounding: false, Rate: null, Currency: not null }).Select(l => l.Currency).ToArray();
            if (unrated.Length > 0)
            {
                await using var find = Db.Command(c, tx, "SELECT functional_currency FROM gl.legal_entity WHERE id = @e", ("e", entityId));
                var functional = (string)(await find.ExecuteScalarAsync(ct))!;
                if (unrated.Any(code => code != functional)) return Bad("A line in a foreign currency needs a rate.");
            }
            await using var cmd = Db.Command(c, tx, "SELECT gl.save_draft(@id, @e, @v, @d, @desc, @ss, @sid, @et, @lines, @refs)",
                ("e", entityId), ("v", version), ("d", date));
            void Text(string name, string? value) => cmd.Parameters.Add(new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value });
            cmd.Parameters.Add(new("id", NpgsqlDbType.Uuid) { Value = (object?)id ?? DBNull.Value });
            Text("desc", description);
            Text("ss", sourceSystem);
            Text("sid", sourceId);
            Text("et", eventType);
            cmd.Parameters.Add(new("lines", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(rows) });
            cmd.Parameters.Add(new("refs", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(references, new JsonSerializerOptions(JsonSerializerDefaults.Web)) });
            return Results.Ok(new { id = (Guid)(await cmd.ExecuteScalarAsync(ct))! });
        }, requireKey: id is null);
    }

    /// <summary>Checks one line and works out its functional amounts. Returns what is wrong, or null.</summary>
    private static string? Row(LineInput? line, out object? row)
    {
        row = null;
        if (line?.AccountId is null) return "accountId is required.";
        var (debit, credit, rate) = (line.Debit, line.Credit, line.Rate ?? 1m);
        // the columns would silently round extra decimals, so refuse them
        if (debit < 0 || credit < 0 || (debit == 0) == (credit == 0)) return "exactly one of debit and credit must be a positive amount.";
        if (Math.Max(debit, credit) >= 1_000_000_000_000m || debit != Math.Round(debit, 4) || credit != Math.Round(credit, 4))
            return "an amount is too large or has more than 4 decimal places.";
        if (rate <= 0 || rate >= 1_000_000_000m || rate != Math.Round(rate, 8)) return "the rate is not valid.";
        if (line.Currency is { } code && (code.Length != 3 || !code.All(char.IsAsciiLetterUpper))) return "currency must be a 3-letter upper-case code.";

        // PLACEHOLDER: translated amounts round to 2 places (PHP). A rounding line carries functional amounts only.
        decimal Translate(decimal amount) => rate == 1 ? amount : Math.Round(amount * rate, 2, MidpointRounding.AwayFromZero);
        if (!line.IsRounding && Translate(debit + credit) == 0) return "the amount translates to zero.";
        row = new
        {
            accountId = line.AccountId, currency = line.Currency, rate = line.IsRounding ? 1m : rate, isRounding = line.IsRounding,
            txnDebit = line.IsRounding ? 0 : debit, txnCredit = line.IsRounding ? 0 : credit,
            funcDebit = line.IsRounding ? debit : Translate(debit), funcCredit = line.IsRounding ? credit : Translate(credit),
        };
        return null;
    }
}

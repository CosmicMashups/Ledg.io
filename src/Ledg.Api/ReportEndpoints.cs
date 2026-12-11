using System.Globalization;
using Npgsql;

namespace Ledg.Api;

/// <summary>
/// S5 reports. Only posted lines have a chain_seq, so "chain_seq &lt;= asOf" both leaves drafts out and makes a report
/// repeatable. Balances are signed: debit positive, credit negative.
/// </summary>
public static class ReportEndpoints
{
    // PLACEHOLDER (accountant to confirm): income and expense start at zero each fiscal year; earlier years' result is
    // shown as "unclosed earnings" because year-end close is not built.
    private const string ProfitAndLoss = "a.account_type IN ('revenue','expense')";
    private const int MaxPageSize = 500, DefaultExportRows = 20_000;
    private static readonly string[] AccountTypes = ["asset", "liability", "equity", "revenue", "expense"];

    private sealed record Ledger(NpgsqlDataSource Db, Guid Entity, Guid Id, string Name, string? RegistrationNo, string Currency, long Head,
        string? Address, string? Tin, string User, List<(DateOnly From, bool Vat)> TaxStatus);
    private sealed record Balance(Guid AccountId, string Code, string Name, string AccountType, bool IsProfitAndLoss, decimal Prior, decimal Opening, decimal Debit, decimal Credit);

    public static void MapReports(this WebApplication app)
    {
        var reports = app.MapGroup("/api/entities/{entityId:guid}/reports").RequireAuthorization();

        reports.MapGet("/trial-balance", (Guid entityId, Guid periodId, long? asOf, HttpContext http, CancellationToken ct) =>
            Run(http, entityId, asOf, ct, async (ledger, at) =>
            {
                if (await TrialBalance(ledger, periodId, at, ct) is not { } tb) return Results.NotFound();
                var unclosed = tb.Unclosed;
                return Results.Ok(new
                {
                    asOf = at, periodId, from = tb.From, to = tb.To, currency = ledger.Currency,
                    unclosedEarnings = unclosed,
                    rows = tb.Rows.Select(r => new
                    {
                        accountId = r.AccountId, code = r.Code, name = r.Name, accountType = r.AccountType,
                        openingBalance = r.Opening, debit = r.Debit, credit = r.Credit, closingBalance = r.Opening + r.Debit - r.Credit,
                    }),
                    // closing balances, debit positive; unclosed earnings are shown apart
                    totalsByType = AccountTypes.ToDictionary(t => t, t => tb.Rows.Where(r => r.AccountType == t).Sum(r => r.Opening + r.Debit - r.Credit)),
                    totals = new
                    {
                        openingBalance = tb.Rows.Sum(r => r.Opening) + unclosed,
                        debit = tb.Rows.Sum(r => r.Debit), credit = tb.Rows.Sum(r => r.Credit),
                        closingBalance = tb.Rows.Sum(r => r.Opening + r.Debit - r.Credit) + unclosed,
                    },
                });
            }));

        reports.MapGet("/general-ledger", (Guid entityId, Guid accountId, DateOnly from, DateOnly to, long? asOf, int? page, int? pageSize,
            HttpContext http, CancellationToken ct) => Run(http, entityId, asOf, ct, async (ledger, at) =>
        {
            if (from > to) return Bad("from is after to.");
            if (Paging(page, pageSize) is not { } paging) return Bad($"page starts at 1; pageSize is 1 to {MaxPageSize}.");
            var account = await Db.Query(ledger.Db, "SELECT code, name, account_type IN ('revenue','expense') AS pl FROM gl.account WHERE id = @a AND legal_entity_id = @e",
                ct, ("a", accountId), ("e", entityId));
            if (account.Count == 0) return Results.NotFound();
            var yearStart = await YearStart(ledger, from, ct);
            var isProfitAndLoss = (bool)account[0]["pl"]!;
            if (isProfitAndLoss && !await WithinOneYear(ledger, from, to, ct)) return BadYears();

            const string where = "legal_entity_id = @e AND ledger_id = @l AND account_id = @a AND chain_seq <= @s";
            (string, object?)[] key = [("e", entityId), ("l", ledger.Id), ("a", accountId), ("s", at), ("from", from), ("to", to)];
            var sums = (await Db.Query(ledger.Db,
                $"""
                SELECT coalesce(sum(func_debit - func_credit) FILTER (WHERE accounting_date < @from AND accounting_date >= @fy), 0) AS opening,
                       coalesce(sum(func_debit) FILTER (WHERE accounting_date >= @from), 0) AS debit,
                       coalesce(sum(func_credit) FILTER (WHERE accounting_date >= @from), 0) AS credit,
                       count(*) FILTER (WHERE accounting_date >= @from) AS total
                  FROM gl.journal_line WHERE {where} AND accounting_date <= @to
                """, ct, [.. key, ("fy", isProfitAndLoss && yearStart is { } y ? y : DateOnly.MinValue)]))[0];
            var (opening, debit, credit) = ((decimal)sums["opening"]!, (decimal)sums["debit"]!, (decimal)sums["credit"]!);
            var rows = await Db.Query(ledger.Db,
                $"""
                SELECT p.journal_id AS "journalId", j.journal_number AS "journalNumber", p.accounting_date AS date, j.description,
                       p.line_no AS "lineNo", j.source_system AS "sourceSystem", j.source_id AS "sourceId",
                       p.func_debit AS debit, p.func_credit AS credit, p.balance
                  FROM (SELECT journal_id, accounting_date, chain_seq, line_no, func_debit, func_credit,
                               @opening + sum(func_debit - func_credit) OVER (ORDER BY accounting_date, chain_seq, line_no) AS balance
                          FROM gl.journal_line WHERE {where} AND accounting_date BETWEEN @from AND @to
                         ORDER BY accounting_date, chain_seq, line_no LIMIT @n OFFSET @o) p
                  JOIN gl.journal j ON j.id = p.journal_id
                 ORDER BY p.accounting_date, p.chain_seq, p.line_no
                """, ct, [.. key, ("opening", opening), ("n", paging.Size), ("o", paging.Offset)]);
            return Results.Ok(new
            {
                asOf = at, accountId, code = account[0]["code"], name = account[0]["name"], from, to, currency = ledger.Currency,
                openingBalance = opening, debit, credit, closingBalance = opening + debit - credit,
                total = sums["total"], page = paging.Page, pageSize = paging.Size, rows,
            });
        }));

        // without closeId, the latest close at or before asOf; closeId repeats an answer when two closes share a sequence
        reports.MapGet("/changes-since-close", (Guid entityId, long? asOf, long? closeId, int? page, int? pageSize, HttpContext http, CancellationToken ct) =>
            Run(http, entityId, asOf, ct, async (ledger, at) =>
            {
                if (Paging(page, pageSize) is not { } paging) return Bad($"page starts at 1; pageSize is 1 to {MaxPageSize}.");
                var close = (await Db.Query(ledger.Db,
                    "SELECT id, period_id AS \"periodId\", closed_at AS \"closedAt\", ledger_seq AS \"asOf\" FROM gl.period_close WHERE ledger_id = @l AND CASE WHEN @any THEN ledger_seq <= @s ELSE id = @c END ORDER BY id DESC LIMIT 1",
                    ct, ("l", ledger.Id), ("any", closeId is null), ("c", closeId ?? 0), ("s", at))).FirstOrDefault();
                if (close is null && closeId is not null) return Results.NotFound();
                var since = close is null ? at : (long)close["asOf"]!;   // no recorded close: nothing to compare with
                (string, object?)[] key = [("l", ledger.Id), ("since", since), ("s", at)];
                const string where = "j.ledger_id = @l AND j.chain_seq > @since AND j.chain_seq <= @s";
                var total = (await Db.Query(ledger.Db, $"SELECT count(*) AS n FROM gl.journal j WHERE {where}", ct, key))[0]["n"];
                var journals = await Db.Query(ledger.Db,
                    $"""
                    SELECT j.id AS "journalId", j.journal_number AS "journalNumber", j.accounting_date AS date, j.posted_at AS "postedAt",
                           j.description, j.reverses_journal_id AS "reversesJournalId",
                           (SELECT sum(func_debit) FROM gl.journal_line l WHERE l.journal_id = j.id) AS amount
                      FROM gl.journal j WHERE {where} ORDER BY j.chain_seq LIMIT @n OFFSET @o
                    """, ct, [.. key, ("n", paging.Size), ("o", paging.Offset)]);
                return Results.Ok(new { asOf = at, lastClose = close, total, page = paging.Page, pageSize = paging.Size, journals });
            }));

        reports.MapGet("/trial-balance/export", (Guid entityId, Guid periodId, long? asOf, string? format, HttpContext http, CancellationToken ct) =>
            Run(http, entityId, asOf, ct, async (ledger, at) =>
            {
                if (!ReportFile.Knows(format)) return BadFormat();
                if (await TrialBalance(ledger, periodId, at, ct) is not { } tb) return Results.NotFound();
                var rows = tb.Rows.Select(r => new object?[] { r.Code, r.Name, r.Opening, r.Debit, r.Credit, r.Opening + r.Debit - r.Credit }).ToList();
                if (tb.Unclosed != 0) rows.Add(["", "Unclosed earnings (calculated)", tb.Unclosed, 0m, 0m, tb.Unclosed]);
                rows.Add(["", "Total", rows.Sum(r => (decimal)r[2]!), rows.Sum(r => (decimal)r[3]!), rows.Sum(r => (decimal)r[4]!), rows.Sum(r => (decimal)r[5]!)]);
                return ReportFile.Result(format!, "trial-balance", Sheet(ledger, "Trial balance", tb.From, tb.To, "As of sequence", at,
                    ["Account Code", "Account Title", "Opening", "Debit", "Credit", "Closing"], rows));
            }));

        reports.MapGet("/books/general-journal", (Guid entityId, DateOnly from, DateOnly to, long? asOf, string? format, HttpContext http, CancellationToken ct) =>
            Run(http, entityId, asOf, ct, async (ledger, at) =>
            {
                if (!ReportFile.Knows(format)) return BadFormat();
                if (from > to) return Bad("from is after to.");
                var max = MaxRows(http);
                var lines = await Db.Query(ledger.Db,
                    """
                    SELECT l.accounting_date AS date, j.series || '-' || j.journal_number AS number, a.code, a.name, j.description,
                           l.func_debit AS debit, l.func_credit AS credit, concat_ws(' ', j.source_system, j.source_id) AS source
                      FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id JOIN gl.account a ON a.id = l.account_id
                     WHERE l.legal_entity_id = @e AND l.ledger_id = @l AND l.chain_seq <= @s AND l.accounting_date BETWEEN @from AND @to
                     ORDER BY l.accounting_date, l.chain_seq, l.line_no LIMIT @n
                    """, ct, ("e", entityId), ("l", ledger.Id), ("s", at), ("from", from), ("to", to), ("n", max + 1));
                if (lines.Count > max) return TooLarge(max);
                var rows = lines.Select(r => new[] { r["date"], r["number"], r["code"], r["name"], r["description"], r["debit"], r["credit"], r["source"] }).ToList();
                rows.Add([null, null, null, "Total", null, lines.Sum(r => (decimal)r["debit"]!), lines.Sum(r => (decimal)r["credit"]!), null]);
                return ReportFile.Result(format!, "general-journal", Sheet(ledger, "General journal", from, to, "As of sequence", at,
                    ["Date", "Reference", "Account Code", "Account Title", "Brief Description/Explanation", "Debit", "Credit", "Source"], rows));
            }));

        reports.MapGet("/books/general-ledger", (Guid entityId, DateOnly from, DateOnly to, long? asOf, string? format, HttpContext http, CancellationToken ct) =>
            Run(http, entityId, asOf, ct, async (ledger, at) =>
            {
                if (!ReportFile.Knows(format)) return BadFormat();
                if (from > to) return Bad("from is after to.");
                if (!await WithinOneYear(ledger, from, to, ct)) return BadYears();
                var yearStart = await YearStart(ledger, from, ct);
                var max = MaxRows(http);
                var lines = await Db.Query(ledger.Db,
                    """
                    SELECT l.account_id AS account, l.accounting_date AS date, j.series || '-' || j.journal_number AS number, j.description,
                           l.func_debit AS debit, l.func_credit AS credit
                      FROM gl.journal_line l JOIN gl.journal j ON j.id = l.journal_id JOIN gl.account a ON a.id = l.account_id
                     WHERE l.legal_entity_id = @e AND l.ledger_id = @l AND l.chain_seq <= @s AND l.accounting_date BETWEEN @from AND @to
                     ORDER BY a.code, l.accounting_date, l.chain_seq, l.line_no LIMIT @n
                    """, ct, ("e", entityId), ("l", ledger.Id), ("s", at), ("from", from), ("to", to), ("n", max + 1));
                if (lines.Count > max) return TooLarge(max);
                var byAccount = lines.ToLookup(r => (Guid)r["account"]!);
                var rows = new List<object?[]>();
                foreach (var b in await Balances(ledger, yearStart ?? DateOnly.MinValue, from, to, at, ct))
                {
                    if (b.Opening == 0 && !byAccount.Contains(b.AccountId)) continue;
                    var balance = b.Opening;
                    rows.Add([b.Code, b.Name, null, null, "Opening balance", null, null, balance]);
                    foreach (var r in byAccount[b.AccountId])
                    {
                        balance += (decimal)r["debit"]! - (decimal)r["credit"]!;
                        rows.Add([b.Code, b.Name, r["date"], r["number"], r["description"], r["debit"], r["credit"], balance]);
                    }
                }
                rows.Add([null, null, null, null, "Total", lines.Sum(r => (decimal)r["debit"]!), lines.Sum(r => (decimal)r["credit"]!), null]);
                return ReportFile.Result(format!, "general-ledger", Sheet(ledger, "General ledger", from, to, "As of sequence", at,
                    ["Account Code", "Account Title", "Date", "Reference", "Brief Description/Explanation", "Debit", "Credit", "Balance"], rows));
            }));

        // asOf here is the audit chain's sequence: the trail also records drafts, configuration and access changes.
        // It names users and their roles, so like GET /members it needs the administrator with a recent second factor.
        reports.MapGet("/books/audit-trail", async (Guid entityId, DateOnly from, DateOnly to, long? asOf, string? format, HttpContext http, CancellationToken ct) =>
            await ConfigEndpoints.AdminUser(http, ct) is null ? await ConfigEndpoints.Refused(http, ct) : await Run(http, entityId, null, ct, async (ledger, _) =>
            {
                if (!ReportFile.Knows(format)) return BadFormat();
                if (from > to) return Bad("from is after to.");
                var head = (long)(await Db.Query(ledger.Db, "SELECT head_seq FROM gl.audit_chain", ct))[0]["head_seq"]!;
                var at = asOf ?? head;
                if (at < 0 || at > head) return BadAsOf(head);
                var max = MaxRows(http);
                var events = await Db.Query(ledger.Db,
                    """
                    SELECT a.chain_seq, to_char(a.at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS') AS at, a.action,
                           coalesce(u.email, u.subject, a.actor) AS actor, a.journal_id::text AS journal, a.detail::text AS detail
                      FROM gl.audit_event a LEFT JOIN iam.app_user u ON u.id::text = a.actor
                     WHERE a.chain_seq <= @s AND (a.at AT TIME ZONE 'UTC')::date BETWEEN @from AND @to
                       AND (a.journal_id IN (SELECT id FROM gl.journal WHERE legal_entity_id = @e)
                         OR a.detail->>'entity' = @es OR a.detail->>'legal_entity_id' = @es
                         OR (a.action LIKE 'legal_entity_%' AND a.detail->>'id' = @es)
                         OR a.detail->>'period' IN (SELECT id::text FROM gl.accounting_period WHERE legal_entity_id = @e))
                     ORDER BY a.chain_seq LIMIT @n
                    """, ct, ("s", at), ("from", from), ("to", to), ("e", entityId), ("es", entityId.ToString()), ("n", max + 1));
                if (events.Count > max) return TooLarge(max);
                var rows = events.Select(r => new[] { r["chain_seq"], r["at"], r["action"], r["actor"], r["journal"], r["detail"] }).ToList();
                return ReportFile.Result(format!, "audit-trail", Sheet(ledger, "Audit trail", from, to, "As of audit sequence", at,
                    ["Seq", "Time (UTC)", "Action", "Actor", "Journal", "Detail"], rows));
            }));
    }

    private static IResult Bad(string detail, string? title = null) => Results.Problem(detail, statusCode: 400, title: title);
    private static IResult BadYears() => Bad("Income and expense accounts restart each fiscal year: choose dates within one defined fiscal year.");
    private static IResult BadFormat() => Bad("format is xlsx, csv, html or pdf.");
    private static IResult BadAsOf(long head) => Bad($"asOf is 0 to {head}.");
    private static IResult TooLarge(int max) => Bad($"The export has more than {max} rows. Choose a shorter date range.", "export_too_large");
    private static int MaxRows(HttpContext http)
        => http.RequestServices.GetRequiredService<IConfiguration>().GetValue("LEDG_EXPORT_MAX_ROWS", DefaultExportRows);

    internal static (int Page, int Size, long Offset)? Paging(int? page, int? size)
    {
        var (p, s) = (page ?? 1, size ?? 100);
        return p < 1 || s < 1 || s > MaxPageSize ? null : (p, s, (p - 1L) * s);
    }

    private static ReportSheet Sheet(Ledger ledger, string title, DateOnly from, DateOnly to, string asOfLabel, long asOf, string[] columns, List<object?[]> rows)
    {
        // RMC 5-2021 Annex B item 4 asks for these on every printout
        var vat = ledger.TaxStatus.Where(t => t.From <= to).Select(t => (bool?)t.Vat).FirstOrDefault();
        List<(string, object)> header = [("Registered name", ledger.Name), ("Registered address", ledger.Address ?? "(not set)"),
            (ledger.Tin is null || vat is null ? "TIN" : vat.Value ? "VAT REG TIN" : "NON-VAT REG TIN", ledger.Tin ?? "(not set)")];
        if (ledger.RegistrationNo is not null) header.Add(("Registration no.", ledger.RegistrationNo));
        header.AddRange([("Currency", ledger.Currency),
            ("Period", new Span(from, to)), (asOfLabel, asOf),
            ("Software", "Ledg.io " + typeof(ReportEndpoints).Assembly.GetName().Version!.ToString(3)), ("Generated by", ledger.User),
            // Philippine time, which has no daylight saving
            ("Generated at", DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture))]);
        return new ReportSheet(title, header, columns, rows);
    }

    /// <summary>Any member of the entity or the administrator; then the entity's leading ledger and a valid as-of.</summary>
    private static async Task<IResult> Run(HttpContext http, Guid entityId, long? asOf, CancellationToken ct, Func<Ledger, long, Task<IResult>> work)
    {
        var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
        if (await JournalEndpoints.Reader(db, http, entityId, ct) is not { } user) return Results.StatusCode(403);
        var found = await Db.Query(db,
            """
            SELECT l.id, e.name, e.registration_no, e.functional_currency, coalesce(c.head_seq, 0) AS head,
                   e.registered_address, e.tin,
                   (SELECT coalesce(u.email, u.subject) FROM iam.app_user u WHERE u.id = @u) AS generated_by
              FROM gl.ledger l JOIN gl.legal_entity e ON e.id = l.legal_entity_id LEFT JOIN gl.ledger_chain c ON c.ledger_id = l.id
             WHERE l.legal_entity_id = @e AND l.is_leading
            """, ct, ("e", entityId), ("u", user.Id));
        if (found.Count == 0) return Results.NotFound();
        var r = found[0];
        var ledger = new Ledger(db, entityId, (Guid)r["id"]!, (string)r["name"]!, (string?)r["registration_no"], (string)r["functional_currency"]!, (long)r["head"]!,
            (string?)r["registered_address"], (string?)r["tin"], (string)r["generated_by"]!,
            // newest first, so the first one on or before a date is the status in force then
            (await Db.Query(db,
                "SELECT effective_from, value FROM gl.profile_entry WHERE legal_entity_id = @e AND setting = @s AND withdrawn_at IS NULL ORDER BY effective_from DESC, seq DESC",
                ct, ("e", entityId), ("s", Profile.BusinessTax)))
                .Select(t => ((DateOnly)t["effective_from"]!, (string)t["value"]! == "vat")).ToList());
        var at = asOf ?? ledger.Head;
        return at < 0 || at > ledger.Head ? BadAsOf(ledger.Head) : await work(ledger, at);
    }

    /// <summary>The first day of the fiscal year a date falls in or follows; null before the first fiscal year.</summary>
    private static async Task<DateOnly?> YearStart(Ledger ledger, DateOnly date, CancellationToken ct)
        => (DateOnly?)(await Db.Query(ledger.Db,
            "SELECT max(s) AS start FROM (SELECT min(start_date) AS s FROM gl.accounting_period WHERE ledger_id = @l GROUP BY fiscal_year) y WHERE s <= @d",
            ct, ("l", ledger.Id), ("d", date)))[0]["start"];

    /// <summary>False also past the last fiscal year: where the next one starts is not known yet.</summary>
    private static async Task<bool> WithinOneYear(Ledger ledger, DateOnly from, DateOnly to, CancellationToken ct)
        => await YearStart(ledger, from, ct) == await YearStart(ledger, to, ct)
           && (await Db.Query(ledger.Db, "SELECT 1 FROM gl.accounting_period WHERE ledger_id = @l AND end_date >= @d LIMIT 1", ct, ("l", ledger.Id), ("d", to))).Count > 0;

    /// <summary>Every account with posted lines up to <paramref name="to"/>, in code order.</summary>
    private static async Task<List<Balance>> Balances(Ledger ledger, DateOnly yearStart, DateOnly from, DateOnly to, long asOf, CancellationToken ct)
    {
        var rows = await Db.Query(ledger.Db,
            $"""
            SELECT a.id, a.code, a.name, a.account_type, {ProfitAndLoss} AS pl, s.prior, s.year_to_date, s.debit, s.credit
              FROM (SELECT account_id,
                           coalesce(sum(func_debit - func_credit) FILTER (WHERE accounting_date < @fy), 0) AS prior,
                           coalesce(sum(func_debit - func_credit) FILTER (WHERE accounting_date >= @fy AND accounting_date < @from), 0) AS year_to_date,
                           coalesce(sum(func_debit) FILTER (WHERE accounting_date >= @from), 0) AS debit,
                           coalesce(sum(func_credit) FILTER (WHERE accounting_date >= @from), 0) AS credit
                      FROM gl.journal_line
                     WHERE legal_entity_id = @e AND ledger_id = @l AND chain_seq <= @s AND accounting_date <= @to
                     GROUP BY account_id) s
              JOIN gl.account a ON a.id = s.account_id
             ORDER BY a.code
            """, ct, ("e", ledger.Entity), ("l", ledger.Id), ("s", asOf), ("fy", yearStart), ("from", from), ("to", to));
        return rows.Select(r =>
        {
            var isProfitAndLoss = (bool)r["pl"]!;
            var prior = (decimal)r["prior"]!;
            var opening = (decimal)r["year_to_date"]! + (isProfitAndLoss ? 0 : prior);
            return new Balance((Guid)r["id"]!, (string)r["code"]!, (string)r["name"]!, (string)r["account_type"]!, isProfitAndLoss, prior, opening, (decimal)r["debit"]!, (decimal)r["credit"]!);
        }).ToList();
    }

    private static async Task<(DateOnly From, DateOnly To, List<Balance> Rows, decimal Unclosed)?> TrialBalance(Ledger ledger, Guid periodId, long asOf, CancellationToken ct)
    {
        var period = await Db.Query(ledger.Db,
            """
            SELECT p.start_date, p.end_date,
                   (SELECT min(start_date) FROM gl.accounting_period y WHERE y.ledger_id = p.ledger_id AND y.fiscal_year = p.fiscal_year) AS year_start
              FROM gl.accounting_period p WHERE p.id = @p AND p.ledger_id = @l
            """, ct, ("p", periodId), ("l", ledger.Id));
        if (period.Count == 0) return null;
        var (from, to) = ((DateOnly)period[0]["start_date"]!, (DateOnly)period[0]["end_date"]!);
        var balances = await Balances(ledger, (DateOnly)period[0]["year_start"]!, from, to, asOf, ct);
        return (from, to, balances.Where(b => b.Opening != 0 || b.Debit != 0 || b.Credit != 0).ToList(),
            balances.Where(b => b.IsProfitAndLoss).Sum(b => b.Prior));
    }
}

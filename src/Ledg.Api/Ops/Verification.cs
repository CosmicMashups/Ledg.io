using System.Globalization;
using System.Text;
using Npgsql;

namespace Ledg.Api.Ops;

public static class Verification
{
    /// <summary>Every chain and document record in the database; "OK" lines or what is wrong.</summary>
    public static async Task<(bool Ok, string Report)> Database(NpgsqlConnection conn, NpgsqlTransaction? tx = null)
    {
        var report = new StringBuilder();
        var ok = true;
        await using var cmd = Db.Command(conn, tx,
            """
            SELECT 'audit chain', gl.verify_audit()
            UNION ALL SELECT 'ledger chain of ' || e.name, gl.verify_chain(l.id) FROM gl.ledger l JOIN gl.legal_entity e ON e.id = l.legal_entity_id
            UNION ALL SELECT 'document records of ' || name, gl.verify_attachments(id) FROM gl.legal_entity
            """);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            ok &= r.GetString(1) == "OK";
            report.AppendLine($"{r.GetString(0)}: {r.GetString(1)}");
        }
        return (ok, report.ToString());
    }

    /// <summary>Posted totals per account, in a fixed order, so two copies of the books compare as text.</summary>
    public static async Task<List<string>> TrialBalance(NpgsqlConnection conn, NpgsqlTransaction? tx = null)
    {
        var rows = new List<string>();
        await using var cmd = Db.Command(conn, tx,
            """
            SELECT a.legal_entity_id, a.code, coalesce(sum(l.func_debit), 0), coalesce(sum(l.func_credit), 0)
              FROM gl.account a JOIN gl.journal_line l ON l.account_id = a.id AND l.chain_seq IS NOT NULL
             GROUP BY a.legal_entity_id, a.code ORDER BY a.legal_entity_id, a.code COLLATE "C"
            """);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            rows.Add(string.Create(CultureInfo.InvariantCulture, $"{r.GetGuid(0)} {r.GetString(1)} {r.GetDecimal(2):0.0000} {r.GetDecimal(3):0.0000}"));
        return rows;
    }
}

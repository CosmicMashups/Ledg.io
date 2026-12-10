using Ledg.Migrations;
using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

/// S5 database rules. Test ids follow docs/delivery/S5_RULE_MATRIX.md.
[Collection("pg")]
public class ReportingDbTests
{
    private readonly PgFixture _pg;
    public ReportingDbTests(PgFixture pg) => _pg = pg;
    private void Need() => Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");

    private async Task<T> Sql<T>(string sql, params (string, object?)[] ps)
    {
        await using var o = await _pg.Owner();
        return await _pg.Scalar<T>(o, sql, ps);
    }

    private Task<string> LineSeqs(Guid journal) => Sql<string>(
        "SELECT string_agg(coalesce(chain_seq::text,'-'), ',' ORDER BY line_no) FROM gl.journal_line WHERE journal_id=@j", ("j", journal));

    [SkippableFact(DisplayName = "D1 lines carry the journal's chain sequence only once posted; a caller cannot set it")]
    public async Task LineSequence()
    {
        Need();
        var x = await _pg.SeedEntity("D1");
        var id = await _pg.Draft(x, 10, 10);
        Assert.Equal("-,-", await LineSeqs(id));
        await using (var app = await _pg.App())
            await _pg.Exec(app, @"INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit, chain_seq)
                                  VALUES (@e,@j,3,@a,'PHP',1,1,1)", ("e", x.Entity), ("j", id), ("a", x.Cash));
        Assert.Equal("-,-,-", await LineSeqs(id));

        var posted = await _pg.Draft(x, 5, 5);
        await _pg.Post(posted);
        var seq = await Sql<long>("SELECT chain_seq FROM gl.journal WHERE id=@j", ("j", posted));
        Assert.Equal($"{seq},{seq}", await LineSeqs(posted));
    }

    [SkippableFact(DisplayName = "D2 verify detects a line moved in or out of reports by changing its sequence")]
    public async Task SequenceTamper()
    {
        Need();
        var x = await _pg.SeedEntity("D2");
        var id = await _pg.Draft(x, 10, 10);
        await _pg.Post(id);
        Assert.Equal("OK", await Sql<string>("SELECT gl.verify_chain(@l)", ("l", x.Ledger)));
        await using (var o = await _pg.Owner())
            await _pg.Exec(o, "SET session_replication_role = replica; UPDATE gl.journal_line SET chain_seq = NULL WHERE journal_id=@j AND line_no=1", ("j", id));
        Assert.StartsWith("LINE_SEQ_MISMATCH", await Sql<string>("SELECT gl.verify_chain(@l)", ("l", x.Ledger)));
    }

    [SkippableFact(DisplayName = "D4 verify detects a draft line given a sequence, or a posted line moved to another date")]
    public async Task LineTamper()
    {
        Need();
        var x = await _pg.SeedEntity("D4");
        var posted = await _pg.Draft(x, 10, 10);
        await _pg.Post(posted);
        var draft = await _pg.Draft(x, 7, 7);
        const string off = "SET session_replication_role = replica; ";
        Task<string> Verify() => Sql<string>("SELECT gl.verify_chain(@l)", ("l", x.Ledger));
        await using var o = await _pg.Owner();

        await _pg.Exec(o, off + "UPDATE gl.journal_line SET chain_seq = 1 WHERE journal_id=@j", ("j", draft));
        Assert.StartsWith("DRAFT_LINE_IN_REPORTS", await Verify());
        await _pg.Exec(o, off + "UPDATE gl.journal_line SET chain_seq = NULL WHERE journal_id=@j", ("j", draft));
        Assert.Equal("OK", await Verify());

        await _pg.Exec(o, off + "UPDATE gl.journal_line SET accounting_date = DATE '2025-01-01' WHERE journal_id=@j AND line_no=1", ("j", posted));
        Assert.StartsWith("LINE_MISMATCH", await Verify());
    }

    [SkippableFact(DisplayName = "D3 closing a period records the ledger sequence once; the record cannot be changed")]
    public async Task CloseRecord()
    {
        Need();
        var x = await _pg.SeedEntity("D3");
        await _pg.Post(await _pg.Draft(x, 10, 10));
        await using (var app = await _pg.App())
        {
            await _pg.Exec(app, "SELECT gl.close_period(@p)", ("p", x.Period));
            await _pg.Exec(app, "SELECT gl.close_period(@p)", ("p", x.Period));
        }
        Assert.Equal(1, await Sql<long>("SELECT count(*) FROM gl.period_close WHERE period_id=@p", ("p", x.Period)));
        Assert.Equal(1, await Sql<long>("SELECT ledger_seq FROM gl.period_close WHERE period_id=@p", ("p", x.Period)));
        Assert.Equal("1", await Sql<string>("SELECT detail->>'ledger_seq' FROM gl.audit_event WHERE action='close_period' AND detail->>'period'=@p", ("p", x.Period.ToString())));

        await using var owner = await _pg.Owner();
        await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(owner, "UPDATE gl.period_close SET ledger_seq=0 WHERE period_id=@p", ("p", x.Period)));
        await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(owner, "DELETE FROM gl.period_close WHERE period_id=@p", ("p", x.Period)));
        await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(owner, "TRUNCATE gl.period_close"));
        await using var role = await _pg.App();
        await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(role,
            "INSERT INTO gl.period_close(legal_entity_id, ledger_id, period_id, ledger_seq) VALUES (@e,@l,@p,0)", ("e", x.Entity), ("l", x.Ledger), ("p", x.Period)));
    }

    [SkippableFact(DisplayName = "M4 upgrading a database that holds posted journals and drafts keeps it verifiable")]
    public async Task Upgrade()
    {
        Need();
        await using var roleLock = await PgFixture.RoleLock();
        var name = "ledg_up_" + Guid.NewGuid().ToString("N")[..10];
        await using var admin = new NpgsqlConnection(PgFixture.AdminConn);
        await admin.OpenAsync();
        await _pg.Exec(admin, $"CREATE DATABASE {name}");
        try
        {
            var conn = new NpgsqlConnectionStringBuilder(PgFixture.AdminConn!) { Database = name, Pooling = false }.ConnectionString;
            await MigrationRunner.ApplyAsync(conn, upTo: "0014_posting_api");
            await using var c = new NpgsqlConnection(conn);
            await c.OpenAsync();
            await _pg.Exec(c, @"
                INSERT INTO gl.legal_entity(id, name, functional_currency) VALUES ('00000000-0000-0000-0000-000000000001','U','PHP');
                INSERT INTO gl.ledger(id, legal_entity_id, name, is_leading) VALUES ('00000000-0000-0000-0000-000000000002','00000000-0000-0000-0000-000000000001','L',true);
                INSERT INTO gl.accounting_period(id, legal_entity_id, ledger_id, fiscal_year, start_date, end_date)
                  VALUES ('00000000-0000-0000-0000-000000000003','00000000-0000-0000-0000-000000000001','00000000-0000-0000-0000-000000000002',2026,'2026-01-01','2026-01-31');
                INSERT INTO gl.account(id, legal_entity_id, code, name, account_type) VALUES
                  ('00000000-0000-0000-0000-000000000004','00000000-0000-0000-0000-000000000001','1','Cash','asset'),
                  ('00000000-0000-0000-0000-000000000005','00000000-0000-0000-0000-000000000001','4','Sales','revenue');
                INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type)
                  SELECT ('00000000-0000-0000-0000-00000000001' || n)::uuid, '00000000-0000-0000-0000-000000000001','00000000-0000-0000-0000-000000000002',
                         '00000000-0000-0000-0000-000000000003','2026-01-15','manual' FROM generate_series(0,1) n;
                INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit, txn_credit, func_credit)
                  SELECT '00000000-0000-0000-0000-000000000001', j.id, v.line_no, v.account::uuid, 'PHP', v.dr, v.dr, v.cr, v.cr FROM gl.journal j,
                  (VALUES (1,'00000000-0000-0000-0000-000000000004',10,0), (2,'00000000-0000-0000-0000-000000000005',0,10)) v(line_no, account, dr, cr);
                SELECT gl.post_journal('00000000-0000-0000-0000-000000000010');");

            Assert.Contains("0015_reporting", await MigrationRunner.ApplyAsync(conn));
            Assert.Equal("1,1,-,-", await _pg.Scalar<string>(c, "SELECT string_agg(coalesce(l.chain_seq::text,'-'), ',' ORDER BY l.journal_id, l.line_no) FROM gl.journal_line l"));
            Assert.Equal("OK", await _pg.Scalar<string>(c, "SELECT gl.verify_chain('00000000-0000-0000-0000-000000000002')"));
            // the immutability trigger is back on after the backfill
            await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(c, "UPDATE gl.journal_line SET chain_seq = 9 WHERE chain_seq = 1"));
        }
        finally { await _pg.Exec(admin, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)"); }
    }
}

using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

/// Migration 0006: lines carry ledger_id/accounting_date and can never disagree with their journal.
[Collection("pg")]
public class DenormTests
{
    private readonly PgFixture _pg;
    public DenormTests(PgFixture pg) => _pg = pg;

    [SkippableFact(DisplayName = "6.1 lines inherit ledger and date from their journal, and the report index columns are populated")]
    public async Task Inherits()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await _pg.SeedEntity("6.1");
        var j = await _pg.Draft(x, 10m, 10m);
        await using var o = await _pg.Owner();
        Assert.Equal(2L, await _pg.Scalar<long>(o, @"SELECT count(*) FROM gl.journal_line l JOIN gl.journal j ON j.id=l.journal_id
            WHERE l.journal_id=@j AND l.ledger_id=j.ledger_id AND l.accounting_date=j.accounting_date", ("j", j)));
    }

    [SkippableFact(DisplayName = "6.2 a line supplying a different date or ledger is rejected")]
    public async Task MismatchRejected()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await _pg.SeedEntity("6.2");
        var j = await _pg.Draft(x, 10m, 10m);
        await using var a = await _pg.App();
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(a,
            @"INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit, accounting_date)
              VALUES (@e,@j,9,@a,'PHP',1,1,'2020-01-01')", ("e", x.Entity), ("j", j), ("a", x.Cash)));
        Assert.Equal("P0005", ex.SqlState);
    }

    [SkippableFact(DisplayName = "6.3 owner (triggers ON) cannot move a journal's date or ledger once it has lines; cannot repoint a line")]
    public async Task CannotDrift()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await _pg.SeedEntity("6.3");
        var j = await _pg.Draft(x, 10m, 10m);
        await using var o = await _pg.Owner();
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(o, "UPDATE gl.journal SET accounting_date='2026-01-11' WHERE id=@j", ("j", j)));
        Assert.Equal("P0006", ex.SqlState);
        await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(o, "UPDATE gl.journal_line SET accounting_date='2026-01-11' WHERE journal_id=@j", ("j", j)));
    }

    [SkippableFact(DisplayName = "6.4 even with triggers disabled, the composite FK rejects a line that disagrees with its journal")]
    public async Task FkBackstop()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await _pg.SeedEntity("6.4");
        var j = await _pg.Draft(x, 10m, 10m);
        await using var o = await _pg.Owner();
        await _pg.Exec(o, "ALTER TABLE gl.journal_line DISABLE TRIGGER USER");
        try
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(o,
                @"INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit, ledger_id, accounting_date)
                  SELECT legal_entity_id, id, 9, @a, 'PHP', 1, 1, ledger_id, '2020-01-01' FROM gl.journal WHERE id=@j", ("a", x.Cash), ("j", j)));
            Assert.Equal("23503", ex.SqlState);
        }
        finally { await _pg.Exec(o, "ALTER TABLE gl.journal_line ENABLE TRIGGER USER"); }
    }
}

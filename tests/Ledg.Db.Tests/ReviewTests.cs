using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

/// Gaps found by the second code review; fixed by migration 0009.
[Collection("pg")]
public class ReviewTests
{
    private readonly PgFixture _pg;
    public ReviewTests(PgFixture pg) => _pg = pg;
    private void Need() => Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");

    [SkippableFact(DisplayName = "R1 no draft can be created in a closed period")]
    public async Task NoDraftInClosedPeriod()
    {
        Need();
        var x = await _pg.SeedEntity("R1");
        await using (var c = await _pg.App()) await _pg.Exec(c, "SELECT gl.close_period(@p)", ("p", x.Period));
        Assert.Equal("P0002", (await Assert.ThrowsAsync<PostgresException>(() => _pg.Draft(x, 1, 1))).SqlState);
    }

    [SkippableFact(DisplayName = "R2 a reversal cannot be dated before the journal it reverses")]
    public async Task ReversalNotBeforeOriginal()
    {
        Need();
        var x = await _pg.SeedEntity("R2");
        var j = await _pg.Draft(x, 1, 1, date: "2026-01-20"); await _pg.Post(j);
        await using var c = await _pg.App();
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(c, "SELECT gl.reverse_journal(@j,'2026-01-19')", ("j", j)));
        Assert.Contains("before", ex.MessageText);
    }

    [SkippableFact(DisplayName = "R3 a functional-currency line cannot carry an exchange rate; currency codes are upper case")]
    public async Task FunctionalCurrencyRate()
    {
        Need();
        var x = await _pg.SeedEntity("R3");
        await using var c = await _pg.App();
        async Task<Guid> Journal()
        {
            var id = Guid.NewGuid();
            await _pg.Exec(c, "INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type) VALUES (@id,@e,@l,@p,'2026-01-10','manual')",
                ("id", id), ("e", x.Entity), ("l", x.Ledger), ("p", x.Period));
            return id;
        }
        var j = await Journal();
        await _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, rate, func_debit) VALUES (@e,@j,1,@a,'PHP',100,56,5600)", ("e", x.Entity), ("j", j), ("a", x.Cash));
        await _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_credit, rate, func_credit) VALUES (@e,@j,2,@a,'PHP',100,56,5600)", ("e", x.Entity), ("j", j), ("a", x.Revenue));
        Assert.Contains("functional currency", (await Assert.ThrowsAsync<PostgresException>(() => _pg.Post(j))).MessageText);

        var k = await Journal();
        var bad = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit) VALUES (@e,@j,1,@a,'php',1,1)", ("e", x.Entity), ("j", k), ("a", x.Cash)));
        Assert.Equal("23514", bad.SqlState);
    }

    [SkippableFact(DisplayName = "R4 a posted journal inserted outside the chain is reported by verify_chain")]
    public async Task UnchainedPostedRowDetected()
    {
        Need();
        var x = await _pg.SeedEntity("R4");
        await _pg.Post(await _pg.Draft(x, 1, 1));
        await using var o = await _pg.Owner();
        await _pg.Exec(o, "SET session_replication_role = replica");
        await _pg.Exec(o, @"INSERT INTO gl.journal(legal_entity_id, ledger_id, period_id, accounting_date, source_type, status, journal_number, posted_at)
                            VALUES (@e,@l,@p,'2026-01-10','manual','posted',99,now())", ("e", x.Entity), ("l", x.Ledger), ("p", x.Period));
        await _pg.Exec(o, "SET session_replication_role = DEFAULT");
        Assert.StartsWith("UNCHAINED", await _pg.Scalar<string>(o, "SELECT gl.verify_chain(@l)", ("l", x.Ledger)));
    }

    [SkippableFact(DisplayName = "R5 closing a period that does not exist is an error")]
    public async Task CloseUnknownPeriod()
    {
        Need();
        await using var c = await _pg.App();
        await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(c, "SELECT gl.close_period(@p)", ("p", Guid.NewGuid())));
    }
}

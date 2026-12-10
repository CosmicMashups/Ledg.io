using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

/// Rules added by migration 0007.
[Collection("pg")]
public class HardeningTests
{
    private readonly PgFixture _pg;
    public HardeningTests(PgFixture pg) => _pg = pg;
    private void Need() => Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");

    private async Task<PostgresException> Fails(NpgsqlConnection c, string sql, params (string, object?)[] ps)
        => await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(c, sql, ps));

    [SkippableFact(DisplayName = "H1 the app can discard a draft (unblocking close) but not a posted journal")]
    public async Task DiscardDraft()
    {
        Need();
        var x = await _pg.SeedEntity("H1");
        var posted = await _pg.Draft(x, 10, 10); await _pg.Post(posted);
        var draft = await _pg.Draft(x, 10, 10);
        await using var c = await _pg.App();
        Assert.Equal("P0003", (await Fails(c, "SELECT gl.close_period(@p)", ("p", x.Period))).SqlState);
        Assert.Equal("P0001", (await Fails(c, "SELECT gl.discard_draft(@j)", ("j", posted))).SqlState);
        await _pg.Exec(c, "SELECT gl.discard_draft(@j)", ("j", draft));
        await _pg.Exec(c, "SELECT gl.close_period(@p)", ("p", x.Period));
    }

    [SkippableFact(DisplayName = "H2 overlapping periods in one ledger are rejected")]
    public async Task NoOverlap()
    {
        Need();
        var x = await _pg.SeedEntity("H2");
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.AddPeriod(x, "2026-01-31", "2026-02-28"));
        Assert.Equal("23P01", ex.SqlState);
    }

    [SkippableFact(DisplayName = "H3 changing a posted description is detected by the hash chain")]
    public async Task DescriptionHashed()
    {
        Need();
        var x = await _pg.SeedEntity("H3");
        await _pg.Post(await _pg.Draft(x, 10, 10));
        await using var o = await _pg.Owner();
        await _pg.Exec(o, "SET session_replication_role = replica");
        await _pg.Exec(o, "UPDATE gl.journal SET description='altered' WHERE ledger_id=@l", ("l", x.Ledger));
        await _pg.Exec(o, "SET session_replication_role = DEFAULT");
        Assert.StartsWith("ROW_MODIFIED", await _pg.Scalar<string>(o, "SELECT gl.verify_chain(@l)", ("l", x.Ledger)));
    }

    [SkippableFact(DisplayName = "H4 the app cannot use rounding lines, fx_revaluation or forged reversals to bypass rules")]
    public async Task NoBypass()
    {
        Need();
        var x = await _pg.SeedEntity("H4");
        var posted = await _pg.Draft(x, 10, 10); await _pg.Post(posted);
        await using var c = await _pg.App();
        const string head = "INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type, reverses_journal_id) VALUES (@id,@e,@l,@p,'2026-01-10',@s,@r)";
        (string, object?)[] H(Guid id, string source, Guid? reverses = null) =>
            new (string, object?)[] { ("id", id), ("e", x.Entity), ("l", x.Ledger), ("p", x.Period), ("s", source), ("r", reverses) };

        Assert.Equal("23514", (await Fails(c, head, H(Guid.NewGuid(), "fx_revaluation"))).SqlState);
        Assert.Equal("P0004", (await Fails(c, head, H(Guid.NewGuid(), "reversal"))).SqlState);
        Assert.Equal("P0004", (await Fails(c, head, H(Guid.NewGuid(), "manual", posted))).SqlState);

        // a rounding line may not carry a transaction amount
        var id = Guid.NewGuid();
        await _pg.Exec(c, head.Replace(",@r)", ",NULL)"), H(id, "manual"));
        Assert.Equal("23514", (await Fails(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit, is_rounding) VALUES (@e,@id,1,@a,'PHP',5,5,true)",
            ("e", x.Entity), ("id", id), ("a", x.Cash))).SqlState);

        // nor may rounding lines carry a material amount
        await _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, func_debit, is_rounding) VALUES (@e,@id,1,@a,'PHP',500,true)", ("e", x.Entity), ("id", id), ("a", x.Cash));
        await _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, func_credit, is_rounding) VALUES (@e,@id,2,@a,'PHP',500,true)", ("e", x.Entity), ("id", id), ("a", x.Revenue));
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Post(id));
        Assert.Contains("rounding", ex.MessageText);
    }

    [SkippableFact(DisplayName = "H5 inactive accounts block new postings but not reversal of old ones")]
    public async Task InactiveAccount()
    {
        Need();
        var x = await _pg.SeedEntity("H5");
        var old = await _pg.Draft(x, 10, 10); await _pg.Post(old);
        await using (var o = await _pg.Owner())
            await _pg.Exec(o, "UPDATE gl.account SET is_active=false WHERE id=@a", ("a", x.Cash));
        var draft = await _pg.Draft(x, 10, 10);
        Assert.Equal("P0007", (await Assert.ThrowsAsync<PostgresException>(() => _pg.Post(draft))).SqlState);
        await using var c = await _pg.App();
        await _pg.Exec(c, "SELECT gl.reverse_journal(@j,'2026-01-20')", ("j", old));
    }

    [SkippableFact(DisplayName = "H6 audit rows record the actor and cannot be altered")]
    public async Task Audit()
    {
        Need();
        var x = await _pg.SeedEntity("H6");
        var j = await _pg.Draft(x, 10, 10);
        await using (var c = await _pg.App())
        {
            await using var tx = await c.BeginTransactionAsync();
            await _pg.Exec(c, "SET LOCAL ledg.actor = 'user-1'");
            await _pg.Exec(c, "SELECT gl.post_journal(@j)", ("j", j));
            await tx.CommitAsync();
        }
        await using var o = await _pg.Owner();
        Assert.Equal("user-1", await _pg.Scalar<string>(o, "SELECT actor FROM gl.audit_event WHERE journal_id=@j", ("j", j)));
        Assert.Equal("P0001", (await Fails(o, "UPDATE gl.audit_event SET actor='x' WHERE journal_id=@j", ("j", j))).SqlState);
        Assert.Equal("P0001", (await Fails(o, "DELETE FROM gl.audit_event WHERE journal_id=@j", ("j", j))).SqlState);
    }
}

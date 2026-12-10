using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

/// POC-1 tests (see docs/POC_PLAN.md §3). Test ids match the plan: 1.1 .. 1.9.
/// Skipped unless LEDG_TEST_PG is set.
[Collection("pg")]
public class LedgerCoreTests
{
    private readonly PgFixture _pg;
    public LedgerCoreTests(PgFixture pg) => _pg = pg;
    private void Need() => Skip.IfNot(_pg.Available, "Set LEDG_TEST_PG to a PostgreSQL superuser connection string.");

    [SkippableFact(DisplayName = "1.1 balanced journal posts and gets a number")]
    public async Task T1_1()
    {
        Need();
        var x = await _pg.SeedEntity("T1.1");
        var j = await _pg.Draft(x, 100m, 100m);
        Assert.Equal(1, await _pg.Post(j));
        var j2 = await _pg.Draft(x, 5m, 5m);
        Assert.Equal(2, await _pg.Post(j2));
    }

    [SkippableFact(DisplayName = "1.2 unbalanced journal is rejected by the database")]
    public async Task T1_2()
    {
        Need();
        var x = await _pg.SeedEntity("T1.2");
        var j = await _pg.Draft(x, 100m, 99.99m);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Post(j));
        Assert.Contains("unbalanced", ex.MessageText);
        await using var c = await _pg.Owner();
        Assert.Equal("draft", await _pg.Scalar<string>(c, "SELECT status FROM gl.journal WHERE id=@j", ("j", j)));
    }

    [SkippableFact(DisplayName = "1.4 posted journal is immutable (app role: no privilege; owner: trigger)")]
    public async Task T1_4()
    {
        Need();
        var x = await _pg.SeedEntity("T1.4");
        var j = await _pg.Draft(x, 10m, 10m);
        await _pg.Post(j);

        await using (var app = await _pg.App())
        {
            foreach (var sql in new[]
            {
                "UPDATE gl.journal SET description='x' WHERE id=@j",
                "DELETE FROM gl.journal WHERE id=@j",
                "UPDATE gl.journal_line SET func_debit=1 WHERE journal_id=@j",
                "DELETE FROM gl.journal_line WHERE journal_id=@j",
                "TRUNCATE gl.journal_line",
            })
            {
                var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(app, sql, ("j", j)));
                Assert.Equal("42501", ex.SqlState); // insufficient_privilege
            }
        }
        await using (var owner = await _pg.Owner())
        {
            foreach (var sql in new[]
            {
                "UPDATE gl.journal SET description='x' WHERE id=@j",
                "DELETE FROM gl.journal_line WHERE journal_id=@j",
                "TRUNCATE gl.journal CASCADE",
            })
            {
                var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(owner, sql, ("j", j)));
                Assert.Equal("P0001", ex.SqlState);
            }
        }
    }

    [SkippableFact(DisplayName = "1.5 reversal keeps original, is unique, and falls to next open period when closed")]
    public async Task T1_5()
    {
        Need();
        var x = await _pg.SeedEntity("T1.5");
        await _pg.AddPeriod(x, "2026-02-01", "2026-02-28");
        var j = await _pg.Draft(x, 50m, 50m);
        await _pg.Post(j);

        await using var app = await _pg.App();
        var rev = await _pg.Scalar<Guid>(app, "SELECT gl.reverse_journal(@j,'2026-01-20')", ("j", j));
        await using var owner = await _pg.Owner();
        Assert.Equal(1L, await _pg.Scalar<long>(owner, "SELECT count(*) FROM gl.journal WHERE id=@j AND status='posted'", ("j", j)));
        Assert.Equal(0L, await _pg.Scalar<long>(owner,
            "SELECT count(*) FROM gl.journal_line a JOIN gl.journal_line b ON a.line_no=b.line_no AND a.journal_id=@o AND b.journal_id=@r WHERE a.func_debit<>b.func_credit OR a.func_credit<>b.func_debit",
            ("o", j), ("r", rev)));

        // second reversal is rejected (unique index)
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Scalar<Guid>(app, "SELECT gl.reverse_journal(@j,'2026-01-21')", ("j", j)));
        Assert.Equal("23505", ex.SqlState);

        // close January; reverse a new January journal -> lands in February
        var j2 = await _pg.Draft(x, 7m, 7m);
        await _pg.Post(j2);
        await _pg.Scalar<string?>(app, "SELECT gl.close_period(@p)::text", ("p", x.Period));
        var rev2 = await _pg.Scalar<Guid>(app, "SELECT gl.reverse_journal(@j,'2026-01-25')", ("j", j2));
        Assert.Equal("2026-02-01", await _pg.Scalar<string>(owner, "SELECT accounting_date::text FROM gl.journal WHERE id=@r", ("r", rev2)));
    }

    [SkippableFact(DisplayName = "1.6 100 concurrent posts of one source key -> exactly one journal")]
    public async Task T1_6()
    {
        Need();
        var x = await _pg.SeedEntity("T1.6");
        var results = await Task.WhenAll(Enumerable.Range(0, 100).Select(async _ =>
        {
            try { var j = await _pg.Draft(x, 10m, 10m, sourceId: "RUN-1"); await _pg.Post(j); return true; }
            catch (PostgresException e) when (e.SqlState == "23505") { return false; }
        }));
        Assert.Equal(1, results.Count(r => r));
        await using var c = await _pg.Owner();
        Assert.Equal(1L, await _pg.Scalar<long>(c, "SELECT count(*) FROM gl.journal WHERE legal_entity_id=@e AND source_id='RUN-1'", ("e", x.Entity)));
    }

    [SkippableFact(DisplayName = "1.7 50 concurrent posters get unique, contiguous numbers")]
    public async Task T1_7()
    {
        Need();
        var x = await _pg.SeedEntity("T1.7");
        var drafts = new List<Guid>();
        for (var i = 0; i < 50; i++) drafts.Add(await _pg.Draft(x, 1m, 1m));
        var nums = await Task.WhenAll(drafts.Select(d => _pg.Post(d)));
        Assert.Equal(50, nums.Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 50).Select(i => (long)i), nums.OrderBy(n => n));
    }

    [SkippableFact(DisplayName = "1.8 close-vs-post race: nothing posted into a closed period after closure (reduced iterations)")]
    public async Task T1_8()
    {
        Need();
        var iterations = int.TryParse(Environment.GetEnvironmentVariable("LEDG_TEST_RACE_ITERATIONS"), out var n) ? n : 200;
        for (var i = 0; i < iterations; i++)
        {
            var x = await _pg.SeedEntity("T1.8-" + i);
            var drafts = new List<Guid>();
            for (var k = 0; k < 5; k++) drafts.Add(await _pg.Draft(x, 1m, 1m));
            // close_period refuses while drafts exist, so the race is: post all vs. close; either order must stay consistent
            var tasks = drafts.Select(async d =>
            {
                try { await _pg.Post(d); } catch (PostgresException) { /* period closed */ }
            }).ToList();
            tasks.Add(Task.Run(async () =>
            {
                try { await using var c = await _pg.App(); await _pg.Scalar<string?>(c, "SELECT gl.close_period(@p)::text", ("p", x.Period)); }
                catch (PostgresException) { /* drafts still present */ }
            }));
            await Task.WhenAll(tasks);
            await using var o = await _pg.Owner();
            var bad = await _pg.Scalar<long>(o, @"SELECT count(*) FROM gl.journal j JOIN gl.accounting_period p ON p.id=j.period_id
                                                   WHERE j.status='posted' AND p.status='closed' AND j.posted_at > p.closed_at", ("e", x.Entity));
            Assert.Equal(0L, bad);
        }
    }

    [SkippableFact(DisplayName = "1.9 line referencing another entity's account fails with a foreign-key violation")]
    public async Task T1_9()
    {
        Need();
        var a = await _pg.SeedEntity("T1.9-A");
        var b = await _pg.SeedEntity("T1.9-B");
        await using var app = await _pg.App();
        var id = Guid.NewGuid();
        await _pg.Exec(app, "INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type) VALUES (@id,@e,@l,@p,'2026-01-10','manual')",
            ("id", id), ("e", a.Entity), ("l", a.Ledger), ("p", a.Period));
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(app,
            "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit) VALUES (@e,@id,1,@acct,'PHP',1,1)",
            ("e", a.Entity), ("id", id), ("acct", b.Cash)));
        Assert.Equal("23503", ex.SqlState);
    }
}

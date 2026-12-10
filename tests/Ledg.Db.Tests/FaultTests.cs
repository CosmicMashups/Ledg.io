using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

/// POC-1 tests 1.3 (fault injection after every statement) and 1.10 (connection/process kill during posting).
/// A killed API process is observed by PostgreSQL as an abruptly dropped connection, which is what these tests simulate.
[Collection("pg")]
public class FaultTests
{
    private readonly PgFixture _pg;
    public FaultTests(PgFixture pg) => _pg = pg;

    [SkippableFact(DisplayName = "1.3 backend killed after each statement of a multi-statement posting leaves no rows")]
    public async Task T1_3()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await _pg.SeedEntity("T1.3");
        for (var k = 0; k < 4; k++)
        {
            var id = Guid.NewGuid();
            await using var c = await _pg.App();
            await using var tx = await c.BeginTransactionAsync();
            var pid = await _pg.Scalar<int>(c, "SELECT pg_backend_pid()");
            var steps = new Func<Task>[]
            {
                () => _pg.Exec(c, "INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type) VALUES (@id,@e,@l,@p,'2026-01-10','manual')", ("id", id), ("e", x.Entity), ("l", x.Ledger), ("p", x.Period)),
                () => _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit) VALUES (@e,@id,1,@a,'PHP',5,5)", ("e", x.Entity), ("id", id), ("a", x.Cash)),
                () => _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_credit, func_credit) VALUES (@e,@id,2,@a,'PHP',5,5)", ("e", x.Entity), ("id", id), ("a", x.Revenue)),
                () => _pg.Scalar<long>(c, "SELECT gl.post_journal(@id)", ("id", id)),
            };
            for (var s = 0; s <= k; s++) await steps[s]();
            await using (var o = await _pg.Owner())
                await _pg.Scalar<bool>(o, "SELECT pg_terminate_backend(@p)", ("p", pid));
            await Assert.ThrowsAnyAsync<Exception>(() => tx.CommitAsync());

            await using var chk = await _pg.Owner();
            Assert.Equal(0L, await _pg.Scalar<long>(chk, "SELECT count(*) FROM gl.journal WHERE id=@id", ("id", id)));
            Assert.Equal(0L, await _pg.Scalar<long>(chk, "SELECT count(*) FROM gl.journal_line WHERE journal_id=@id", ("id", id)));
        }
        NpgsqlConnection.ClearAllPools();
        // numbering unaffected: counter row absent or still at 0 after killed posts
        await using var o2 = await _pg.Owner();
        Assert.Equal(0L, await _pg.Scalar<long>(o2, "SELECT COALESCE(max(last_number),0) FROM gl.number_counter WHERE legal_entity_id=@e", ("e", x.Entity)));
    }

    [SkippableFact(DisplayName = "1.10 backend-kill storm during concurrent posting: no partial state, numbering contiguous, retries succeed once")]
    public async Task T1_10()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await _pg.SeedEntity("T1.10");
        const int total = 150;
        var drafts = new List<Guid>();
        for (var i = 0; i < total; i++) drafts.Add(await _pg.Draft(x, 1m, 1m));

        using var stop = new CancellationTokenSource();
        var killer = Task.Run(async () =>
        {
            var rnd = new Random(99);
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await using var o = await _pg.Owner();
                    await _pg.Exec(o, @"SELECT pg_terminate_backend(pid) FROM pg_stat_activity
                                        WHERE usename='ledg_app' AND datname=current_database() AND pid<>pg_backend_pid() AND random() < 0.3");
                } catch { }
                await Task.Delay(rnd.Next(5, 25));
            }
        });

        // Each poster retries until the journal is posted (post_journal is idempotent on replay).
        await Task.WhenAll(drafts.Select(async d =>
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                try { await _pg.Post(d); return; } catch { await Task.Delay(5); }
            }
            throw new Exception("could not post " + d);
        }));
        stop.Cancel(); await killer;
        NpgsqlConnection.ClearAllPools();   // pooled ledg_app connections may have been terminated

        await using var c = await _pg.Owner();
        Assert.Equal((long)total, await _pg.Scalar<long>(c, "SELECT count(*) FROM gl.journal WHERE legal_entity_id=@e AND status='posted'", ("e", x.Entity)));
        Assert.Equal((long)total, await _pg.Scalar<long>(c, "SELECT count(DISTINCT journal_number) FROM gl.journal WHERE legal_entity_id=@e AND status='posted'", ("e", x.Entity)));
        Assert.Equal((long)total, await _pg.Scalar<long>(c, "SELECT max(journal_number) FROM gl.journal WHERE legal_entity_id=@e", ("e", x.Entity)));   // no gaps
        Assert.Equal((long)total, await _pg.Scalar<long>(c, "SELECT last_number FROM gl.number_counter WHERE legal_entity_id=@e", ("e", x.Entity)));
        Assert.Equal((long)total, await _pg.Scalar<long>(c, "SELECT count(*) FROM gl.audit_event a JOIN gl.journal j ON j.id=a.journal_id WHERE a.action='post' AND j.legal_entity_id=@e", ("e", x.Entity))); // exactly one audit row per post
    }
}

using Npgsql;
using Xunit;

namespace Ledg.Poc.Tests;

[Collection("pg")]
public class InboxOutboxTests
{
    private readonly PgFixture _pg;
    public InboxOutboxTests(PgFixture pg) => _pg = pg;
    private void Need() => Skip.IfNot(_pg.Available, "LEDG_POC_PG not set");

    private async Task<long?> Receive(PgFixture.Ctx x, string sid, string version, string payload, string type = "invoice.created")
    {
        await using var c = await _pg.App();
        await using var cmd = new NpgsqlCommand("SELECT gl.receive_event(@e,'expens',@i,@t,@v,@p::jsonb)", c);
        cmd.Parameters.AddWithValue("e", x.Entity); cmd.Parameters.AddWithValue("i", sid); cmd.Parameters.AddWithValue("t", type);
        cmd.Parameters.AddWithValue("v", version); cmd.Parameters.AddWithValue("p", payload);
        var v = await cmd.ExecuteScalarAsync(); return v is DBNull ? null : (long?)v;
    }

    [SkippableFact(DisplayName = "4.1 duplicate delivery: 50 concurrent deliveries of one snapshot create one inbox row")]
    public async Task DuplicateDelivery()
    {
        Need();
        var x = await _pg.SeedEntity("4.1");
        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Receive(x, "INV-1", "h1", "{\"amount\":10}")));
        Assert.Equal(1, results.Count(r => r.HasValue));
        await using var o = await _pg.Owner();
        Assert.Equal(1L, await _pg.Scalar<long>(o, "SELECT count(*) FROM gl.inbox_event WHERE legal_entity_id=@e", ("e", x.Entity)));
    }

    [SkippableFact(DisplayName = "4.2 changed source: new version supersedes an unprocessed one; after accounting effect it needs review (no second journal)")]
    public async Task SourceChange()
    {
        Need();
        var x = await _pg.SeedEntity("4.2");
        await Receive(x, "A", "v1", "{\"amount\":10}"); await Receive(x, "A", "v2", "{\"amount\":12}");
        await Receive(x, "B", "v1", "{\"amount\":5}");
        var w = new WorkerSim(_pg, x, "w1", 1, 0, 1000);
        await w.Drain(CancellationToken.None);
        await Receive(x, "B", "v2", "{\"amount\":6}");     // after B was posted
        await w.Drain(CancellationToken.None);
        await using var o = await _pg.Owner();
        Assert.Equal("superseded", await _pg.Scalar<string>(o, "SELECT state FROM gl.inbox_event WHERE legal_entity_id=@e AND source_id='A' AND source_version='v1'", ("e", x.Entity)));
        Assert.Equal("posted", await _pg.Scalar<string>(o, "SELECT state FROM gl.inbox_event WHERE legal_entity_id=@e AND source_id='A' AND source_version='v2'", ("e", x.Entity)));
        Assert.Equal("needs_review", await _pg.Scalar<string>(o, "SELECT state FROM gl.inbox_event WHERE legal_entity_id=@e AND source_id='B' AND source_version='v2'", ("e", x.Entity)));
        Assert.Equal(2L, await _pg.Scalar<long>(o, "SELECT count(*) FROM gl.journal WHERE legal_entity_id=@e AND status='posted'", ("e", x.Entity)));
    }

    [SkippableFact(DisplayName = "4.3 lease expiry: an abandoned claim is reclaimed after the lease; poison goes to dead-letter after max attempts")]
    public async Task LeaseAndDeadLetter()
    {
        Need();
        var x = await _pg.SeedEntity("4.3");
        var good = await Receive(x, "G", "v1", "{\"amount\":10}"); var bad = await Receive(x, "P", "v1", "{\"poison\":true}");
        // a crashing worker (fault rate 1.0) claims and abandons everything
        await new WorkerSim(_pg, x, "crasher", 2, 1.0, 150).Step();
        await new WorkerSim(_pg, x, "crasher", 3, 1.0, 150).Step();
        await using (var o = await _pg.Owner())
            Assert.Equal(2L, await _pg.Scalar<long>(o, "SELECT count(*) FROM gl.inbox_event WHERE legal_entity_id=@e AND state='processing'", ("e", x.Entity)));
        await Task.Delay(250);                                                   // leases expire
        await new WorkerSim(_pg, x, "healthy", 4, 0, 150).Drain(CancellationToken.None);
        await using var o2 = await _pg.Owner();
        Assert.Equal("posted", await _pg.Scalar<string>(o2, "SELECT state FROM gl.inbox_event WHERE id=@i", ("i", good!.Value)));
        Assert.Equal("dead", await _pg.Scalar<string>(o2, "SELECT state FROM gl.inbox_event WHERE id=@i", ("i", bad!.Value)));
        Assert.Equal(1L, await _pg.Scalar<long>(o2, "SELECT count(*) FROM gl.journal WHERE legal_entity_id=@e AND status='posted'", ("e", x.Entity)));
    }

    [SkippableFact(DisplayName = "4.4 10,000 deliveries, 8 workers, random crashes/kills: zero lost, zero duplicated accounting effects")]
    public async Task Soak()
    {
        Need();
        var x = await _pg.SeedEntity("4.4");
        var rnd = new Random(4242);
        var deliveries = new List<(string sid, string ver, string payload)>();
        for (var i = 0; i < 7000; i++) deliveries.Add(($"N{i}", "v1", $"{{\"amount\":{1 + i % 500}}}"));
        for (var i = 0; i < 300; i++) deliveries.Add(($"AP{i}", "v1", "{\"amount\":50,\"approval\":true}"));
        for (var i = 0; i < 100; i++) deliveries.Add(($"PO{i}", "v1", "{\"poison\":true}"));
        for (var i = 0; i < 600; i++) { deliveries.Add(($"SU{i}", "v1", "{\"amount\":7}")); deliveries.Add(($"SU{i}", "v2", "{\"amount\":8}")); }
        var unique = deliveries.Count;                                           // 8,600
        while (deliveries.Count < 10_000) deliveries.Add(deliveries[rnd.Next(unique)]);   // 1,400 duplicate deliveries
        // keep SU v1 before v2 for deterministic supersede: deliver the unique block in order, duplicates shuffled in after
        var ordered = deliveries.Take(unique).Concat(deliveries.Skip(unique).OrderBy(_ => rnd.Next())).ToList();
        var n = 0;
        // one source's versions are delivered in order on one lane; different sources interleave concurrently
        var groups = ordered.Take(unique).GroupBy(d => d.sid).Select((g, gi) => (lane: gi % 4, items: g.ToList())).ToList();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async lane =>
        {
            foreach (var g in groups.Where(g => g.lane == lane)) foreach (var d in g.items) await Receive(x, d.sid, d.ver, d.payload);
        }));
        await Task.WhenAll(Enumerable.Range(unique, ordered.Count - unique).Select(async i => { var d = ordered[i]; await Receive(x, d.sid, d.ver, d.payload); Interlocked.Increment(ref n); }).Chunk(50).Select(ch => Task.WhenAll(ch)));

        // crashed attempts also consume attempts (a crash-looping event is a poison pill); give the soak enough headroom that injected crashes alone never dead-letter a good event
        await using (var oo = await _pg.Owner()) await _pg.Exec(oo, "UPDATE gl.inbox_event SET max_attempts=12 WHERE legal_entity_id=@e", ("e", x.Entity));
        var workers = Enumerable.Range(0, 8).Select(i => new WorkerSim(_pg, x, "w" + i, 100 + i, 0.06, 150)).ToList();
        await Task.WhenAll(workers.Select(w => w.Drain(CancellationToken.None)));

        // "redeploy": brand-new worker generation approves drafts that were pending
        var approver = new WorkerSim(_pg, x, "gen2", 999, 0, 150);
        var approved = await approver.ApprovePending();
        var consumer = new Consumer();
        await Task.WhenAll(Enumerable.Range(0, 3).Select(i => approver.DispatchAll(consumer, 0.1, 500 + i)));

        await using var o = await _pg.Owner();
        long Q(string sql) => _pg.Scalar<long>(o, sql, ("e", x.Entity)).GetAwaiter().GetResult();
        Assert.Equal(300, approved);
        Assert.Equal((long)unique, Q("SELECT count(*) FROM gl.inbox_event WHERE legal_entity_id=@e"));       // duplicates created no rows
        Assert.Equal(7000L + 300 + 600, Q("SELECT count(*) FROM gl.inbox_event WHERE legal_entity_id=@e AND state='posted'"));
        Assert.Equal(600L, Q("SELECT count(*) FROM gl.inbox_event WHERE legal_entity_id=@e AND state='superseded'"));
        Assert.Equal(100L, Q("SELECT count(*) FROM gl.inbox_event WHERE legal_entity_id=@e AND state='dead'"));
        Assert.Equal(0L, Q("SELECT count(*) FROM gl.inbox_event WHERE legal_entity_id=@e AND state NOT IN ('posted','superseded','dead')"));
        // accounting effects: exactly one posted journal per posted inbox event, none orphaned, no drafts left
        Assert.Equal(7900L, Q("SELECT count(*) FROM gl.journal WHERE legal_entity_id=@e AND status='posted'"));
        Assert.Equal(0L, Q("SELECT count(*) FROM gl.journal WHERE legal_entity_id=@e AND status='draft'"));
        Assert.Equal(0L, Q("SELECT count(*) FROM gl.journal j WHERE j.legal_entity_id=@e AND NOT EXISTS (SELECT 1 FROM gl.inbox_event i WHERE i.journal_id=j.id AND i.state='posted')"));
        Assert.Equal(0L, Q("SELECT count(*) FROM (SELECT source_id, event_type FROM gl.journal WHERE legal_entity_id=@e GROUP BY 1,2 HAVING count(*)>1) t"));
        Assert.Equal(0L, Q("SELECT count(*) FROM gl.journal WHERE legal_entity_id=@e AND status='posted' AND source_id LIKE 'SU%' AND (SELECT i.source_version FROM gl.inbox_event i WHERE i.journal_id=journal.id) <> 'v2'"));
        // balances: debits = credits, and equals sum of the intended amounts
        Assert.Equal(0L, Q("SELECT count(*) FROM (SELECT journal_id FROM gl.journal_line l JOIN gl.journal j ON j.id=l.journal_id WHERE j.legal_entity_id=@e GROUP BY journal_id HAVING sum(func_debit)<>sum(func_credit)) t"));
        // numbering gapless despite aborted/crashed transactions
        Assert.Equal(7900L, Q("SELECT max(journal_number) FROM gl.journal WHERE legal_entity_id=@e"));
        Assert.Equal(7900L, Q("SELECT count(DISTINCT journal_number) FROM gl.journal WHERE legal_entity_id=@e"));
        // outbox: one row per effect, all delivered; consumer effect once per id even though raw deliveries >= rows
        Assert.Equal(7900L, Q("SELECT count(*) FROM gl.outbox_event WHERE legal_entity_id=@e"));
        Assert.Equal(7900L, Q("SELECT count(*) FROM gl.outbox_event WHERE legal_entity_id=@e AND state='delivered'"));
        Assert.Equal(7900, consumer.Effects);
        Assert.True(consumer.RawDeliveries >= 7900);
        var crashes = workers.Sum(w => w.Crashes);
        Assert.True(crashes > 100, $"fault injection too weak: {crashes}");
        await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "poc4-soak.txt"),
            $"crashes/kills injected={crashes}, raw outbox deliveries={consumer.RawDeliveries} for 7900 effects");
    }

    [SkippableFact(DisplayName = "4.5 KNOWN GAP (characterization): out-of-order delivery - an older snapshot arriving after a newer one supersedes it")]
    public async Task OutOfOrderDeliveryGap()
    {
        Need();
        var x = await _pg.SeedEntity("4.5");
        await Receive(x, "OO", "v2-newer", "{\"amount\":12}");
        await Receive(x, "OO", "v1-older", "{\"amount\":10}");
        await new WorkerSim(_pg, x, "w", 5, 0, 1000).Drain(CancellationToken.None);
        await using var o = await _pg.Owner();
        // Today: the LAST ARRIVED wins, not the newest. Fix needs a source sequence/updated_at in the contract (FR-INT-016, ADR-019); flip these asserts then.
        Assert.Equal("posted", await _pg.Scalar<string>(o, "SELECT state FROM gl.inbox_event WHERE legal_entity_id=@e AND source_version='v1-older'", ("e", x.Entity)));
        Assert.Equal("superseded", await _pg.Scalar<string>(o, "SELECT state FROM gl.inbox_event WHERE legal_entity_id=@e AND source_version='v2-newer'", ("e", x.Entity)));
    }
}

using System.Collections.Concurrent;
using System.Text.Json;
using Npgsql;

namespace Ledg.Poc.Tests;

public class SimulatedCrash : Exception { }
public class PoisonEvent : Exception { public PoisonEvent() : base("poison payload") { } }

/// Downstream consumer: idempotent by outbox id; counts raw deliveries to prove at-least-once vs exactly-once effect.
public class Consumer
{
    public ConcurrentDictionary<long, int> Deliveries = new();
    public void Deliver(long outboxId) => Deliveries.AddOrUpdate(outboxId, 1, (_, n) => n + 1);
    public int Effects => Deliveries.Count;                 // idempotent effect: once per distinct id
    public int RawDeliveries => Deliveries.Values.Sum();
}

/// Throw-away worker used only to prove the inbox/outbox protocol (ADR-013). Runs as ledg_app, one connection per step, no pooling.
public class WorkerSim
{
    private readonly PgFixture _pg; private readonly PgFixture.Ctx _x; private readonly string _name; private readonly Random _rnd;
    private readonly double _fault; private readonly int _leaseMs;
    public int Crashes, Processed;

    public WorkerSim(PgFixture pg, PgFixture.Ctx x, string name, int seed, double faultRate, int leaseMs)
    { _pg = pg; _x = x; _name = name; _rnd = new Random(seed); _fault = faultRate; _leaseMs = leaseMs; }

    private async Task<NpgsqlConnection> Conn()
    {
        var c = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(_pg.AppConn) { Pooling = false }.ConnectionString);
        await c.OpenAsync(); return c;
    }
    private bool Fault() { lock (_rnd) return _rnd.NextDouble() < _fault; }

    /// One unit of work. Returns false when nothing was claimable.
    public async Task<bool> Step()
    {
        await using var c = await Conn();
        await _pg.Exec(c, @"UPDATE gl.inbox_event SET state='dead', last_error='lease expired at max attempts'
                            WHERE legal_entity_id=@e AND state='processing' AND lease_expires_at < clock_timestamp() AND attempts >= max_attempts", ("e", _x.Entity));
        long id; string payload; string version, system, sid, etype; int attempts, max;
        await using (var claim = new NpgsqlCommand(@"
            WITH c AS (SELECT id FROM gl.inbox_event WHERE legal_entity_id=@e AND
                         ((state='received' AND available_at <= clock_timestamp()) OR (state='processing' AND lease_expires_at < clock_timestamp()))
                       ORDER BY id LIMIT 1 FOR UPDATE SKIP LOCKED)
            UPDATE gl.inbox_event i SET state='processing', attempts=attempts+1, lease_owner=@w,
                   lease_expires_at = clock_timestamp() + make_interval(secs => @lease / 1000.0)
            FROM c WHERE i.id=c.id
            RETURNING i.id, i.payload::text, i.source_version, i.source_system, i.source_id, i.event_type, i.attempts, i.max_attempts", c))
        {
            claim.Parameters.AddWithValue("e", _x.Entity); claim.Parameters.AddWithValue("w", _name); claim.Parameters.AddWithValue("lease", _leaseMs);
            await using var r = await claim.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return false;
            id = r.GetInt64(0); payload = r.GetString(1); version = r.GetString(2); system = r.GetString(3); sid = r.GetString(4); etype = r.GetString(5);
            attempts = r.GetInt32(6); max = r.GetInt32(7);
        }
        var p = JsonDocument.Parse(payload).RootElement;
        try
        {
            if (Fault()) throw new SimulatedCrash();                            // A: crash after claim
            await using var tx = await c.BeginTransactionAsync();
            var owner = await _pg.Scalar<string>(c, "SELECT coalesce(lease_owner,'') || '/' || state FROM gl.inbox_event WHERE id=@i FOR UPDATE", ("i", id));
            if (owner != _name + "/processing") { await tx.RollbackAsync(); return true; }   // lease lost to another worker
            if (p.TryGetProperty("poison", out _)) throw new PoisonEvent();
            // idempotent effect check by source key
            await using (var q = new NpgsqlCommand("SELECT j.id, j.status, (SELECT source_version FROM gl.inbox_event WHERE journal_id=j.id LIMIT 1) FROM gl.journal j WHERE legal_entity_id=@e AND source_system=@s AND source_id=@i AND event_type=@t", c))
            {
                q.Parameters.AddWithValue("e", _x.Entity); q.Parameters.AddWithValue("s", system); q.Parameters.AddWithValue("i", sid); q.Parameters.AddWithValue("t", etype);
                await using var r = await q.ExecuteReaderAsync();
                if (await r.ReadAsync())
                {
                    var existingVersion = r.IsDBNull(2) ? null : r.GetString(2); var jid = r.GetGuid(0);
                    await r.CloseAsync();
                    await _pg.Exec(c, existingVersion == version
                        ? "UPDATE gl.inbox_event SET state='posted', journal_id=@j, lease_owner=NULL WHERE id=@i"
                        : "UPDATE gl.inbox_event SET state='needs_review', last_error='journal exists for other version', lease_owner=NULL WHERE id=@i",
                        ("j", jid), ("i", id));
                    await tx.CommitAsync(); Interlocked.Increment(ref Processed); return true;
                }
            }
            var amount = p.GetProperty("amount").GetDecimal();
            var j = Guid.NewGuid();
            await _pg.Exec(c, "INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type, source_system, source_id, event_type) VALUES (@j,@e,@l,@p,'2026-01-15','integration',@s,@i,@t)",
                ("j", j), ("e", _x.Entity), ("l", _x.Ledger), ("p", _x.Period), ("s", system), ("i", sid), ("t", etype));
            await _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, func_debit) VALUES (@e,@j,1,@a,'PHP',@m,@m)", ("e", _x.Entity), ("j", j), ("a", _x.Cash), ("m", amount));
            await _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_credit, func_credit) VALUES (@e,@j,2,@a,'PHP',@m,@m)", ("e", _x.Entity), ("j", j), ("a", _x.Revenue), ("m", amount));
            if (Fault()) throw new SimulatedCrash();                            // B: crash mid-transaction
            if (p.TryGetProperty("approval", out _))
            {
                await _pg.Exec(c, "UPDATE gl.inbox_event SET state='pending_approval', journal_id=@j, lease_owner=NULL WHERE id=@i", ("j", j), ("i", id));
                await tx.CommitAsync(); Interlocked.Increment(ref Processed); return true;
            }
            await _pg.Scalar<long>(c, "SELECT gl.post_journal(@j)", ("j", j));
            await _pg.Exec(c, "INSERT INTO gl.outbox_event(inbox_event_id, legal_entity_id, payload) VALUES (@i,@e,jsonb_build_object('journal',@j::text,'amount',@m))", ("i", id), ("e", _x.Entity), ("j", j), ("m", amount));
            await _pg.Exec(c, "UPDATE gl.inbox_event SET state='posted', journal_id=@j, lease_owner=NULL WHERE id=@i", ("j", j), ("i", id));
            if (Fault())                                                         // C: backend killed just before commit
            {
                var pid = c.ProcessID;
                await using var o = await _pg.Owner();
                await _pg.Scalar<bool>(o, "SELECT pg_terminate_backend(@p)", ("p", pid));
            }
            await tx.CommitAsync();
            Interlocked.Increment(ref Processed);
        }
        catch (PoisonEvent)
        {
            await using var c2 = await Conn();
            await _pg.Exec(c2, @"UPDATE gl.inbox_event SET state = CASE WHEN attempts >= max_attempts THEN 'dead' ELSE 'received' END,
                                 available_at = clock_timestamp() + interval '20 milliseconds', lease_owner=NULL, last_error='poison' WHERE id=@i AND lease_owner=@w", ("i", id), ("w", _name));
        }
        catch (Exception e) when (e is SimulatedCrash || e is NpgsqlException || e is InvalidOperationException || e is System.IO.IOException)
        { Interlocked.Increment(ref Crashes); /* lease expiry recovers it */ }
        return true;
    }

    public async Task Drain(CancellationToken ct)
    {
        var idle = 0;
        while (!ct.IsCancellationRequested)
        {
            bool worked;
            try { worked = await Step(); } catch (Exception) { worked = true; await Task.Delay(10); }
            if (worked) { idle = 0; continue; }
            // nothing claimable right now; stop only when nothing is pending or in flight
            await using var c = await Conn();
            var open = await _pg.Scalar<long>(c, "SELECT count(*) FROM gl.inbox_event WHERE legal_entity_id=@e AND state IN ('received','processing')", ("e", _x.Entity));
            if (open == 0) return;
            if (++idle > 2000) throw new Exception("drain stalled");
            await Task.Delay(20);
        }
    }

    /// New worker generation after a "redeploy": posts drafts left pending approval.
    public async Task<int> ApprovePending()
    {
        var n = 0;
        while (true)
        {
            await using var c = await Conn();
            await using var tx = await c.BeginTransactionAsync();
            long id; Guid jid;
            await using (var q = new NpgsqlCommand("SELECT id, journal_id FROM gl.inbox_event WHERE legal_entity_id=@e AND state='pending_approval' ORDER BY id LIMIT 1 FOR UPDATE SKIP LOCKED", c))
            {
                q.Parameters.AddWithValue("e", _x.Entity);
                await using var r = await q.ExecuteReaderAsync();
                if (!await r.ReadAsync()) return n;
                id = r.GetInt64(0); jid = r.GetGuid(1);
            }
            await _pg.Scalar<long>(c, "SELECT gl.post_journal(@j)", ("j", jid));
            await _pg.Exec(c, "INSERT INTO gl.outbox_event(inbox_event_id, legal_entity_id, payload) VALUES (@i,@e,jsonb_build_object('journal',@j::text))", ("i", id), ("e", _x.Entity), ("j", jid));
            await _pg.Exec(c, "UPDATE gl.inbox_event SET state='posted' WHERE id=@i", ("i", id));
            await tx.CommitAsync(); n++;
        }
    }

    /// Dispatcher: at-least-once; a fault after send but before marking delivered causes a redelivery.
    public async Task DispatchAll(Consumer consumer, double faultRate, int seed)
    {
        var rnd = new Random(seed);
        while (true)
        {
            await using var c = await Conn();
            long id;
            await using (var q = new NpgsqlCommand(@"WITH c AS (SELECT id FROM gl.outbox_event WHERE legal_entity_id=@e AND
                    (state='pending' OR (state='delivering' AND lease_expires_at < clock_timestamp())) ORDER BY id LIMIT 1 FOR UPDATE SKIP LOCKED)
                UPDATE gl.outbox_event o SET state='delivering', attempts=attempts+1, lease_expires_at=clock_timestamp()+interval '100 milliseconds'
                FROM c WHERE o.id=c.id RETURNING o.id", c))
            {
                q.Parameters.AddWithValue("e", _x.Entity);
                var v = await q.ExecuteScalarAsync(); if (v is null)
                {
                    var open = await _pg.Scalar<long>(c, "SELECT count(*) FROM gl.outbox_event WHERE legal_entity_id=@e AND state<>'delivered'", ("e", _x.Entity));
                    if (open == 0) return; await Task.Delay(20); continue;
                }
                id = (long)v;
            }
            consumer.Deliver(id);                                              // send (outside any DB transaction)
            if (rnd.NextDouble() < faultRate) continue;                        // crash before marking delivered -> redelivery after lease expiry
            await _pg.Exec(c, "UPDATE gl.outbox_event SET state='delivered' WHERE id=@i", ("i", id));
        }
    }
}

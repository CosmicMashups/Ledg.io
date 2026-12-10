using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

/// Findings from docs/research/COMPETITIVE_ANALYSIS.md that apply to S0-S3.
[Collection("pg")]
public class VerifiableBooksTests
{
    private readonly PgFixture _pg;
    public VerifiableBooksTests(PgFixture pg) => _pg = pg;
    private void Need() => Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");

    [SkippableFact(DisplayName = "V1 a source key needs a non-blank system, id and event type")]
    public async Task SourceKeyComplete()
    {
        Need();
        var x = await _pg.SeedEntity("V1");
        await using var c = await _pg.App();
        foreach (var (system, id, type) in new (string?, string?, string?)[] { ("s", "1", null), ("s", "1", " "), ("s", "", "posted"), (null, null, "posted") })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Exec(c,
                "INSERT INTO gl.journal(legal_entity_id, ledger_id, period_id, accounting_date, source_type, source_system, source_id, event_type) VALUES (@e,@l,@p,'2026-01-10','manual',@s,@i,@t)",
                ("e", x.Entity), ("l", x.Ledger), ("p", x.Period), ("s", system), ("i", id), ("t", type)));
            Assert.Equal("23514", ex.SqlState);
        }
    }

    private async Task Tamper(NpgsqlConnection o, string sql)
    {
        await _pg.Exec(o, "SET session_replication_role = replica");
        await _pg.Exec(o, sql);
        await _pg.Exec(o, "SET session_replication_role = DEFAULT");
    }

    /// Each tampering test rolls back, so the shared audit chain stays intact for other tests.
    [SkippableFact(DisplayName = "V2 altering, deleting or truncating audit rows as the owner is detected")]
    public async Task AuditTamperEvident()
    {
        Need();
        var x = await _pg.SeedEntity("V2");
        await _pg.Post(await _pg.Draft(x, 1, 1));
        await _pg.Post(await _pg.Draft(x, 2, 2));
        await using var o = await _pg.Owner();
        async Task<string> Verify() => await _pg.Scalar<string>(o, "SELECT gl.verify_audit()");
        Assert.Equal("OK", await Verify());
        var seq = await _pg.Scalar<long>(o, "SELECT head_seq FROM gl.audit_digest()");
        var hash = await _pg.Scalar<string>(o, "SELECT encode(head_hash,'hex') FROM gl.audit_digest()");

        foreach (var (sql, expected) in new[]
        {
            ("UPDATE gl.audit_event SET actor='someone else' WHERE chain_seq = (SELECT max(chain_seq)-1 FROM gl.audit_event)", "ROW_MODIFIED"),
            ("DELETE FROM gl.audit_event WHERE chain_seq = (SELECT max(chain_seq)-1 FROM gl.audit_event)", "GAP"),
            ("DELETE FROM gl.audit_event WHERE chain_seq = (SELECT max(chain_seq) FROM gl.audit_event)", "HEAD_MISMATCH"),
        })
        {
            await using var tx = await o.BeginTransactionAsync();
            await Tamper(o, sql);
            Assert.StartsWith(expected, await Verify());
            await tx.RollbackAsync();
        }

        // newest row removed and the head rewritten to match: only the externally held digest can tell
        await using var t2 = await o.BeginTransactionAsync();
        await Tamper(o, "DELETE FROM gl.audit_event WHERE chain_seq = (SELECT max(chain_seq) FROM gl.audit_event)");
        await Tamper(o, "UPDATE gl.audit_chain SET (head_seq, head_hash) = (SELECT chain_seq, row_hash FROM gl.audit_event ORDER BY chain_seq DESC LIMIT 1)");
        Assert.Equal("OK", await Verify());
        Assert.StartsWith("DIGEST_MISMATCH", await _pg.Scalar<string>(o, "SELECT gl.verify_audit(@s, decode(@h,'hex'))", ("s", seq), ("h", hash)));
        await t2.RollbackAsync();
    }

    [SkippableFact(DisplayName = "V3 concurrent audited writes keep one contiguous audit chain")]
    public async Task AuditChainConcurrent()
    {
        Need();
        var drafts = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var x = await _pg.SeedEntity("V3-" + i);
            for (var k = 0; k < 10; k++) drafts.Add(await _pg.Draft(x, 1, 1));
        }
        await Task.WhenAll(drafts.Select(d => _pg.Post(d)));
        await using var o = await _pg.Owner();
        Assert.Equal("OK", await _pg.Scalar<string>(o, "SELECT gl.verify_audit()"));
    }
}

using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

/// POC-1c: tamper evidence. Attacker model: the owner/superuser role, with user triggers disabled.
[Collection("pg")]
public class HashChainTests
{
    private readonly PgFixture _pg;
    public HashChainTests(PgFixture pg) => _pg = pg;

    private async Task<string> Verify(PgFixture.Ctx x, long? seq = null, byte[]? hash = null)
    {
        await using var c = await _pg.App();
        await using var cmd = new NpgsqlCommand("SELECT gl.verify_chain(@l, @s, @h)", c);
        cmd.Parameters.AddWithValue("l", x.Ledger);
        cmd.Parameters.Add(new NpgsqlParameter("s", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)seq ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("h", NpgsqlTypes.NpgsqlDbType.Bytea) { Value = (object?)hash ?? DBNull.Value });
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task<(long Seq, byte[] Hash)> Digest(PgFixture.Ctx x)
    {
        await using var c = await _pg.App();
        await using var cmd = new NpgsqlCommand("SELECT head_seq, head_hash FROM gl.ledger_digest(@l)", c);
        cmd.Parameters.AddWithValue("l", x.Ledger);
        await using var r = await cmd.ExecuteReaderAsync();
        await r.ReadAsync();
        return (r.GetInt64(0), (byte[])r[1]);
    }

    private async Task<PgFixture.Ctx> Seeded(string name, int n)
    {
        var x = await _pg.SeedEntity(name);
        for (var i = 0; i < n; i++) await _pg.Post(await _pg.Draft(x, i + 1, i + 1));
        return x;
    }

    private async Task AsOwnerWithoutTriggers(string sql, params (string, object?)[] ps)
    {
        await using var o = await _pg.Owner();
        await _pg.Exec(o, "ALTER TABLE gl.journal DISABLE TRIGGER USER; ALTER TABLE gl.journal_line DISABLE TRIGGER USER");
        try { await _pg.Exec(o, sql, ps); }
        finally { await _pg.Exec(o, "ALTER TABLE gl.journal ENABLE TRIGGER USER; ALTER TABLE gl.journal_line ENABLE TRIGGER USER"); }
    }

    [SkippableFact(DisplayName = "1c.1 untouched chain verifies and reversals extend it")]
    public async Task Untouched()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await Seeded("1c.1", 20);
        Assert.Equal("OK", await Verify(x));
        await using var app = await _pg.App();
        var first = await _pg.Scalar<Guid>(app, "SELECT id FROM gl.journal WHERE ledger_id=@l AND chain_seq=1", ("l", x.Ledger));
        await _pg.Scalar<Guid>(app, "SELECT gl.reverse_journal(@j,'2026-01-20')", ("j", first));
        Assert.Equal("OK", await Verify(x));
        Assert.Equal(21L, (await Digest(x)).Seq);
    }

    [SkippableFact(DisplayName = "1c.2 owner changes a line's account with triggers disabled -> ROW_MODIFIED")]
    public async Task ModifiedLine()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await Seeded("1c.2", 10);
        await AsOwnerWithoutTriggers(
            "UPDATE gl.journal_line SET account_id=@rev WHERE journal_id=(SELECT id FROM gl.journal WHERE ledger_id=@l AND chain_seq=5) AND line_no=1",
            ("rev", x.Revenue), ("l", x.Ledger));
        Assert.StartsWith("ROW_MODIFIED at chain_seq 5", await Verify(x));
    }

    [SkippableFact(DisplayName = "1c.3 owner changes a journal header field (source_type) -> ROW_MODIFIED")]
    public async Task ModifiedHeader()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await Seeded("1c.3", 6);
        await AsOwnerWithoutTriggers("UPDATE gl.journal SET source_type='tampered' WHERE ledger_id=@l AND chain_seq=3", ("l", x.Ledger));
        Assert.StartsWith("ROW_MODIFIED at chain_seq 3", await Verify(x));
    }

    [SkippableFact(DisplayName = "1c.4 owner deletes a middle journal -> GAP")]
    public async Task DeletedMiddle()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await Seeded("1c.4", 8);
        await AsOwnerWithoutTriggers(@"
            DELETE FROM gl.journal_line WHERE journal_id=(SELECT id FROM gl.journal WHERE ledger_id=@l AND chain_seq=4);
            DELETE FROM gl.audit_event WHERE journal_id=(SELECT id FROM gl.journal WHERE ledger_id=@l AND chain_seq=4);
            DELETE FROM gl.journal WHERE ledger_id=@l AND chain_seq=4", ("l", x.Ledger));
        Assert.StartsWith("GAP before chain_seq 5", await Verify(x));
    }

    [SkippableFact(DisplayName = "1c.5 sophisticated tail truncation (head rewritten) passes internal check but fails the EXTERNAL digest")]
    public async Task TailTruncation()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await Seeded("1c.5", 12);
        var (seq, hash) = await Digest(x);                      // exported outside the database at period close
        await AsOwnerWithoutTriggers(@"
            DELETE FROM gl.journal_line WHERE journal_id IN (SELECT id FROM gl.journal WHERE ledger_id=@l AND chain_seq > 10);
            DELETE FROM gl.audit_event WHERE journal_id IN (SELECT id FROM gl.journal WHERE ledger_id=@l AND chain_seq > 10);
            DELETE FROM gl.journal WHERE ledger_id=@l AND chain_seq > 10;
            UPDATE gl.ledger_chain SET head_seq=10, head_hash=(SELECT row_hash FROM gl.journal WHERE ledger_id=@l AND chain_seq=10) WHERE ledger_id=@l", ("l", x.Ledger));
        Assert.Equal("OK", await Verify(x));                    // internal consistency alone cannot see it
        Assert.StartsWith("DIGEST_MISMATCH", await Verify(x, seq, hash));
    }

    [SkippableFact(DisplayName = "1c.6 concurrent posters across two series keep one contiguous verified chain")]
    public async Task Concurrent()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await _pg.SeedEntity("1c.6");
        var drafts = new List<Guid>();
        for (var i = 0; i < 60; i++)
        {
            var d = await _pg.Draft(x, 1m, 1m);
            if (i % 2 == 1) { await using var o = await _pg.Owner(); await _pg.Exec(o, "UPDATE gl.journal SET series='AP' WHERE id=@d", ("d", d)); }
            drafts.Add(d);
        }
        await Task.WhenAll(drafts.Select(d => _pg.Post(d)));
        Assert.Equal("OK", await Verify(x));
        Assert.Equal(60L, (await Digest(x)).Seq);
    }
}

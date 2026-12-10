using Npgsql;
using Xunit;

namespace Ledg.Db.Tests;

/// POC-1b. Translation algorithm under test (PLACEHOLDER policy, half away from zero at 2 dp):
///   func_i = round(txn_i * rate, 2); residual goes to an explicit rounding line.
public static class Translation
{
    public record Line(string Currency, decimal TxnDebit, decimal TxnCredit);
    public record Out(decimal TxnDebit, decimal TxnCredit, decimal Rate, decimal FuncDebit, decimal FuncCredit, string Currency, bool Rounding);

    public static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    /// Random balanced journal in 1-2 foreign currencies with random rates (8 dp).
    public static (List<Out> Lines, int Count) Generate(Random rnd)
    {
        var lines = new List<Out>();
        var currencies = new[] { ("USD", 2), ("JPY", 0), ("EUR", 2) };
        var groups = rnd.Next(1, 3);
        for (var g = 0; g < groups; g++)
        {
            var (cur, scale) = currencies[rnd.Next(currencies.Length)];
            var rate = Math.Round((decimal)(rnd.NextDouble() * 150 + 0.01), 8);
            var n = rnd.Next(1, 5);                      // n debit lines, then credit side is split into m lines
            var m = rnd.Next(1, 5);
            decimal Amt() => Math.Round((decimal)(rnd.NextDouble() * 100000), scale);
            var debits = Enumerable.Range(0, n).Select(_ => Amt() + (scale == 0 ? 1 : 0.01m)).ToList();
            var total = debits.Sum();
            var credits = new List<decimal>();
            var remaining = total;
            for (var i = 0; i < m - 1; i++)
            {
                var part = Math.Round(remaining * (decimal)rnd.NextDouble() / 2, scale);
                if (part <= 0) continue;
                credits.Add(part); remaining -= part;
            }
            credits.Add(remaining);
            foreach (var d in debits) lines.Add(new Out(d, 0, rate, R(d * rate), 0, cur, false));
            foreach (var c in credits) lines.Add(new Out(0, c, rate, 0, R(c * rate), cur, false));
        }
        var residual = lines.Sum(l => l.FuncDebit) - lines.Sum(l => l.FuncCredit);
        if (residual != 0)
            lines.Add(residual > 0
                ? new Out(0, 0, 1, 0, residual, "PHP", true)
                : new Out(0, 0, 1, -residual, 0, "PHP", true));
        return (lines, lines.Count);
    }
}

public class TranslationPropertyTests
{
    [Fact(DisplayName = "1b.1 in-memory: 100,000 random journals translate to balanced functional totals with bounded residual")]
    public void InMemory100k()
    {
        var seed = int.TryParse(Environment.GetEnvironmentVariable("LEDG_TEST_SEED"), out var s) ? s : 12345;
        var rnd = new Random(seed);
        for (var i = 0; i < 100_000; i++)
        {
            var (lines, _) = Translation.Generate(rnd);
            var fd = lines.Sum(l => l.FuncDebit); var fc = lines.Sum(l => l.FuncCredit);
            Assert.True(fd == fc, $"seed {seed} case {i}: functional unbalanced {fd} vs {fc}");
            foreach (var cur in lines.Where(l => !l.Rounding).Select(l => l.Currency).Distinct())
            {
                var g = lines.Where(l => !l.Rounding && l.Currency == cur);
                Assert.True(g.Sum(l => l.TxnDebit) == g.Sum(l => l.TxnCredit), $"seed {seed} case {i}: {cur} group unbalanced");
            }
            var r = lines.Where(l => l.Rounding).Sum(l => l.FuncDebit + l.FuncCredit);
            var nonRounding = lines.Count(l => !l.Rounding);
            Assert.True(r <= 0.005m * nonRounding + 0.0000001m, $"seed {seed} case {i}: residual {r} too large for {nonRounding} lines");
        }
    }

    [Fact(DisplayName = "1b.2 allocation: splitting an amount N ways (largest-remainder) always sums exactly")]
    public void AllocationSumsExactly()
    {
        var rnd = new Random(777);
        for (var i = 0; i < 100_000; i++)
        {
            var total = Math.Round((decimal)(rnd.NextDouble() * 1_000_000), 2);
            var n = rnd.Next(1, 12);
            var w = Enumerable.Range(0, n).Select(_ => (decimal)rnd.Next(1, 100)).ToArray();
            var ws = w.Sum();
            var raw = w.Select(x => total * x / ws).ToArray();
            var floor = raw.Select(x => Math.Floor(x * 100) / 100).ToArray();
            var cents = (int)Math.Round((total - floor.Sum()) * 100);
            var order = raw.Select((x, idx) => (idx, rem: x * 100 - Math.Floor(x * 100))).OrderByDescending(t => t.rem).Take(cents).Select(t => t.idx).ToHashSet();
            var res = floor.Select((x, idx) => order.Contains(idx) ? x + 0.01m : x).ToArray();
            Assert.Equal(total, res.Sum());
        }
    }
}

[Collection("pg")]
public class MultiCurrencyDbTests
{
    private readonly PgFixture _pg;
    public MultiCurrencyDbTests(PgFixture pg) => _pg = pg;

    [SkippableFact(DisplayName = "1b.3 db: 2,000 random multi-currency journals post; every committed journal balances in functional and per-currency bases")]
    public async Task RandomJournalsPostAndBalance()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var cases = int.TryParse(Environment.GetEnvironmentVariable("LEDG_TEST_DB_CASES"), out var n) ? n : 2000;
        var x = await _pg.SeedEntity("1b");
        Guid rounding;
        await using (var o = await _pg.Owner())
            rounding = await _pg.Scalar<Guid>(o, "INSERT INTO gl.account(legal_entity_id, code, name, account_type) VALUES (@e,'9999','FX rounding','expense') RETURNING id", ("e", x.Entity));
        var rnd = new Random(2468);
        for (var i = 0; i < cases; i++)
        {
            var (lines, _) = Translation.Generate(rnd);
            await using var c = await _pg.App();
            await using var tx = await c.BeginTransactionAsync();
            var id = Guid.NewGuid();
            await _pg.Exec(c, "INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type) VALUES (@id,@e,@l,@p,'2026-01-10','manual')",
                ("id", id), ("e", x.Entity), ("l", x.Ledger), ("p", x.Period));
            var no = 1;
            foreach (var l in lines)
                await _pg.Exec(c, @"INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, txn_credit, rate, func_debit, func_credit, is_rounding)
                                    VALUES (@e,@id,@n,@a,@cur,@td,@tc,@r,@fd,@fc,@rd)",
                    ("e", x.Entity), ("id", id), ("n", no++), ("a", l.Rounding ? rounding : (no % 2 == 0 ? x.Cash : x.Revenue)),
                    ("cur", l.Currency), ("td", l.TxnDebit), ("tc", l.TxnCredit), ("r", l.Rate), ("fd", l.FuncDebit), ("fc", l.FuncCredit), ("rd", l.Rounding));
            await tx.CommitAsync();
            await _pg.Post(id);
        }
        await using var chk = await _pg.Owner();
        Assert.Equal(0L, await _pg.Scalar<long>(chk,
            @"SELECT count(*) FROM (SELECT l.journal_id FROM gl.journal_line l JOIN gl.journal j ON j.id=l.journal_id
                WHERE j.status='posted' AND j.legal_entity_id=@e GROUP BY l.journal_id HAVING sum(func_debit) <> sum(func_credit)) t", ("e", x.Entity)));
        Assert.Equal((long)cases, await _pg.Scalar<long>(chk, "SELECT count(*) FROM gl.journal WHERE status='posted' AND legal_entity_id=@e", ("e", x.Entity)));
    }

    [SkippableFact(DisplayName = "1b.4 db: journal balanced in PHP but not in USD is rejected")]
    public async Task BalancedInFunctionalButNotInTxnIsRejected()
    {
        Skip.IfNot(_pg.Available, "LEDG_TEST_PG not set");
        var x = await _pg.SeedEntity("1b4");
        await using var c = await _pg.App();
        var id = Guid.NewGuid();
        await _pg.Exec(c, "INSERT INTO gl.journal(id, legal_entity_id, ledger_id, period_id, accounting_date, source_type) VALUES (@id,@e,@l,@p,'2026-01-10','manual')",
            ("id", id), ("e", x.Entity), ("l", x.Ledger), ("p", x.Period));
        // 100 USD @ 56 = 5600 Dr ; 99 USD @ 56.56565656 = 5600.0000 Cr -> PHP balances, USD does not
        await _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_debit, rate, func_debit) VALUES (@e,@id,1,@a,'USD',100,56,5600)", ("e", x.Entity), ("id", id), ("a", x.Cash));
        await _pg.Exec(c, "INSERT INTO gl.journal_line(legal_entity_id, journal_id, line_no, account_id, txn_currency, txn_credit, rate, func_credit) VALUES (@e,@id,2,@a,'USD',99,56.56565656,5600)", ("e", x.Entity), ("id", id), ("a", x.Revenue));
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _pg.Post(id));
        Assert.Contains("unbalanced in USD", ex.MessageText);
    }
}

using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Prepayment;

namespace Qmbs.Tests;

/// <summary>Executable versions of the propositions in the theory notes (MBS_Theory.pdf).</summary>
public class TheoryTests
{
    private const double R = 0.065 / 12;
    private const int N = 360;

    private static MortgagePool Pool(double wac = 0.065) => new("P", 100, wac, wac, N);

    private static IReadOnlyList<CashflowRow> Project(double cpr) => StaticCashflowProjector.Project(Pool(), new ConstantCprModel(cpr).ToSpec(0));

    [Fact] // Theorem 2.2
    public void Level_payment_amortizes_to_zero_and_equals_pv_of_payments()
    {
        double m = 100 * R / (1 - Math.Pow(1 + R, -N));
        var rows = Project(0);
        foreach (var r in rows) Assert.Equal(m, r.Interest + r.ScheduledPrincipal, 10);
        Assert.Equal(0, rows[^1].EndBalance, 9);
        double pv = Enumerable.Range(1, N).Sum(t => m * Math.Pow(1 + R, -t));
        Assert.Equal(100, pv, 10);
    }

    [Fact] // Corollary 2.3
    public void Remaining_balance_closed_form()
    {
        var rows = Project(0);
        foreach (int t in new[] { 1, 60, 180, 359 })
        {
            double expected = 100 * (Math.Pow(1 + R, N) - Math.Pow(1 + R, t)) / (Math.Pow(1 + R, N) - 1);
            Assert.Equal(expected, rows[t - 1].EndBalance, 9);
        }
    }

    [Fact] // Proposition 2.4
    public void Scheduled_principal_grows_geometrically()
    {
        var rows = Project(0);
        for (int t = 0; t < N - 1; t++) Assert.Equal(rows[t].ScheduledPrincipal * (1 + R), rows[t + 1].ScheduledPrincipal, 10);
    }

    [Fact] // Proposition 4.3 and the 6% CPR example
    public void Smm_cpr_conversion()
    {
        Assert.Equal(0.005143, PrepaymentMath.CprToSmm(0.06), 6);
        Assert.Equal(0.06, PrepaymentMath.SmmToCpr(PrepaymentMath.CprToSmm(0.06)), 14);
        Assert.True(PrepaymentMath.CprToSmm(0.06) > 0.06 / 12);
    }

    [Fact] // Section 4.3
    public void Psa_ramp()
    {
        Assert.Equal(0.002, PrepaymentMath.PsaCpr(1, 100), 14);
        Assert.Equal(0.06, PrepaymentMath.PsaCpr(30, 100), 14);
        Assert.Equal(0.06, PrepaymentMath.PsaCpr(200, 100), 14);
        Assert.Equal(0.024, PrepaymentMath.PsaCpr(6, 200), 14);
    }

    [Fact] // Theorem 4.4: pool = scheduled loan × survival factor
    public void Survival_factor_representation()
    {
        var sched = Project(0);
        var pre = StaticCashflowProjector.Project(Pool(), new PsaModel(250).ToSpec(0));
        double q = 1;
        for (int t = 0; t < N; t++)
        {
            double smm = PrepaymentMath.CprToSmm(pre[t].Cpr);
            Assert.Equal(q * sched[t].ScheduledPrincipal, pre[t].ScheduledPrincipal, 9);
            Assert.Equal(smm * q * sched[t].EndBalance, pre[t].Prepayment, 9);
            q *= 1 - smm;
            Assert.Equal(q * sched[t].EndBalance, pre[t].EndBalance, 9);
        }
    }

    [Theory] // Proposition 4.6
    [InlineData(0.0)]
    [InlineData(0.06)]
    [InlineData(0.35)]
    public void Total_principal_is_fixed(double cpr) => Assert.Equal(100, Project(cpr).Sum(r => r.Principal), 9);

    [Fact] // Proposition 4.8 and Corollary 4.5
    public void Wal_identity_and_monotonicity()
    {
        var rows = Project(0.08);
        double viaBalances = rows.Sum(r => r.BeginBalance) / 12 / 100;
        Assert.Equal(viaBalances, StaticCashflowProjector.WeightedAverageLife(rows), 10);
        Assert.True(StaticCashflowProjector.WeightedAverageLife(Project(0.15)) < StaticCashflowProjector.WeightedAverageLife(rows));
        var slow = Project(0.05);
        var fast = Project(0.20);
        for (int t = 0; t < N; t++) Assert.True(fast[t].EndBalance <= slow[t].EndBalance + 1e-12);
    }

    [Fact] // Faster prepayment reduces total interest (Sec. 4.6 remark)
    public void Faster_prepayment_reduces_interest()
        => Assert.True(Project(0.2).Sum(r => r.Interest) < Project(0.05).Sum(r => r.Interest));

    [Fact] // Proposition 10.1
    public void Po_gains_and_io_loses_from_faster_prepayment()
    {
        double[] d = Enumerable.Range(1, N).Select(t => Math.Pow(1 + 0.04 / 12, -t)).ToArray();
        (double Io, double Po) Value(double cpr)
        {
            var rows = Project(cpr);
            return (rows.Select((r, i) => r.Interest * d[i]).Sum(), rows.Select((r, i) => r.Principal * d[i]).Sum());
        }
        var slow = Value(0.05);
        var fast = Value(0.25);
        Assert.True(fast.Po > slow.Po);
        Assert.True(fast.Io < slow.Io);
    }

    [Fact] // Proposition 1.6: option-free bonds have positive convexity
    public void Option_free_bond_has_positive_convexity()
    {
        var rows = Project(0.06);
        double P(double y) => rows.Sum(r => r.Total * Math.Exp(-y * r.Period / 12.0));
        const double h = 1e-3;
        Assert.True(P(0.05 + h) + P(0.05 - h) - 2 * P(0.05) > 0);
    }

    [Fact] // Lemma 2.5
    public void Annuity_factor_is_balance_independent()
    {
        double a = ManagedKernel.AnnuityFactor(R, 300);
        Assert.Equal(R / (1 - Math.Pow(1 + R, -300)), a, 15);
        Assert.Equal(1.0 / 120, ManagedKernel.AnnuityFactor(0, 120), 15);
    }
}

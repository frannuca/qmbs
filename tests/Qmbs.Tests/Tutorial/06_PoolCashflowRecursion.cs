using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Prepayment;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 06 — Theory Sec. 4.5–4.8 (the recursion, Thm. 4.4, Prop. 4.6, Def. 4.7, Prop. 4.8).
/// Each month: scheduled principal from the level payment on the current balance, then prepayment = SMM × (balance −
/// scheduled), interest at the net coupon, and the balance rolls forward. This one loop is the heart of both kernels
/// (ManagedKernel.SimulatePath and kernel.cpp simulate_path) and of <see cref="StaticCashflowProjector"/>.
/// </summary>
public class PoolCashflowRecursion
{
    private const int N = 360;
    private static readonly MortgagePool Pool = new("P", 100, 0.065, 0.065, N);

    private static IReadOnlyList<CashflowRow> Project(IPrepaymentModel model) => StaticCashflowProjector.Project(Pool, model.ToSpec(0));

    [Fact]
    public void Step1_One_month_of_the_recursion_by_hand()
    {
        var row = Project(new ConstantCprModel(0.12))[0];
        double r = 0.065 / 12, payment = 100 * ManagedKernel.AnnuityFactor(r, N);
        double scheduled = payment - 100 * r;
        double smm = PrepaymentMath.CprToSmm(0.12);
        Assert.Equal(scheduled, row.ScheduledPrincipal, 12);
        Assert.Equal(smm * (100 - scheduled), row.Prepayment, 12); // prepay what is left after the scheduled payment
        Assert.Equal(100 * r, row.Interest, 12);
        Assert.Equal(100 - scheduled - smm * (100 - scheduled), row.EndBalance, 12);
    }

    [Fact]
    public void Step2_The_pool_is_the_scheduled_loan_times_a_survival_factor()
    {
        // Thm. 4.4: with Q_t = Π(1 − SMM_k), every pool quantity is Q times the no-prepayment loan's.
        var scheduledLoan = Project(new ConstantCprModel(0));
        var pool = Project(new PsaModel(250));
        double q = 1;
        for (int t = 0; t < N; t++)
        {
            double smm = PrepaymentMath.CprToSmm(pool[t].Cpr);
            Assert.Equal(q * scheduledLoan[t].ScheduledPrincipal, pool[t].ScheduledPrincipal, 9);
            Assert.Equal(smm * q * scheduledLoan[t].EndBalance, pool[t].Prepayment, 9);
            q *= 1 - smm;
            Assert.Equal(q * scheduledLoan[t].EndBalance, pool[t].EndBalance, 9);
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.06)]
    [InlineData(0.35)]
    public void Step3_Prepayment_changes_when_principal_arrives_never_how_much(double cpr)
    {
        // Prop. 4.6: total principal = B₀ at any speed. Speed only moves it in time.
        Assert.Equal(100, Project(new ConstantCprModel(cpr)).Sum(r => r.Principal), 9);
    }

    [Fact]
    public void Step4_Faster_prepayment_means_less_total_interest()
    {
        Assert.True(Project(new ConstantCprModel(0.20)).Sum(r => r.Interest) < Project(new ConstantCprModel(0.05)).Sum(r => r.Interest));
    }

    [Fact]
    public void Step5_Weighted_average_life_measures_when_principal_comes_back()
    {
        // Def. 4.7: WAL = Σ t·Principal_t / Σ Principal_t (in years). Prop. 4.8: it equals Σ balances / B₀ / 12.
        var rows = Project(new ConstantCprModel(0.08));
        double wal = StaticCashflowProjector.WeightedAverageLife(rows);
        Assert.Equal(rows.Sum(r => r.BeginBalance) / 12 / 100, wal, 10);

        // Faster speeds shorten it: about 20 years with no prepayment, about 4 at 25% CPR.
        Assert.InRange(StaticCashflowProjector.WeightedAverageLife(Project(new ConstantCprModel(0))), 19, 21);
        Assert.InRange(StaticCashflowProjector.WeightedAverageLife(Project(new ConstantCprModel(0.25))), 3, 4.5);
    }

    [Fact]
    public void Step6_The_Monte_Carlo_kernel_runs_the_same_recursion_along_each_rate_path()
    {
        // With zero volatility every path sees the same rates, so the kernel must reproduce the static projection.
        const double marketRate = 0.055; // 1% incentive: the refinancing term is active
        var rates = new RatePathSpec(N, 1.0 / 12, Kappa: 0.1, Sigma: 0, Enumerable.Repeat(0.04, N).ToArray(),
            Enumerable.Repeat(marketRate, N).ToArray(), MortgageSlope: 1, DiscountConvention.Simple);
        var prepay = new RefinanceModel { BurnoutBeta = 10 }.ToSpec(0);
        var paths = ManagedKernel.Instance.Simulate(Pool.ToSpec(), rates, prepay, new SimulationSpec(1, 1, Antithetic: false));
        var rows = StaticCashflowProjector.Project(Pool, prepay, rates.MortgageIntercept);
        for (int t = 0; t < N; t++)
        {
            Assert.Equal(rows[t].Interest, paths.Interest[t], 12);
            Assert.Equal(rows[t].ScheduledPrincipal, paths.ScheduledPrincipal[t], 12);
            Assert.Equal(rows[t].Prepayment, paths.Prepayment[t], 12);
        }
    }
}

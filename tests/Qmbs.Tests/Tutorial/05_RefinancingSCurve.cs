using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Prepayment;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 05 — Theory Sec. 4.4 (S-curve, seasoning, seasonality, burnout).
/// The structural model that makes an MBS an option:
/// CPR = ramp(age) · ( turnover · seasonality[month] + refiMax / (1 + e^{−slope·(incentive − midpoint)}) · e^{−β·burn} ),
/// with incentive = WAC − market mortgage rate. Code: <see cref="RefinanceModel"/> and <see cref="ManagedKernel.Cpr"/>.
/// </summary>
public class RefinancingSCurve
{
    private static readonly RefinanceModel Model = new(); // defaults = the worked example of Sec. 12
    private static PrepaymentSpec Spec => Model.ToSpec(0);

    [Fact]
    public void Step1_At_the_midpoint_incentive_refinancing_runs_at_half_its_maximum()
    {
        Assert.Equal(Model.TurnoverCpr + Model.RefiMaxCpr / 2, Model.CprAtIncentive(Model.RefiMidpoint), 14);
    }

    [Fact]
    public void Step2_The_S_curve_rises_with_incentive_and_saturates_at_both_ends()
    {
        double[] incentives = [-0.03, -0.01, 0, 0.005, 0.01, 0.02, 0.04];
        var cprs = incentives.Select(Model.CprAtIncentive).ToArray();
        for (int k = 1; k < cprs.Length; k++) Assert.True(cprs[k] > cprs[k - 1]);

        // Out of the money only turnover remains; deep in the money refinancing is at its plateau.
        Assert.Equal(Model.TurnoverCpr, Model.CprAtIncentive(-0.05), 4);
        Assert.Equal(Model.TurnoverCpr + Model.RefiMaxCpr, Model.CprAtIncentive(0.06), 4);
    }

    [Fact]
    public void Step3_New_loans_prepay_slowly_until_they_season()
    {
        // ramp = min(age / 30, 1): a 15-month-old loan prepays at half the seasoned speed.
        double seasoned = ManagedKernel.Cpr(Spec, 60, 0, 0.01, 0);
        Assert.Equal(seasoned / 2, ManagedKernel.Cpr(Spec, 15, 0, 0.01, 0), 14);
        Assert.Equal(seasoned, ManagedKernel.Cpr(Spec, 30, 0, 0.01, 0), 14);
    }

    [Fact]
    public void Step4_Seasonality_moves_turnover_by_calendar_month()
    {
        var spec = (Model with { Seasonality = RefinanceModel.TypicalSeasonality }).ToSpec(0);
        Assert.Equal(1.0, RefinanceModel.TypicalSeasonality.Average(), 2); // on average it changes nothing

        double january = ManagedKernel.Cpr(spec, 60, 0, -0.05, 0), july = ManagedKernel.Cpr(spec, 60, 6, -0.05, 0);
        Assert.True(july > january); // people move in summer
        Assert.Equal(1.20 / 0.80, (july - Refi(-0.05)) / (january - Refi(-0.05)), 6);

        static double Refi(double incentive) => Model.CprAtIncentive(incentive) - Model.TurnoverCpr;
    }

    [Fact]
    public void Step5_Burnout_dampens_refinancing_once_the_pool_has_been_in_the_money()
    {
        // burn = Σ max(incentive, 0)·Δt. After a year 1% in the money, burn = 0.01; with β = 50 the refinancing
        // term is multiplied by e^{−0.5}. The borrowers who could refinance already did.
        var spec = (Model with { BurnoutBeta = 50 }).ToSpec(0);
        double fresh = ManagedKernel.Cpr(spec, 60, 0, 0.01, burn: 0);
        double burnt = ManagedKernel.Cpr(spec, 60, 0, 0.01, burn: 0.01);
        Assert.Equal(Model.TurnoverCpr + (fresh - Model.TurnoverCpr) * Math.Exp(-0.5), burnt, 14);
    }

    [Fact]
    public void Step6_A_rate_dependent_model_needs_a_mortgage_rate_path_to_project_cash_flows()
    {
        var pool = new MortgagePool("P", 100, 0.065, 0.06, 360, Wala: 30);
        Assert.Throws<ArgumentException>(() => StaticCashflowProjector.Project(pool, Spec));

        // Market rate 5%: the borrowers are 1.5% in the money. At 8% they are 1.5% out of the money.
        var low = StaticCashflowProjector.Project(pool, Spec, Enumerable.Repeat(0.05, 360).ToArray());
        var high = StaticCashflowProjector.Project(pool, Spec, Enumerable.Repeat(0.08, 360).ToArray());
        Assert.True(low[0].Cpr > 0.30 && high[0].Cpr < 0.07);
        Assert.True(StaticCashflowProjector.WeightedAverageLife(low) < StaticCashflowProjector.WeightedAverageLife(high) / 2);
        // Which path rates will follow is unknown: that is why Tutorials 9–11 simulate them.
    }
}

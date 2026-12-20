using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 15 — Theory Sec. 11 (Remark 11.1).
/// A CMO redistributes the same collateral cash flows among tranches by rules: sequential tranches take principal in
/// order; a PAC is paid on a schedule that holds for any speed inside its PSA band, with a support tranche absorbing
/// the difference; a residual gets whatever is left. Code: src/Qmbs.Instruments/Cmo.cs.
/// </summary>
public class CmoWaterfall
{
    private static readonly MortgagePool Collateral = new("C", 1000, 0.0675, 0.06, 360);
    private static readonly MonteCarloEngine Engine = new(ManagedKernel.Instance);

    /// <summary>One deterministic path at a constant PSA speed (σ = 0), so each month can be checked by hand.</summary>
    private static Scenario AtPsa(ICashflowStructure deal, double psa)
        => Engine.Simulate(deal, new PsaModel(psa), Fixtures.HullWhiteMarket(0.0),
            new PricingSettings(new SimulationSpec(1, 1, false), ComputeRisk: false));

    private static CmoDeal Sequential => new("SEQ", Collateral,
    [
        new TrancheDefinition("A", 400, 0.05),
        new TrancheDefinition("B", 300, 0.055),
        new TrancheDefinition("C", 250, 0.06),
    ]);

    [Fact]
    public void Step1_Tranches_plus_residual_receive_exactly_the_collateral_cash_flows()
    {
        // Remark 11.1: the structure creates no money. 50 of face is left unsold, so the residual "R" owns it.
        var sc = AtPsa(Sequential, 200);
        var collateral = sc.Paths.TotalCashflow();
        for (int i = 0; i < collateral.Length; i++)
            Assert.Equal(collateral[i], sc.Securities.Sum(s => s.Interest[i] + s.Principal[i]), 9);
        Assert.Equal(0, sc.Security(CmoDeal.ResidualName).Face); // priced in currency, not per 100
    }

    [Fact]
    public void Step2_Sequential_tranches_are_paid_principal_one_after_another()
    {
        var sc = AtPsa(Sequential, 200);
        var a = sc.Security("A").Principal;
        var b = sc.Security("B").Principal;
        int firstB = Array.FindIndex(b, v => v > 0);
        Assert.Equal(400, a.Take(firstB + 1).Sum(), 9); // A is retired in the month B starts
        Assert.True(MonteCarloEngine.WeightedAverageLife(sc, sc.Security("A")) < MonteCarloEngine.WeightedAverageLife(sc, sc.Security("B")));
    }

    [Fact]
    public void Step3_Each_tranche_earns_its_own_coupon_and_the_excess_interest_goes_to_the_residual()
    {
        var sc = AtPsa(Sequential, 200);
        Assert.Equal(400 * 0.05 / 12, sc.Security("A").Interest[0], 12);
        Assert.Equal(300 * 0.055 / 12, sc.Security("B").Interest[0], 12);
        double excess = 1000 * 0.06 / 12 - (400 * 0.05 + 300 * 0.055 + 250 * 0.06) / 12;
        Assert.Equal(excess, sc.Security(CmoDeal.ResidualName).Interest[0], 12);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(180)]
    [InlineData(300)]
    public void Step4_A_PAC_follows_its_schedule_at_any_speed_inside_the_band(double psa)
    {
        // The schedule is the month-by-month minimum of collateral principal at the two band speeds.
        var deal = CmoDeal.StructurePacSupport("PAC", Collateral, new PacBand(100, 300), 0.055, 0.06);
        var pac = AtPsa(deal, psa).Security("PAC").Principal;
        double balance = deal.Tranches[0].Balance;
        for (int i = 0; i < 360; i++)
        {
            balance -= pac[i];
            Assert.Equal(deal.PacTargetBalance[i], balance, 6);
        }
    }

    [Fact]
    public void Step5_The_support_tranche_absorbs_the_prepayment_risk()
    {
        // The PAC's average life barely moves across the band; the support's swings widely.
        var deal = CmoDeal.StructurePacSupport("PAC", Collateral, new PacBand(100, 300), 0.055, 0.06);
        double Wal(string name, double psa)
        {
            var sc = AtPsa(deal, psa);
            return MonteCarloEngine.WeightedAverageLife(sc, sc.Security(name));
        }
        double pacSwing = Wal("PAC", 100) - Wal("PAC", 300);
        double supportSwing = Wal("SUP", 100) - Wal("SUP", 300);
        Assert.InRange(pacSwing, -1e-9, 1e-9);
        Assert.True(supportSwing > 5);

        // Far outside the band the support is used up and the PAC "breaks": it is paid ahead of schedule.
        Assert.True(Wal("PAC", 800) < Wal("PAC", 300) - 0.5);
    }
}

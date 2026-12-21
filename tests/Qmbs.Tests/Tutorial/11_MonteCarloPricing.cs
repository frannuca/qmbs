using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 11 — Theory Sec. 6 (Thm. 6.1, Eq. 2) and Sec. 8 (Prop. 8.1, 8.2).
/// Price = E[Σ discounted cash flows] under the risk-neutral measure, estimated by averaging over simulated paths.
/// <see cref="MonteCarloEngine"/> does it in three moves: Simulate (rates + pool recursion, in a kernel), Allocate (to
/// securities), PresentValues (discount each path). Code: src/Qmbs.Pricing/MonteCarloEngine.cs.
/// </summary>
public class MonteCarloPricing
{
    private static readonly MonteCarloEngine Engine = new(ManagedKernel.Instance);
    private static readonly PassThrough Security = new(Fixtures.ToyPool);

    private static Scenario Simulate(int paths, bool antithetic = true, ulong seed = 7, IPrepaymentModel? model = null)
        => Engine.Simulate(Security, model ?? new RefinanceModel(), Fixtures.ToyMarket(),
            Fixtures.ToySettings(paths, antithetic) with { Simulation = new SimulationSpec(paths, seed, antithetic) });

    [Fact]
    public void Step1_The_price_is_the_average_of_the_path_present_values()
    {
        var scenario = Simulate(2000);
        var tranche = scenario.Securities[0];
        double[] pathValues = Engine.PathValues(scenario, tranche, spread: 0);
        var estimate = Engine.Price(scenario, tranche, 0, antithetic: true);
        Assert.Equal(pathValues.Average() * 100 / tranche.Face, estimate.Price, 10);

        // Paths disagree a lot: when rates fall the pool prepays fast and is worth more.
        Assert.True(pathValues.Max() - pathValues.Min() > 10);
    }

    [Fact]
    public void Step2_With_no_volatility_and_a_fixed_speed_Monte_Carlo_collapses_to_static_discounting()
    {
        // σ = 0: every path sits at r₀ = 4%; constant CPR: the cash flows are those of Tutorial 06. Simple monthly
        // discounting at 4% is exactly a 4% mortgage yield (Tutorial 07). Each block of the engine is just that.
        var market = Fixtures.ToyMarket(0.04, sigma: 0);
        var scenario = Engine.Simulate(Security, new ConstantCprModel(0.08), market, Fixtures.ToySettings(2));
        var rows = StaticCashflowProjector.Project(Fixtures.ToyPool, new ConstantCprModel(0.08).ToSpec(0));
        double mc = Engine.Price(scenario, scenario.Securities[0], 0, true).Price;
        Assert.Equal(StaticAnalytics.PriceFromYield(rows, 100, 0.04), mc, 9);
    }

    [Fact]
    public void Step3_The_standard_error_falls_like_one_over_root_paths()
    {
        // Prop. 8.1: SE = s/√n. Four times the paths, half the error.
        double se1 = Engine.Price(Simulate(4000), Simulate(4000).Securities[0], 0, true).StdError!.Value;
        var big = Simulate(16000);
        double se4 = Engine.Price(big, big.Securities[0], 0, true).StdError!.Value;
        Assert.Equal(2.0, se1 / se4, 0.3);
    }

    [Fact]
    public void Step4_Antithetic_pairs_cancel_much_of_the_noise()
    {
        // Prop. 8.2: path 2k uses Z, path 2k+1 uses −Z. Their average has a lower variance because the price is
        // monotone in the rate shocks. The error is estimated on pair averages, never on the raw paths.
        var plain = Simulate(8000, antithetic: false);
        var anti = Simulate(8000, antithetic: true);
        double sePlain = Engine.Price(plain, plain.Securities[0], 0, false).StdError!.Value;
        double seAnti = Engine.Price(anti, anti.Securities[0], 0, true).StdError!.Value;
        Assert.True(seAnti < 0.6 * sePlain, $"antithetic {seAnti} vs plain {sePlain}");
    }

    [Fact]
    public void Step5_Results_are_reproducible_from_the_seed()
    {
        // Each path has its own random stream (seed, path), so results do not depend on threads or run order.
        var a = Simulate(1000, seed: 42);
        var b = Simulate(1000, seed: 42);
        var c = Simulate(1000, seed: 43);
        Assert.Equal(a.Paths.ShortRate, b.Paths.ShortRate);
        Assert.NotEqual(a.Paths.ShortRate, c.Paths.ShortRate);
    }

    [Fact]
    public void Step6_Mean_cash_flows_show_what_the_model_expects_the_pool_to_pay()
    {
        var scenario = Simulate(2000);
        var tranche = scenario.Securities[0];
        double[] meanPrincipal = MonteCarloEngine.MeanByStep(scenario.Paths, tranche.Principal);
        Assert.Equal(100, meanPrincipal.Sum(), 9);                        // Prop. 4.6 survives averaging
        Assert.InRange(MonteCarloEngine.WeightedAverageLife(scenario, tranche), 3, 12); // path-average WAL in years
    }
}

using Qmbs.Instruments;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 12 — Theory Sec. 9 (Def. 9.2 Z-spread, Def. 9.3 OAS, Def. 9.4 option cost, Thm. 9.6).
/// The model price rarely equals the market price. The OAS is the constant spread over every simulated short-rate path
/// that closes the gap; the Z-spread does the same on the single zero-volatility path; their difference is what the
/// prepayment option costs the investor. Code: MonteCarloEngine.SolveSpread, ValuationService.Value
/// (src/Qmbs.Pricing/Valuation.cs).
/// </summary>
public class OptionAdjustedSpread
{
    private static readonly MonteCarloEngine Engine = new(Qmbs.Kernels.ManagedKernel.Instance);

    private static ValuationRequest Request(IReadOnlyDictionary<string, double>? marketPrices = null)
        => new(new PassThrough(Fixtures.ToyPool), new RefinanceModel(), Fixtures.ToyMarket(0.04), Fixtures.ToySettings(4000), marketPrices);

    [Fact]
    public void Step1_The_model_price_falls_as_the_spread_rises()
    {
        // Thm. 9.6: cash flows are fixed while only the discount spread changes, so P(s) is strictly decreasing and
        // the OAS is unique.
        var r = Request();
        var scenario = Engine.Simulate(r.Structure, r.Prepayment, r.Market, r.Settings);
        var sec = scenario.Securities[0];
        double[] prices = new[] { -0.01, 0, 0.005, 0.01, 0.02 }.Select(s => Engine.Price(scenario, sec, s, true).Price).ToArray();
        for (int k = 1; k < prices.Length; k++) Assert.True(prices[k] < prices[k - 1]);
    }

    [Fact]
    public void Step2_The_OAS_recovers_the_spread_that_produced_a_price()
    {
        var r = Request();
        var scenario = Engine.Simulate(r.Structure, r.Prepayment, r.Market, r.Settings);
        var sec = scenario.Securities[0];
        double priceAt80bp = Engine.Price(scenario, sec, 0.008, true).Price;
        Assert.Equal(0.008, Engine.SolveSpread(scenario, sec, priceAt80bp), 8);
    }

    [Fact]
    public void Step3_A_cheaper_bond_has_a_wider_OAS()
    {
        var svc = Fixtures.Service(Qmbs.Kernels.KernelPreference.Managed);
        double Oas(double price) => svc.Value(Request(new Dictionary<string, double> { ["TOY"] = price })).Securities[0].Oas!.Value;
        Assert.True(Oas(100) > Oas(103));
    }

    [Fact]
    public void Step4_Option_cost_is_Z_spread_minus_OAS_and_is_positive_for_an_MBS()
    {
        // The Z-spread ignores volatility, so it misses the value of the borrowers' option: Z > OAS.
        var v = Fixtures.Service(Qmbs.Kernels.KernelPreference.Managed)
            .Value(Request(new Dictionary<string, double> { ["TOY"] = 102 })).Securities[0];
        Assert.Equal(102, v.Price, 6); // priced at its own OAS, the model reproduces the market price
        Assert.Equal(v.ZSpread!.Value - v.Oas!.Value, v.OptionCost!.Value, 12);
        Assert.True(v.OptionCost > 0);
    }

    [Fact]
    public void Step5_Without_a_rate_dependent_prepayment_model_there_is_no_option_to_pay_for()
    {
        // PSA does not react to rates, so volatility leaves the cash flows' value nearly unchanged: Z ≈ OAS.
        var request = Request(new Dictionary<string, double> { ["TOY"] = 102 }) with { Prepayment = new PsaModel(150) };
        var v = Fixtures.Service(Qmbs.Kernels.KernelPreference.Managed).Value(request).Securities[0];
        Assert.InRange(Math.Abs(v.OptionCost!.Value), 0, 0.0010); // within 10 bp, mostly the convexity of discounting
    }
}

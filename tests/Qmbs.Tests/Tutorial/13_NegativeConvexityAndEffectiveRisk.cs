using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 13 — Theory Sec. 5 (MBS = bond − call, negative convexity) and Sec. 8.3 (effective duration/convexity).
/// Because borrowers refinance when rates fall, an MBS gains less in a rally than it loses in a sell-off. Static
/// duration (Tutorial 07) cannot see this; effective measures re-simulate on shifted curves at constant OAS with the
/// same random numbers. Code: ValuationService.AddRisk and Profile (src/Qmbs.Pricing/Valuation.cs).
/// </summary>
public class NegativeConvexityAndEffectiveRisk
{
    private static ValuationService Service => Fixtures.Service(KernelPreference.Managed);

    private static ValuationRequest Request(double r0, IPrepaymentModel? model = null, bool risk = false)
        => new(new PassThrough(Fixtures.ToyPool), model ?? new RefinanceModel(), Fixtures.ToyMarket(r0),
            Fixtures.ToySettings(4000) with { ComputeRisk = risk });

    private static double Price(double r0, IPrepaymentModel? model = null) => Service.Value(Request(r0, model)).Securities[0].Price;

    [Fact]
    public void Step1_The_refinancing_option_is_worth_something_and_more_when_rates_are_low()
    {
        // Same pool with turnover only (100% PSA, no refinancing) = the "bond". The difference is the call.
        double Call(double r0) => Price(r0, new PsaModel(100)) - Price(r0);
        double atLowRates = Call(0.03), atHighRates = Call(0.07);
        Assert.True(atHighRates > 0);
        Assert.True(atLowRates > 5 * atHighRates);
    }

    [Fact]
    public void Step2_Prices_compress_as_rates_fall()
    {
        // At constant OAS, a 100 bp rally adds less and less price: the pool prepays at par.
        var profile = Service.Profile(Request(0.04), [-200, -100, 0, 100, 200]).Select(p => p.Prices["TOY"]).ToArray();
        for (int k = 1; k < profile.Length; k++) Assert.True(profile[k] < profile[k - 1]);
        double gainFirst100 = profile[1] - profile[2], gainNext100 = profile[0] - profile[1];
        double lossUp100 = profile[2] - profile[3];
        Assert.True(gainNext100 < gainFirst100);
        Assert.True(gainFirst100 < lossUp100); // gains in a rally are smaller than losses in a sell-off
    }

    [Fact]
    public void Step3_Effective_convexity_is_negative_near_the_refinancing_threshold()
    {
        // D = (P₋ − P₊) / (2 P₀ Δy), C = (P₋ + P₊ − 2P₀) / (P₀ Δy²), with Δy = 25 bp by default.
        var v = Service.Value(Request(0.045, risk: true)).Securities[0];
        Assert.True(v.EffectiveDuration > 0);
        Assert.True(v.EffectiveConvexity < 0, $"convexity {v.EffectiveConvexity}");
    }

    [Fact]
    public void Step4_Effective_duration_is_shorter_than_the_option_free_duration()
    {
        // The option shortens the bond exactly when rates fall, so the MBS is less rate sensitive than the bond.
        var mbs = Service.Value(Request(0.04, risk: true)).Securities[0];
        var bond = Service.Value(Request(0.04, new PsaModel(100), risk: true)).Securities[0];
        Assert.True(mbs.EffectiveDuration < bond.EffectiveDuration);
        Assert.True(bond.EffectiveConvexity > 0); // Prop. 1.6 again, for the bond
    }

    [Fact]
    public void Step5_Key_rate_durations_add_up_to_the_effective_duration()
    {
        // Key-rate bumps sum to the parallel bump (Tutorial 08), so their durations sum to the parallel duration
        // up to second-order terms.
        var market = Fixtures.HullWhiteMarket();
        var request = new ValuationRequest(new PassThrough(Fixtures.ToyPool with { NetCoupon = 0.055 }), new RefinanceModel(), market,
            new PricingSettings(new SimulationSpec(4000, 3), KeyRateTenors: [2, 5, 10, 30]));
        var v = Service.Value(request).Securities[0];
        Assert.Equal(v.EffectiveDuration!.Value, v.KeyRateDurations!.Values.Sum(), 0.05 * v.EffectiveDuration.Value);
    }
}

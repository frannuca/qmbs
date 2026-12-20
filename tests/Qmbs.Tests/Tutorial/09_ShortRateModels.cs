using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Prepayment;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 09 — Theory Sec. 7 (Def. 7.1, Prop. 7.2, Remark 7.3, Sec. 7.3).
/// Refinancing depends on where rates go, so rates are simulated. Both models write r_i = α_i + x_i with x an
/// Ornstein–Uhlenbeck process started at 0; the model's only job is to produce α (and the mortgage-rate map) as a
/// <see cref="RatePathSpec"/>. The kernel then simulates x exactly. Code: src/Qmbs.Models/VasicekToyModel.cs,
/// HullWhiteModel.cs, MortgageRateModel.cs.
/// </summary>
public class ShortRateModels
{
    private const double Dt = 1.0 / 12;
    private static readonly HullWhiteModel Hw = new(Fixtures.UpwardCurve, kappa: 0.05, sigma: 0.01);

    /// <summary>Simulates rates only: a pool that never prepays is just a carrier for the rate paths.</summary>
    private static PathSet SimulateRates(RatePathSpec spec, int paths, ulong seed)
        => ManagedKernel.Instance.Simulate(new MortgagePool("Z", 1, 0.05, 0.05, spec.Steps).ToSpec(), spec,
            new ConstantCprModel(0).ToSpec(0), new SimulationSpec(paths, seed));

    [Fact]
    public void Step1_The_OU_state_has_an_exact_one_step_transition()
    {
        // x_{i+1} = e^{−κΔt} x_i + s·Z with s = σ√((1 − e^{−2κΔt}) / 2κ): no discretization error, any Δt.
        double s = ManagedKernel.OuStdDev(0.05, 0.01, Dt);
        Assert.Equal(0.01 * Math.Sqrt((1 - Math.Exp(-2 * 0.05 * Dt)) / (2 * 0.05)), s, 15);
        Assert.True(s < 0.01 * Math.Sqrt(Dt));                         // mean reversion slightly reduces it
        Assert.Equal(0.01 * Math.Sqrt(Dt), ManagedKernel.OuStdDev(0, 0.01, Dt), 15); // κ → 0: Brownian motion
    }

    [Fact]
    public void Step2_The_toy_Vasicek_model_reverts_to_todays_short_rate()
    {
        // Sec. 12: θ = r₀, so α is flat at r₀ and the mortgage rate is r + spread (the crude proxy).
        var model = new VasicekToyModel(ZeroCurve.Flat(Fixtures.Today, 0.04), 0.15, 0.012);
        var spec = model.BuildPathSpec(360, Dt, new MortgageRateModel(MortgageRateKind.ShortRateProxy, Spread: 0.017), DiscountConvention.Simple);
        Assert.All(spec.Alpha, a => Assert.Equal(0.04, a, 12));
        Assert.All(spec.MortgageIntercept, c => Assert.Equal(0.057, c, 12));
        Assert.Equal(1.0, spec.MortgageSlope);
    }

    [Fact]
    public void Step3_Simulated_states_have_the_OU_mean_and_variance()
    {
        // Prop. 7.2: E[x_t] = 0, Var[x_t] = σ²(1 − e^{−2κt}) / 2κ.
        var spec = Hw.BuildPathSpec(120, Dt, new MortgageRateModel(), DiscountConvention.Continuous);
        var set = SimulateRates(spec, 20_000, 5);
        int i = 119;
        var x = Enumerable.Range(0, set.Paths).Select(p => set.ShortRate[p * 120 + i] - spec.Alpha[i]).ToArray();
        double mean = x.Average(), variance = x.Sum(v => (v - mean) * (v - mean)) / (x.Length - 1);
        double expected = Hw.StateVariance(i * Dt);
        Assert.InRange(mean, -1e-5, 1e-5); // antithetic pairs cancel exactly
        Assert.Equal(expected, variance, 0.05 * expected);
    }

    [Fact]
    public void Step4_Hull_White_alpha_is_chosen_so_that_the_model_reprices_todays_curve()
    {
        // Remark 7.3: E[e^{−Σ r Δt}] = P(0,t). With σ = 0 the path is the forward curve itself.
        var zeroVol = Hw.WithSigma(0).BuildPathSpec(240, Dt, new MortgageRateModel(), DiscountConvention.Continuous);
        Assert.Equal(Fixtures.UpwardCurve.DiscountFactor(20), Math.Exp(-zeroVol.Alpha.Sum() * Dt), 13);

        // With volatility, α picks up a convexity correction and the curve is matched on average over paths.
        var spec = Hw.BuildPathSpec(120, Dt, new MortgageRateModel(), DiscountConvention.Continuous);
        var set = SimulateRates(spec, 20_000, 77);
        var cf = new double[set.Paths * 120];
        for (int p = 0; p < set.Paths; p++) cf[p * 120 + 119] = 1; // a unit zero-coupon bond paying in 10 years
        var pv = new double[set.Paths];
        ManagedKernel.Instance.PresentValues(set, cf, 0, 0, pv);
        Assert.Equal(Fixtures.UpwardCurve.DiscountFactor(10), pv.Average(), 1e-3);
        Assert.True(spec.Alpha[100] > zeroVol.Alpha[100]); // the convexity correction raises α
    }

    [Fact]
    public void Step5_The_mortgage_rate_is_the_model_10y_yield_plus_a_spread()
    {
        // Sec. 7.3 production choice: R_mkt = 10y zero yield implied by the model at each date + spread, affine in x:
        // R_i = c_i + b·x_i with b = B(0,10)/10 < 1 (long yields move less than the short rate under mean reversion).
        var mortgage = new MortgageRateModel(MortgageRateKind.TenorYield, TenorYears: 10, Spread: 0.018);
        var spec = Hw.BuildPathSpec(360, Dt, mortgage, DiscountConvention.Continuous);
        Assert.Equal(Fixtures.UpwardCurve.ZeroRate(10) + 0.018, spec.MortgageIntercept[0], 12); // today, x = 0
        Assert.Equal(Hw.B(0, 10) / 10, spec.MortgageSlope, 15);
        Assert.InRange(spec.MortgageSlope, 0.7, 1.0);
    }
}

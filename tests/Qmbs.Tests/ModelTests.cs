using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Prepayment;

namespace Qmbs.Tests;

public class ModelTests
{
    private static readonly HullWhiteModel Hw = new(Fixtures.UpwardCurve, 0.05, 0.01);

    [Fact] // Proposition 7.2: E[x_t] = 0, Var[x_t] = σ²(1−e^{−2κt})/2κ
    public void Simulated_state_matches_ou_moments()
    {
        var spec = Hw.BuildPathSpec(120, 1.0 / 12, new MortgageRateModel(), DiscountConvention.Continuous);
        var pool = new MortgagePool("Z", 1, 0.05, 0.05, 120).ToSpec();
        var set = ManagedKernel.Instance.Simulate(pool, spec, new ConstantCprModel(0).ToSpec(0), new SimulationSpec(20000, 5));
        int i = 119;
        double t = i / 12.0, mean = 0, var = 0;
        for (int p = 0; p < set.Paths; p++) mean += set.ShortRate[p * 120 + i] - spec.Alpha[i];
        mean /= set.Paths;
        for (int p = 0; p < set.Paths; p++) var += Math.Pow(set.ShortRate[p * 120 + i] - spec.Alpha[i] - mean, 2);
        var /= set.Paths - 1;
        // Antithetic pairs share x², so the variance estimator has n/2 effective samples: se ≈ v·√(2/(n/2)).
        double v = Hw.StateVariance(t), se = v * Math.Sqrt(2.0 / (set.Paths / 2));
        Assert.InRange(mean, -1e-5, 1e-5); // antithetic: the sample mean is exactly ~0
        Assert.Equal(v, var, 4 * se);
    }

    [Fact] // Exact discrete curve fit: E[Π e^{−r dt}] = P(0, t)
    public void Hull_white_reprices_the_initial_curve()
    {
        const int steps = 360;
        var spec = Hw.BuildPathSpec(steps, 1.0 / 12, new MortgageRateModel(), DiscountConvention.Continuous);
        var pool = new MortgagePool("Z", 1, 0.05, 0.05, steps).ToSpec();
        var set = ManagedKernel.Instance.Simulate(pool, spec, new ConstantCprModel(0).ToSpec(0), new SimulationSpec(20000, 77));
        foreach (int k in new[] { 12, 120, 359 })
        {
            var cf = new double[set.Paths * steps];
            for (int p = 0; p < set.Paths; p++) cf[p * steps + k] = 1;
            var pv = new double[set.Paths];
            ManagedKernel.Instance.PresentValues(set, cf, 0, 0, pv);
            double mean = pv.Average(), se = Math.Sqrt(pv.Select(v => (v - mean) * (v - mean)).Sum() / (pv.Length - 1) / pv.Length);
            double target = Fixtures.UpwardCurve.DiscountFactor((k + 1) / 12.0);
            Assert.True(Math.Abs(mean - target) < 4 * se + 1e-12, $"t={(k + 1) / 12.0}: MC {mean} vs curve {target} (se {se})");
        }
    }

    [Fact]
    public void Zero_vol_path_reproduces_forwards_exactly()
    {
        var spec = Hw.WithSigma(0).BuildPathSpec(240, 1.0 / 12, new MortgageRateModel(), DiscountConvention.Continuous);
        double sum = 0;
        for (int i = 0; i < 240; i++) sum += spec.Alpha[i] / 12;
        Assert.Equal(Fixtures.UpwardCurve.DiscountFactor(20), Math.Exp(-sum), 13);
        // Mortgage rate on the forward path is the forward 10y zero yield + spread.
        double fwd10 = Fixtures.UpwardCurve.ForwardRate(5, 15) + 0.017;
        Assert.Equal(fwd10, spec.MortgageIntercept[60], 12);
    }

    [Fact]
    public void Zero_bond_formula_is_consistent_with_curve_at_zero_state()
    {
        // At t = 0, x = 0: P(0,T) must equal the curve.
        Assert.Equal(Fixtures.UpwardCurve.DiscountFactor(7), Hw.ZeroBond(0, 7, 0), 14);
    }

    [Fact]
    public void Swaption_put_call_parity()
    {
        double k = 0.036, t0 = 2, tenor = 5;
        double payer = Hw.SwaptionPrice(t0, tenor, k, payer: true);
        double receiver = Hw.SwaptionPrice(t0, tenor, k, payer: false);
        double annuity = Hw.Curve.Annuity(t0, t0 + tenor);
        double forward = Hw.Curve.ParSwapRate(t0, t0 + tenor);
        Assert.Equal(annuity * (forward - k), payer - receiver, 12);
    }

    [Fact]
    public void Jamshidian_matches_monte_carlo()
    {
        // Payer swaption 1y×5y priced by simulating x to expiry and valuing the swap analytically.
        double t0 = 1, tenor = 5, k = Hw.Curve.ParSwapRate(t0, t0 + tenor);
        const int n = 200_000;
        double sd = Math.Sqrt(Hw.StateVariance(t0));
        var rng = new Qmbs.Core.Random.Xoshiro256StarStar(3, 0);
        // Under the T0-forward measure x(T0) ~ N(μ, sd²) with μ = −σ²/κ² · (1−e^{−κT0}) + σ²/(2κ²)(1−e^{−2κT0})
        // (Brigo–Mercurio 3.37 with x in place of r − α).
        double s = Hw.Sigma, kap = Hw.Kappa;
        double mu = -s * s / (kap * kap) * (1 - Math.Exp(-kap * t0)) + s * s / (2 * kap * kap) * (1 - Math.Exp(-2 * kap * t0));
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            double x = mu + sd * Qmbs.Core.Numerics.NormalDistribution.InverseCdf(rng.NextOpenUniform());
            double bond = 0;
            for (int j = 1; j <= 5; j++) bond += k * Hw.ZeroBond(t0, t0 + j, x);
            bond += Hw.ZeroBond(t0, t0 + tenor, x);
            sum += Math.Max(1 - bond, 0);
        }
        double mc = Hw.Curve.DiscountFactor(t0) * sum / n;
        Assert.Equal(Hw.SwaptionPrice(t0, tenor, k), mc, 5e-5);
    }

    [Fact]
    public void Calibration_recovers_known_parameters()
    {
        var truth = new HullWhiteModel(Fixtures.UpwardCurve, 0.04, 0.011);
        var quotes = new[] { (1.0, 10.0), (3.0, 10.0), (5.0, 10.0), (10.0, 10.0), (2.0, 5.0) }
            .Select(q => new SwaptionQuote(q.Item1, q.Item2, 0)).ToList();
        quotes = quotes.Select(q => q with { NormalVol = HullWhiteCalibrator.ModelAtmVol(truth, q) }).ToList();

        var sigmaOnly = HullWhiteCalibrator.CalibrateSigma(Fixtures.UpwardCurve, 0.04, quotes);
        Assert.Equal(0.011, sigmaOnly.Sigma, 7);

        var both = HullWhiteCalibrator.CalibrateKappaSigma(Fixtures.UpwardCurve, quotes, 0.02, 0.008);
        Assert.Equal(0.04, both.Kappa, 3);
        Assert.Equal(0.011, both.Sigma, 5);
        Assert.True(both.RmseBp < 0.05);
    }

    [Fact]
    public void Bachelier_atm_inversion()
    {
        double price = Bachelier.SwaptionPrice(4.2, 0.035, 0.035, 0.0095, 3);
        Assert.Equal(0.0095, Bachelier.AtmImpliedVol(price, 4.2, 3), 14);
    }
}

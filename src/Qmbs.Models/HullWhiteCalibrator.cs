using Qmbs.Core;
using Qmbs.MarketData;
using Qmbs.Solvers;

namespace Qmbs.Models;

/// <param name="Kappa">Mean reversion.</param>
/// <param name="Sigma">Short-rate volatility.</param>
/// <param name="RmseBp">Root-mean-square error of model vs market ATM normal vols, in basis points.</param>
/// <param name="ModelVols">Model-implied ATM normal vol for each input quote, same order.</param>
public sealed record HullWhiteCalibration(double Kappa, double Sigma, double RmseBp, IReadOnlyList<double> ModelVols)
{
    public double? B { get; init; }
    public double? Eta { get; init; }
    public double? Rho { get; init; }
}

/// <summary>Calibrates Hull–White to ATM swaption normal volatilities.</summary>
public static class HullWhiteCalibrator
{
    /// <summary>Calibrates σ with κ fixed (Brent minimizer on the vol error).</summary>
    public static HullWhiteCalibration CalibrateSigma(IDiscountCurve curve, double kappa, IReadOnlyList<SwaptionQuote> quotes, int fixedFrequency = 1, int maxIterations = 200)
    {
        Validate(quotes);
        Guard.Positive(maxIterations);
        var res = BrentMinimizer.Minimize(s => Objective(curve, kappa, s, quotes, fixedFrequency), 1e-5, 0.10, 1e-10, maxIterations);
        CheckFit(res);
        return Result(curve, kappa, res.Arguments[0], quotes, fixedFrequency);
    }

    /// <summary>Calibrates κ and σ jointly (Nelder–Mead in log space). Needs quotes across several expiries.</summary>
    public static HullWhiteCalibration CalibrateKappaSigma(IDiscountCurve curve, IReadOnlyList<SwaptionQuote> quotes,
        double kappaGuess = 0.05, double sigmaGuess = 0.01, int fixedFrequency = 1, int maxIterations = 4000)
    {
        Validate(quotes);
        Guard.Positive(maxIterations);
        if (quotes.Count < 2) throw new ArgumentException("Joint calibration requires at least two distinct swaption nodes.");
        Guard.Positive(kappaGuess);
        Guard.Positive(sigmaGuess);
        var res = NelderMead.Minimize(p => Objective(curve, Math.Exp(p[0]), Math.Exp(p[1]), quotes, fixedFrequency),
            [Math.Log(kappaGuess), Math.Log(sigmaGuess)], [0.5, 0.3], 1e-12, maxIterations);
        CheckFit(res);
        return Result(curve, Math.Exp(res.Arguments[0]), Math.Exp(res.Arguments[1]), quotes, fixedFrequency);
    }

    public static HullWhiteCalibration CalibrateKappa(IDiscountCurve curve, double sigma, IReadOnlyList<SwaptionQuote> quotes)
    {
        Validate(quotes);
        var fit = BrentMinimizer.Minimize(a => Objective(curve, a, sigma, quotes, 1), 1e-5, 4.99999, 1e-10, 400);
        CheckFit(fit);
        return Result(curve, fit.Arguments[0], sigma, quotes, 1);
    }

    /// <summary>Model ATM normal vol of a swaption.</summary>
    public static double ModelAtmVol(HullWhiteModel model, SwaptionQuote q, int fixedFrequency = 1)
    {
        double annuity = model.Curve.Annuity(q.ExpiryYears, q.ExpiryYears + q.TenorYears, fixedFrequency);
        double forward = model.Curve.ParSwapRate(q.ExpiryYears, q.ExpiryYears + q.TenorYears, fixedFrequency);
        double price = model.SwaptionPrice(q.ExpiryYears, q.TenorYears, forward, payer: true, fixedFrequency);
        return Bachelier.AtmImpliedVol(price, annuity, q.ExpiryYears);
    }

    private static double Objective(IDiscountCurve curve, double kappa, double sigma, IReadOnlyList<SwaptionQuote> quotes, int freq)
    {
        if (!(kappa > 1e-6 && kappa < 5 && sigma > 1e-6 && sigma < 0.2)) return 1e10;
        var model = new HullWhiteModel(curve, kappa, sigma);
        double sse = 0;
        foreach (var q in quotes)
        {
            double err = ModelAtmVol(model, q, freq) - q.NormalVol;
            sse += q.Weight * err * err;
        }
        return sse * (quotes.Count / quotes.Sum(q => q.Weight));
    }

    private static HullWhiteCalibration Result(IDiscountCurve curve, double kappa, double sigma, IReadOnlyList<SwaptionQuote> quotes, int freq)
    {
        var model = new HullWhiteModel(curve, kappa, sigma);
        var vols = quotes.Select(q => ModelAtmVol(model, q, freq)).ToArray();
        double rmse = SwaptionQuote.WeightedRmseBp(quotes, vols);
        Guard.NonNegative(rmse);
        return new HullWhiteCalibration(kappa, sigma, rmse, vols);
    }

    private static void CheckFit(MinimizationResult fit)
    {
        if (!fit.Converged || !double.IsFinite(fit.Value) || fit.Value >= 1e10 || fit.Arguments.Any(x => !double.IsFinite(x)))
            throw new InvalidOperationException($"Hull–White fit failed after {fit.Iterations} iterations. Check bounds and quotes.");
    }

    internal static void Validate(IReadOnlyList<SwaptionQuote> quotes)
    {
        ArgumentNullException.ThrowIfNull(quotes);
        if (quotes.Count == 0) throw new ArgumentException("No swaption quotes.");
        var seen = new HashSet<(double, double)>();
        foreach (var q in quotes)
        {
            if (!seen.Add((q.ExpiryYears, q.TenorYears))) throw new ArgumentException("Duplicate swaption node.");
            Guard.Positive(q.ExpiryYears);
            Guard.Positive(q.TenorYears);
            Guard.Positive(q.NormalVol);
            Guard.Positive(q.Weight);
        }
    }
}

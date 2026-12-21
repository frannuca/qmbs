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
    public static HullWhiteCalibration CalibrateSigma(IDiscountCurve curve, double kappa, IReadOnlyList<SwaptionQuote> quotes, int fixedFrequency = 1)
    {
        Validate(quotes);
        var res = BrentMinimizer.Minimize(s => Objective(curve, kappa, s, quotes, fixedFrequency), 1e-5, 0.10, 1e-10);
        return Result(curve, kappa, res.Arguments[0], quotes, fixedFrequency);
    }

    /// <summary>Calibrates κ and σ jointly (Nelder–Mead in log space). Needs quotes across several expiries.</summary>
    public static HullWhiteCalibration CalibrateKappaSigma(IDiscountCurve curve, IReadOnlyList<SwaptionQuote> quotes,
        double kappaGuess = 0.05, double sigmaGuess = 0.01, int fixedFrequency = 1)
    {
        Validate(quotes);
        var res = NelderMead.Minimize(p => Objective(curve, Math.Exp(p[0]), Math.Exp(p[1]), quotes, fixedFrequency),
            [Math.Log(kappaGuess), Math.Log(sigmaGuess)], [0.5, 0.3], 1e-12, 4000);
        return Result(curve, Math.Exp(res.Arguments[0]), Math.Exp(res.Arguments[1]), quotes, fixedFrequency);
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
            sse += err * err;
        }
        return sse;
    }

    private static HullWhiteCalibration Result(IDiscountCurve curve, double kappa, double sigma, IReadOnlyList<SwaptionQuote> quotes, int freq)
    {
        var model = new HullWhiteModel(curve, kappa, sigma);
        var vols = quotes.Select(q => ModelAtmVol(model, q, freq)).ToArray();
        double rmse = Math.Sqrt(vols.Zip(quotes, (m, q) => (m - q.NormalVol) * (m - q.NormalVol)).Average()) * 1e4;
        return new HullWhiteCalibration(kappa, sigma, rmse, vols);
    }

    private static void Validate(IReadOnlyList<SwaptionQuote> quotes)
    {
        ArgumentNullException.ThrowIfNull(quotes);
        if (quotes.Count == 0) throw new ArgumentException("No swaption quotes.");
        foreach (var q in quotes)
        {
            Guard.Positive(q.ExpiryYears);
            Guard.Positive(q.TenorYears);
            Guard.Positive(q.NormalVol);
        }
    }
}

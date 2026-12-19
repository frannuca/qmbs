using Qmbs.Core.Numerics;

namespace Qmbs.Models;

/// <summary>Normal (Bachelier) model, the market convention for swaption volatilities.</summary>
public static class Bachelier
{
    /// <summary>Undiscounted-by-annuity payer/receiver price: annuity · [ (F−K)Φ(d) + σ√T φ(d) ] for payers.</summary>
    public static double SwaptionPrice(double annuity, double forward, double strike, double normalVol, double expiry, bool payer = true)
    {
        double sd = normalVol * Math.Sqrt(expiry);
        if (sd <= 0) return annuity * Math.Max(payer ? forward - strike : strike - forward, 0);
        double d = (forward - strike) / sd;
        double w = payer ? 1.0 : -1.0;
        return annuity * (w * (forward - strike) * NormalDistribution.Cdf(w * d) + sd * NormalDistribution.Pdf(d));
    }

    /// <summary>Exact inversion for an at-the-money price: σ = price / (annuity · √(T/2π)).</summary>
    public static double AtmImpliedVol(double price, double annuity, double expiry)
        => price / (annuity * Math.Sqrt(expiry / (2.0 * Math.PI)));
}

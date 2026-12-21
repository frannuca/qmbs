using Qmbs.Core;
using Qmbs.Kernels;
using Qmbs.MarketData;

namespace Qmbs.Models;

/// <summary>
/// A Gaussian short-rate model that can be discretized into a <see cref="RatePathSpec"/> for the kernels.
/// </summary>
public interface IShortRateModel
{
    string Name { get; }
    IDiscountCurve Curve { get; }
    double Kappa { get; }
    double Sigma { get; }

    IShortRateModel ScaleVolatility(double multiplier) => WithSigma(Sigma * multiplier);

    RatePathSpec BuildPathSpec(int steps, double dt, MortgageRateModel mortgageRate, DiscountConvention discounting);

    /// <summary>Same dynamics on a different initial curve (used for curve-shift risk).</summary>
    IShortRateModel WithCurve(IDiscountCurve curve);

    /// <summary>Same model with a different volatility (σ = 0 gives the forward-curve path used for Z-spread).</summary>
    IShortRateModel WithSigma(double sigma);
}

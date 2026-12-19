using Qmbs.Core;
using Qmbs.Kernels;
using Qmbs.MarketData;

namespace Qmbs.Models;

/// <summary>
/// The toy model of the theory notes (Sec. 12): Vasicek with θ = r₀, i.e. r(t) = r₀ + x(t), no curve fit.
/// r₀ is read from the curve's 1-month rate, so parallel curve shifts move r₀ (used for price/rate profiles).
/// </summary>
public sealed class VasicekToyModel : IShortRateModel
{
    public VasicekToyModel(IDiscountCurve curve, double kappa, double sigma)
    {
        Curve = Guard.NotNull(curve);
        Kappa = Guard.Positive(kappa);
        Sigma = Guard.NonNegative(sigma);
    }

    public string Name => "VasicekToy";
    public IDiscountCurve Curve { get; }
    public double Kappa { get; }
    public double Sigma { get; }

    /// <summary>Initial short rate, continuously compounded over the first month.</summary>
    public double R0 => Curve.ZeroRate(1.0 / 12.0);

    public IShortRateModel WithCurve(IDiscountCurve curve) => new VasicekToyModel(curve, Kappa, Sigma);
    public IShortRateModel WithSigma(double sigma) => new VasicekToyModel(Curve, Kappa, sigma);

    public RatePathSpec BuildPathSpec(int steps, double dt, MortgageRateModel mortgageRate, DiscountConvention discounting)
    {
        Guard.Positive(steps);
        Guard.NotNull(mortgageRate).Validate();
        if (mortgageRate.Kind != MortgageRateKind.ShortRateProxy)
            throw new NotSupportedException("The toy model only supports the short-rate mortgage proxy.");
        double r0 = R0;
        var alpha = Enumerable.Repeat(r0, steps).ToArray();
        var intercept = Enumerable.Repeat(r0 + mortgageRate.Spread, steps).ToArray();
        return new RatePathSpec(steps, dt, Kappa, Sigma, alpha, intercept, 1.0, discounting);
    }
}

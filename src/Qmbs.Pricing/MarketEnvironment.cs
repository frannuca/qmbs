using Qmbs.MarketData;
using Qmbs.Models;

namespace Qmbs.Pricing;

/// <summary>Everything market-dependent needed to value an MBS: the calibrated rate model and the mortgage-rate map.</summary>
public sealed record MarketEnvironment(DateOnly ValuationDate, IShortRateModel RateModel, MortgageRateModel MortgageRate)
{
    public IDiscountCurve Curve => RateModel.Curve;

    public MarketEnvironment WithCurve(IDiscountCurve curve) => this with { RateModel = RateModel.WithCurve(curve) };

    /// <summary>Zero-volatility environment: rates follow today's forward curve (used for the Z-spread).</summary>
    public MarketEnvironment ZeroVolatility() => this with { RateModel = RateModel.WithSigma(0) };
}

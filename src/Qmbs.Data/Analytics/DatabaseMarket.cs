using Qmbs.Data.Sources;
using Qmbs.Data.Storage;
using Qmbs.MarketData;

namespace Qmbs.Data.Analytics;

/// <summary>A Treasury par quote taken from the database.</summary>
public sealed record TreasuryPoint(string Series, double TenorYears, DateOnly ObservationDate, double Yield);

/// <summary>
/// Builds pricing inputs from collected market series: a Treasury discount curve bootstrapped from constant-maturity
/// yields, and the primary mortgage rate (PMMS) used to set the mortgage-rate spread. OAS computed on this curve is a
/// spread to Treasuries, the usual agency MBS convention.
/// </summary>
public sealed class DatabaseMarket(LoanDatabase db)
{
    /// <summary>Observations older than this (holidays, publication lag) are not used.</summary>
    public int MaxLagDays { get; init; } = 10;

    /// <summary>Latest CMT yield per tenor on or before <paramref name="date"/>; tenors without data are omitted.</summary>
    public IReadOnlyList<TreasuryPoint> TreasuryPoints(DateOnly date) =>
        FredCollector.TreasuryCurve
            .Select(s => (Series: s, Obs: db.Observation(s.Id, date, MaxLagDays)))
            .Where(x => x.Obs is not null)
            .Select(x => new TreasuryPoint(x.Series.Id, x.Series.TenorYears!.Value, x.Obs!.Value.Date, x.Obs.Value.Value / 100.0))
            .ToList();

    /// <summary>
    /// Bootstraps the curve as of <paramref name="valuationDate"/>: CMT yields up to 1Y are treated as money-market
    /// rates, longer ones as semiannual par bond yields (the CMT convention).
    /// </summary>
    public ZeroCurve TreasuryCurve(DateOnly valuationDate, CurveInterpolation interpolation = CurveInterpolation.LogLinearDiscount)
    {
        var points = TreasuryPoints(valuationDate);
        if (points.Count < 4)
            throw new InvalidDataException(
                $"Only {points.Count} Treasury tenors on or before {valuationDate:yyyy-MM-dd} (within {MaxLagDays} days); " +
                "collect them with 'qmbs data fetch-market'.");
        var quotes = points.Select(p => p.TenorYears <= 1
            ? new RateQuote(RateInstrumentKind.Deposit, p.TenorYears, p.Yield)
            : new RateQuote(RateInstrumentKind.Swap, p.TenorYears, p.Yield, FixedFrequency: 2));
        return CurveBootstrapper.Bootstrap(valuationDate, quotes, interpolation);
    }

    /// <summary>The primary mortgage rate (decimal) on or before <paramref name="date"/>; PMMS is weekly, so a 10-day window.</summary>
    public (DateOnly Date, double Rate) MortgageRate(DateOnly date, string series = "MORTGAGE30US")
    {
        var obs = db.Observation(series, date, MaxLagDays)
                  ?? throw new InvalidDataException($"No {series} observation within {MaxLagDays} days before {date:yyyy-MM-dd}.");
        return (obs.Date, obs.Value / 100.0);
    }

    /// <summary>
    /// Spread s such that today's model mortgage rate (zero yield of <paramref name="tenorYears"/> + s, see
    /// <c>MortgageRateModel</c>) equals the observed primary mortgage rate.
    /// </summary>
    public double MortgageSpread(IDiscountCurve curve, DateOnly date, double tenorYears = 10, string series = "MORTGAGE30US") =>
        MortgageRate(date, series).Rate - curve.ZeroRate(tenorYears);
}

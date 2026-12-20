using Qmbs.Data.Analytics;
using Qmbs.Data.Storage;
using Qmbs.MarketData;

namespace Qmbs.Desk;

/// <summary>Everything the desk looks at for one cohort: the pool it forms today, its speed history and its S-curve.</summary>
/// <param name="Pool">Null when the cohort has no active loans at the as-of month.</param>
/// <param name="PoolError">Why <paramref name="Pool"/> could not be built, if it could not.</param>
public sealed record CohortStudy(
    CohortFilter Filter, CohortPool? Pool, string? PoolError, IReadOnlyList<SpeedObservation> Speeds, IReadOnlyList<SCurveBucket> SCurve);

/// <summary>A Treasury curve read from the database with the primary mortgage rate on the same date.</summary>
public sealed record TreasurySnapshot(DateOnly Date, IReadOnlyList<TreasuryPoint> Points, IReadOnlyList<CurvePoint> Zero, double? Mortgage30, DateOnly? MortgageDate, double? Spread10Y);

public static class LoanDataViews
{
    public static CohortStudy Study(LoanDatabase db, CohortFilter filter, int? from = null, int? to = null, PoolOptions? poolOptions = null, double bucketBp = 25)
    {
        var speeds = PrepaymentSpeeds.Compute(db, filter, from, to);
        CohortPool? pool = null;
        string? error = null;
        try { pool = CohortPoolBuilder.Build(db, filter, poolOptions); }
        catch (InvalidDataException ex) { error = ex.Message; }
        return new CohortStudy(filter, pool, error, speeds, PrepaymentHistory.EmpiricalSCurve(speeds, bucketBp));
    }

    public static TreasurySnapshot Treasury(LoanDatabase db, DateOnly date)
    {
        var market = new DatabaseMarket(db);
        var points = market.TreasuryPoints(date);
        var curve = market.TreasuryCurve(date);
        var zero = new[] { 1.0 / 12, 0.25, 0.5, 1, 2, 3, 5, 7, 10, 20, 30 }
            .Select(t => new CurvePoint(t, curve.ZeroRate(t), curve.ForwardRate(t, t + 1.0 / 12))).ToList();
        (DateOnly Date, double Rate)? pmms = null;
        try { pmms = market.MortgageRate(date); }
        catch (InvalidDataException) { }
        return new TreasurySnapshot(date, points, zero, pmms?.Rate, pmms?.Date, pmms is { } m ? m.Rate - curve.ZeroRate(10) : null);
    }
}

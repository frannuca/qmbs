using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Solvers;

namespace Qmbs.Pricing;

/// <summary>Deterministic yield analytics on a projected cash-flow table (e.g. at a quoted PSA speed).</summary>
public static class StaticAnalytics
{
    /// <summary>Price per 100 of a cash-flow table at a monthly-compounded mortgage yield.</summary>
    public static double PriceFromYield(IReadOnlyList<CashflowRow> rows, double face, double mortgageYield, int delayDays = 0)
    {
        double m = mortgageYield / 12.0, pv = 0;
        double delayPeriods = delayDays / (365.0 / 12.0);
        foreach (var r in rows) pv += r.Total * Math.Pow(1 + m, -(r.Period + delayPeriods));
        return pv / face * 100.0;
    }

    /// <summary>Mortgage yield (monthly compounding, annualized ×12) that reproduces the price.</summary>
    public static double YieldFromPrice(IReadOnlyList<CashflowRow> rows, double face, double price, int delayDays = 0)
    {
        Guard.Positive(price);
        double F(double y) => PriceFromYield(rows, face, y, delayDays) - price;
        var (lo, hi) = Bracketing.Expand(F, 0.0, 0.10);
        return BrentRootFinder.Instance.Solve(F, lo, hi, new SolverOptions(1e-12, 1e-12)).Root;
    }

    /// <summary>Bond-equivalent (semi-annual) yield from a monthly mortgage yield.</summary>
    public static double BondEquivalentYield(double mortgageYield) => 2.0 * (Math.Pow(1 + mortgageYield / 12.0, 6) - 1.0);

    /// <summary>Static modified duration (cash flows held fixed): −(1/P) dP/dy by central difference.</summary>
    public static double ModifiedDuration(IReadOnlyList<CashflowRow> rows, double face, double mortgageYield, int delayDays = 0)
    {
        const double h = 1e-4;
        double p = PriceFromYield(rows, face, mortgageYield, delayDays);
        return (PriceFromYield(rows, face, mortgageYield - h, delayDays) - PriceFromYield(rows, face, mortgageYield + h, delayDays)) / (2 * h * p);
    }
}

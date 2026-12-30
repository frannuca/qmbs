using System.Globalization;
using Qmbs.MarketData;
using Qmbs.Pricing;

namespace Qmbs.Desk;

/// <summary>Rate risk at one key tenor and the par swap that offsets it.</summary>
/// <param name="Kr01">Value change for a 1bp fall in the key rate (currency, positive for a long position).</param>
/// <param name="SwapDv01">DV01 of 1 unit of notional of a par swap to that tenor (annuity × 1bp).</param>
/// <param name="PayFixedNotional">Pay-fixed swap notional with the same KR01: the hedge for a long position.</param>
public sealed record HedgeLine(string Key, double Tenor, double Kr01, double SwapDv01, double PayFixedNotional);

/// <param name="MarketValue">Price × face / 100.</param>
/// <param name="Dv01">Effective duration × market value × 1bp.</param>
public sealed record HedgeSummary(string Security, double Face, double MarketValue, double Dv01, IReadOnlyList<HedgeLine> KeyRates);

public static class Hedging
{
    public static List<double> DefaultTenors(int months)
    {
        if (months < 1) return [];
        int[] standard = [1, 3, 6, 12, 24, 60, 84, 120, 240];
        var ladder = standard.Where(m => m < months).Append(months).ToList();
        while (ladder.Count < Math.Min(months, 10))
        {
            int i = Enumerable.Range(1, ladder.Count - 1).MaxBy(i => ladder[i] - ladder[i - 1]);
            ladder.Insert(i, (ladder[i - 1] + ladder[i]) / 2);
        }
        return ladder.Select(m => m / 12d).ToList();
    }

    public static string TenorLabel(double years)
    {
        double months = Math.Round(years * 12);
        return Math.Abs(years * 12 - months) < 1e-9 && months % 12 != 0
            ? $"{months:0}M" : years.ToString("R", CultureInfo.InvariantCulture) + "Y";
    }

    /// <summary>
    /// Translates effective and key-rate durations into currency risk for <paramref name="face"/> of the security, and
    /// into pay-fixed par-swap notionals that neutralize each key rate. Swap DV01s come from the deal's initial curve.
    /// </summary>
    public static HedgeSummary Build(PricedDeal deal, SecurityValuation security, double face)
    {
        double mv = security.Price / 100.0 * face;
        double dv01 = (security.EffectiveDuration ?? 0) * mv * 1e-4;
        var curve = deal.Request.Market.Curve;
        var lines = (security.KeyRateDurations ?? new Dictionary<string, double>())
            .Select(kv =>
            {
                double tenor = double.Parse(kv.Key.TrimEnd('Y', 'y'), CultureInfo.InvariantCulture);
                double kr01 = kv.Value * mv * 1e-4;
                // A subannual fixed leg has one accrual period paid at maturity.
                double swapDv01 = (tenor < 1 ? tenor * curve.DiscountFactor(tenor) : curve.Annuity(0, tenor)) * 1e-4;
                return new HedgeLine(kv.Key, tenor, kr01, swapDv01, swapDv01 > 0 ? kr01 / swapDv01 : 0);
            })
            .OrderBy(l => l.Tenor)
            .ToList();
        return new HedgeSummary(security.Name, face, mv, dv01, lines);
    }
}

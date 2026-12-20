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
                double swapDv01 = curve.Annuity(0, tenor) * 1e-4;
                return new HedgeLine(kv.Key, tenor, kr01, swapDv01, swapDv01 > 0 ? kr01 / swapDv01 : 0);
            })
            .OrderBy(l => l.Tenor)
            .ToList();
        return new HedgeSummary(security.Name, face, mv, dv01, lines);
    }
}

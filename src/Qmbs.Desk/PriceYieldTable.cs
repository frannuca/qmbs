using Qmbs.Instruments;
using Qmbs.MarketData;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Desk;

/// <summary>One prepayment assumption (a column of the table).</summary>
/// <param name="ISpreadBp">Bond-equivalent yield at the centre price minus the curve's zero rate at the WAL, in bp.</param>
public sealed record SpeedColumn(string Label, IPrepaymentModel Model, double Wal, double ModifiedDuration, double ISpreadBp, double FirstYearCpr);

/// <summary>
/// The classic price/yield table: rows are prices, columns are prepayment speeds, cells are bond-equivalent yields
/// from static cash flows. It answers "what do I earn at this price if speeds come in at X".
/// </summary>
public sealed record PriceYieldTable(double[] Prices, IReadOnlyList<SpeedColumn> Speeds, double[,] Yields);

public static class PriceYieldTables
{
    /// <summary>Builds the table for the deal's collateral; the first column is the deal's model along the forward path.</summary>
    public static PriceYieldTable Build(PricedDeal deal, IReadOnlyList<double> prices, IReadOnlyList<double> psaSpeeds)
    {
        var pool = deal.Request.Structure.Collateral;
        var models = new List<(string Label, IPrepaymentModel Model)> { ("Model (fwd)", deal.Request.Prepayment) };
        models.AddRange(psaSpeeds.Select(s => ($"{s:0} PSA", (IPrepaymentModel)new PsaModel(s))));
        double centre = prices[prices.Count / 2];
        var yields = new double[prices.Count, models.Count];
        var columns = new List<SpeedColumn>();
        for (int j = 0; j < models.Count; j++)
        {
            var rows = DeskEngine.Project(deal, models[j].Model);
            for (int i = 0; i < prices.Count; i++)
                yields[i, j] = StaticAnalytics.BondEquivalentYield(StaticAnalytics.YieldFromPrice(rows, pool.Balance, prices[i], pool.PaymentDelayDays));
            double y = StaticAnalytics.YieldFromPrice(rows, pool.Balance, centre, pool.PaymentDelayDays);
            double wal = StaticCashflowProjector.WeightedAverageLife(rows);
            double zero = deal.Request.Market.Curve.ZeroRate(Math.Max(wal, 1.0 / 12));
            double zeroBey = 2 * (Math.Exp(zero / 2) - 1);
            double cpr1y = 1 - Math.Pow(1 - rows.Take(12).Sum(r => r.Prepayment) / rows.Take(12).Sum(r => r.BeginBalance - r.ScheduledPrincipal), 12);
            columns.Add(new SpeedColumn(models[j].Label, models[j].Model, wal,
                StaticAnalytics.ModifiedDuration(rows, pool.Balance, y, pool.PaymentDelayDays),
                (StaticAnalytics.BondEquivalentYield(y) - zeroBey) * 1e4, cpr1y));
        }
        return new PriceYieldTable(prices.ToArray(), columns, yields);
    }
}

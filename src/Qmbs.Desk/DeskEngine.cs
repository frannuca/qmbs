using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Prepayment;
using Qmbs.Pricing;
using Qmbs.Requests;

namespace Qmbs.Desk;

/// <summary>Prices per security in one scenario, plus the collateral's projected first-year speed.</summary>
/// <param name="Cpr1y">Pooled CPR of the collateral over the first 12 months, averaged across paths.</param>
public sealed record ScenarioRow(double Parameter, double MortgageRate, double Cpr1y, IReadOnlyDictionary<string, double> Prices);

/// <summary>Volatility scan: prices at constant OAS, and the OAS that reproduces the market price at each vol.</summary>
public sealed record VolRow(double Multiplier, double Sigma, IReadOnlyDictionary<string, double> Prices, IReadOnlyDictionary<string, double> OasAtMarket);

/// <summary>One row of the coupon stack.</summary>
public sealed record StackRow(
    double Coupon, double Wac, double Incentive, double Price, double Oas, double? ZSpread, double? OptionCost,
    double? EffectiveDuration, double? EffectiveConvexity, double Wal, double Cpr1y);

/// <summary>
/// The desk's analytics on top of <see cref="ValuationService"/>. Every scan re-simulates with the deal's seed
/// (common random numbers), so differences between rows are model effects rather than Monte Carlo noise.
/// </summary>
public sealed class DeskEngine(ValuationService service)
{
    public DeskEngine() : this(new ValuationService(new MonteCarloEngine(ManagedKernel.Instance))) { }

    public ValuationService Service { get; } = service ?? throw new ArgumentNullException(nameof(service));
    private MonteCarloEngine Engine => Service.Engine;

    /// <summary>Builds and values a request (curve, calibration, OAS, risk), exactly as <c>qmbs price</c> does.</summary>
    public PricedDeal Price(RequestDto dto, int? paths = null)
    {
        var (request, calibration) = RequestMapper.Build(dto, paths);
        return new PricedDeal(dto, request, calibration, Service.Value(request), DealTemplates.Summarize(request));
    }

    /// <summary>Parallel curve shocks at constant OAS: the price/rate profile behind duration and convexity.</summary>
    public IReadOnlyList<ScenarioRow> RateShocks(PricedDeal deal, IEnumerable<double> shiftsBp, int? paths = null)
    {
        var settings = Settings(deal, paths);
        return shiftsBp.Select(bp =>
        {
            var market = deal.Request.Market.WithCurve(ShiftedCurve.Parallel(deal.Request.Market.Curve, bp * 1e-4));
            return Row(deal, bp, market, deal.Request.Prepayment, settings);
        }).ToList();
    }

    /// <summary>
    /// Scales σ. Prices are at constant OAS (vega of the embedded call); <see cref="VolRow.OasAtMarket"/> is the OAS
    /// needed to match the market price under that vol, which shows how much of a quoted OAS is a vol assumption.
    /// </summary>
    public IReadOnlyList<VolRow> VolScan(PricedDeal deal, IEnumerable<double> multipliers, int? paths = null)
    {
        var settings = Settings(deal, paths);
        var spreads = deal.Spreads;
        return multipliers.Select(m =>
        {
            double sigma = deal.Request.Market.RateModel.Sigma * m;
            var market = deal.Request.Market with { RateModel = deal.Request.Market.RateModel.ScaleVolatility(m) };
            var sc = Engine.Simulate(deal.Request.Structure, deal.Request.Prepayment, market, settings);
            var prices = new Dictionary<string, double>();
            var oas = new Dictionary<string, double>();
            foreach (var t in sc.Securities)
            {
                prices[t.Name] = Engine.Price(sc, t, spreads[t.Name], settings.Simulation.Antithetic).Price;
                if (deal.Security(t.Name).MarketPrice is double mp && t.Face > 0) oas[t.Name] = Engine.SolveSpread(sc, t, mp);
            }
            return new VolRow(m, sigma, prices, oas);
        }).ToList();
    }

    /// <summary>Scales prepayment speeds (turnover and refinancing together) at constant OAS: the deal's model risk.</summary>
    public IReadOnlyList<ScenarioRow> PrepaymentScan(PricedDeal deal, IEnumerable<double> multipliers, int? paths = null)
    {
        var settings = Settings(deal, paths);
        return multipliers.Select(m => Row(deal, m, deal.Request.Market, ScalePrepayment(deal.Request.Prepayment, m), settings)).ToList();
    }

    /// <summary>
    /// Pass-throughs on the deal's market and prepayment model at each coupon, all at one OAS: where the stack's
    /// negative convexity and option cost sit relative to the current mortgage rate.
    /// </summary>
    /// <param name="grossSpread">WAC − coupon; defaults to the deal's.</param>
    public IReadOnlyList<StackRow> CouponStack(PricedDeal deal, IEnumerable<double> coupons, double oas, double? grossSpread = null, int? paths = null)
    {
        var pool = deal.Request.Structure.Collateral;
        if (pool.Cohorts is not null)
            throw new NotSupportedException("Coupon stack uses synthetic representative pools. Disable dynamic WAC for that analysis.");
        double gross = grossSpread ?? pool.Wac - pool.NetCoupon;
        var settings = Settings(deal, paths) with { KeyRateTenors = null, ComputeRisk = true };
        var rows = new List<StackRow>();
        foreach (double c in coupons)
        {
            var p = new MortgagePool($"{c * 100:0.0#}", pool.Balance, c + gross, c, pool.Wam, pool.Wala, pool.PaymentDelayDays) { InitialBurnout = pool.InitialBurnout };
            var request = new ValuationRequest(new PassThrough(p), deal.Request.Prepayment, deal.Request.Market, settings, null, oas);
            var v = Service.Value(request).Securities[0];
            var sc = Engine.Simulate(request.Structure, request.Prepayment, request.Market, settings);
            rows.Add(new StackRow(c, p.Wac, p.Wac - deal.Market.MortgageRate, v.Price, oas, v.ZSpread, v.OptionCost,
                v.EffectiveDuration, v.EffectiveConvexity, v.WeightedAverageLife, PathStatistics.PooledCpr(sc.Paths, p.Balance, 12)));
        }
        return rows;
    }

    /// <summary>Simulates the deal's base scenario and summarizes the path distributions.</summary>
    public PathAnalysis Paths(PricedDeal deal, int? paths = null)
    {
        var settings = Settings(deal, paths);
        var sc = Engine.Simulate(deal.Request.Structure, deal.Request.Prepayment, deal.Request.Market, settings);
        var target = deal.Quoted.First();
        var t = sc.Security(target.Name);
        double scale = 100.0 / t.Face;
        var pathPrices = Engine.PathValues(sc, t, deal.Spreads[t.Name]).Select(v => v * scale).ToArray();
        return PathStatistics.Analyze(sc, deal.Request.Structure.Collateral.Balance, target.Name, pathPrices);
    }

    /// <summary>Static cash flows of the collateral under a fixed speed, or along the forward path for the deal's model.</summary>
    public static IReadOnlyList<CashflowRow> Project(PricedDeal deal, IPrepaymentModel? model = null)
    {
        model ??= deal.Request.Prepayment;
        var pool = deal.Request.Structure.Collateral;
        IReadOnlyList<double>? mortgageRates = null;
        if (model.IsRateDependent)
        {
            var m = deal.Request.Market;
            mortgageRates = m.RateModel.WithSigma(0).BuildPathSpec(pool.ProjectionMonths, 1.0 / 12, m.MortgageRate, Qmbs.Core.DiscountConvention.Continuous).MortgageIntercept;
        }
        return StaticCashflowProjector.Project(pool, model.ToSpec(deal.Request.Market.ValuationDate.Month % 12), mortgageRates);
    }

    /// <summary>Multiplies every speed parameter of a model by <paramref name="m"/> (CPRs capped below 100%).</summary>
    public static IPrepaymentModel ScalePrepayment(IPrepaymentModel model, double m) => model switch
    {
        RefinanceModel r => r with { TurnoverCpr = Math.Min(r.TurnoverCpr * m, 0.99), RefiMaxCpr = Math.Min(r.RefiMaxCpr * m, 0.99) },
        PsaModel p => new PsaModel(p.Speed * m),
        ConstantCprModel c => new ConstantCprModel(Math.Min(c.Cpr * m, 0.99)),
        _ => throw new NotSupportedException($"Cannot scale prepayment model '{model.Name}'."),
    };

    private ScenarioRow Row(PricedDeal deal, double parameter, MarketEnvironment market, IPrepaymentModel prepayment, PricingSettings settings)
    {
        var spreads = deal.Spreads;
        var sc = Engine.Simulate(deal.Request.Structure, prepayment, market, settings);
        var prices = sc.Securities.ToDictionary(t => t.Name, t => Engine.Price(sc, t, spreads[t.Name], settings.Simulation.Antithetic).Price);
        return new ScenarioRow(parameter, sc.RateSpec.MortgageIntercept[0],
            PathStatistics.PooledCpr(sc.Paths, deal.Request.Structure.Collateral.Balance, 12), prices);
    }

    private static PricingSettings Settings(PricedDeal deal, int? paths)
    {
        var s = deal.Request.Settings;
        return paths is int n ? s with { Simulation = s.Simulation with { Paths = n } } : s;
    }
}

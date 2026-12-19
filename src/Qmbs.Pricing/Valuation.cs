using System.Diagnostics;
using Qmbs.Instruments;
using Qmbs.MarketData;
using Qmbs.Prepayment;

namespace Qmbs.Pricing;

/// <param name="Structure">Pass-through, IO/PO strips or CMO.</param>
/// <param name="MarketPrices">Optional market prices per 100 by security name; when present the OAS is solved.</param>
/// <param name="Oas">Spread used to compute model prices for securities without a market price.</param>
public sealed record ValuationRequest(
    ICashflowStructure Structure,
    IPrepaymentModel Prepayment,
    MarketEnvironment Market,
    PricingSettings Settings,
    IReadOnlyDictionary<string, double>? MarketPrices = null,
    double Oas = 0);

/// <summary>Valuation and risk of one security. Prices are per 100 of face; spreads/rates are decimals.</summary>
public sealed record SecurityValuation(
    string Name,
    double Face,
    double Price,
    double StdError,
    double PresentValue,
    double? MarketPrice,
    double? Oas,
    double? ZSpread,
    double? OptionCost,
    double? EffectiveDuration,
    double? EffectiveConvexity,
    double WeightedAverageLife,
    IReadOnlyDictionary<string, double>? KeyRateDurations,
    double[] MeanInterest,
    double[] MeanPrincipal);

public sealed record ValuationReport(
    string Kernel,
    string RateModel,
    string PrepaymentModel,
    int Paths,
    double ElapsedMs,
    IReadOnlyList<SecurityValuation> Securities);

/// <summary>Price-versus-curve-shift profile at constant OAS.</summary>
public sealed record ProfilePoint(double ShiftBp, double ShortRate, IReadOnlyDictionary<string, double> Prices);

/// <summary>
/// Orchestrates a full valuation: simulation, OAS (Def. 9.3), Z-spread on the zero-volatility path (Def. 9.2),
/// option cost (Def. 9.4), effective duration/convexity and key-rate durations with common random numbers (Sec. 8.3).
/// </summary>
public sealed class ValuationService(MonteCarloEngine engine)
{
    public MonteCarloEngine Engine { get; } = engine ?? throw new ArgumentNullException(nameof(engine));

    public ValuationReport Value(ValuationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sw = Stopwatch.StartNew();
        var s = request.Settings;
        bool anti = s.Simulation.Antithetic;
        var baseScenario = Engine.Simulate(request.Structure, request.Prepayment, request.Market, s);
        var zeroVol = Engine.Simulate(request.Structure, request.Prepayment, request.Market.ZeroVolatility(),
            s with { Simulation = s.Simulation with { Paths = 1, Antithetic = false } });

        // Spreads per security: solved from market prices or given.
        var oas = new Dictionary<string, double>();
        var results = new List<SecurityValuation>();
        foreach (var sec in baseScenario.Securities)
        {
            double? market = request.MarketPrices is not null && request.MarketPrices.TryGetValue(sec.Name, out double mp) ? mp : null;
            bool priced = sec.Face > 0;
            double spread = priced && market is not null ? Engine.SolveSpread(baseScenario, sec, market.Value) : request.Oas;
            oas[sec.Name] = spread;
            var est = Engine.Price(baseScenario, sec, spread, anti);
            double? z = null;
            if (priced && est.Price > 0) z = Engine.SolveSpread(zeroVol, zeroVol.Security(sec.Name), market ?? est.Price);
            results.Add(new SecurityValuation(sec.Name, sec.Face, est.Price, est.StdError, est.PresentValue, market,
                priced ? spread : null, z, z - (priced ? spread : null), null, null,
                MonteCarloEngine.WeightedAverageLife(baseScenario, sec), null,
                MonteCarloEngine.MeanByStep(baseScenario.Paths, sec.Interest),
                MonteCarloEngine.MeanByStep(baseScenario.Paths, sec.Principal)));
        }

        if (s.ComputeRisk || s.KeyRateTenors is { Count: > 0 })
            results = AddRisk(request, results, oas);

        return new ValuationReport(Engine.Kernel.Name, request.Market.RateModel.Name, request.Prepayment.Name,
            s.Simulation.Paths, sw.Elapsed.TotalMilliseconds, results);
    }

    private List<SecurityValuation> AddRisk(ValuationRequest request, List<SecurityValuation> results, Dictionary<string, double> oas)
    {
        var s = request.Settings;
        double h = s.RiskShiftBp * 1e-4;
        var curve = request.Market.Curve;

        Dictionary<string, double> PricesFor(IDiscountCurve shifted)
        {
            var sc = Engine.Simulate(request.Structure, request.Prepayment, request.Market.WithCurve(shifted), s);
            return sc.Securities.ToDictionary(t => t.Name, t => Engine.Price(sc, t, oas[t.Name], s.Simulation.Antithetic).Price);
        }

        Dictionary<string, double>? up = null, down = null;
        if (s.ComputeRisk)
        {
            up = PricesFor(ShiftedCurve.Parallel(curve, h));
            down = PricesFor(ShiftedCurve.Parallel(curve, -h));
        }
        var krd = new Dictionary<string, Dictionary<string, double>>();
        if (s.KeyRateTenors is { Count: > 0 } keys)
        {
            for (int k = 0; k < keys.Count; k++)
            {
                var ku = PricesFor(ShiftedCurve.KeyRate(curve, keys, k, h));
                var kd = PricesFor(ShiftedCurve.KeyRate(curve, keys, k, -h));
                foreach (var r in results)
                {
                    if (!(r.Face > 0) || r.Price == 0) continue;
                    if (!krd.TryGetValue(r.Name, out var d)) krd[r.Name] = d = new Dictionary<string, double>();
                    d[$"{keys[k]:0.##}Y"] = (kd[r.Name] - ku[r.Name]) / (2 * r.Price * h);
                }
            }
        }

        return results.Select(r =>
        {
            if (!(r.Face > 0) || r.Price == 0) return r;
            double? dur = null, conv = null;
            if (up is not null && down is not null)
            {
                // D = (P− − P+)/(2 P₀ Δy), C = (P− + P+ − 2P₀)/(P₀ Δy²)   (Sec. 8.3)
                dur = (down[r.Name] - up[r.Name]) / (2 * r.Price * h);
                conv = (down[r.Name] + up[r.Name] - 2 * r.Price) / (r.Price * h * h);
            }
            return r with { EffectiveDuration = dur, EffectiveConvexity = conv, KeyRateDurations = krd.GetValueOrDefault(r.Name) };
        }).ToList();
    }

    /// <summary>
    /// Prices every security under parallel curve shifts at constant spread (common random numbers), e.g. to
    /// visualize negative convexity and price compression (Sec. 5, 12).
    /// </summary>
    public IReadOnlyList<ProfilePoint> Profile(ValuationRequest request, IEnumerable<double> shiftsBp)
    {
        ArgumentNullException.ThrowIfNull(request);
        var points = new List<ProfilePoint>();
        foreach (double bp in shiftsBp)
        {
            var market = request.Market.WithCurve(ShiftedCurve.Parallel(request.Market.Curve, bp * 1e-4));
            var sc = Engine.Simulate(request.Structure, request.Prepayment, market, request.Settings);
            var prices = sc.Securities.ToDictionary(t => t.Name, t => Engine.Price(sc, t, request.Oas, request.Settings.Simulation.Antithetic).Price);
            points.Add(new ProfilePoint(bp, market.Curve.ZeroRate(1.0 / 12.0), prices));
        }
        return points;
    }
}

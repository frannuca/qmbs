using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Qmbs.Cli;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Prepayment;
using Qmbs.Pricing;
using Qmbs.Requests;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

const string Usage = """
qmbs — agency MBS pricer

Usage:
  qmbs price      <request.json> [--paths N] [--json] [--cashflows]
  qmbs profile    <request.json> --shifts FROM:TO:STEP (bp) [--paths N] [--json]
  qmbs cashflows  <request.json> [--psa S | --cpr C] [--price P] [--json]
  qmbs calibrate  <request.json> [--json]
  qmbs synthetic  <request.json>                 (emit request with synthetic ATM quotes)
  qmbs cme-sdr    <request.json> <RT.IRS.yyyyMMdd.csv.zip> (estimate quotes for valuation date)
  qmbs bench      <request.json> [--paths N]
  qmbs data       <subcommand> ...   (loan database; 'qmbs data help')
  qmbs version
""";

try
{
    if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
    {
        Console.WriteLine(Usage);
        return args.Length == 0 ? 1 : 0;
    }
    if (args[0] == "version") return Version();
    if (args[0] == "data")
    {
        if (args.Length == 1 || args[1] is "help" or "-h" or "--help")
        {
            Console.WriteLine("Usage:\n" + DataCommands.Usage);
            return args.Length == 1 ? 1 : 0;
        }
        return DataCommands.Run(args[1..]);
    }
    if (args[0] is "synthetic" or "cme-sdr")
    {
        if (args.Length != (args[0] == "synthetic" ? 2 : 3)) throw new ArgumentException(Usage);
        var template = RequestDto.Load(args[1]);
        var rate = template.Market.RateModel;
        if (rate.Type.ToLowerInvariant() is not ("g2pp" or "hullwhite")) throw new ArgumentException("Choose g2pp or hullWhite.");
        bool two = rate.Type.Equals("g2pp", StringComparison.OrdinalIgnoreCase);
        rate.Calibrate = args[0] == "synthetic"
            ? CalibrationPanels.Synthetic(RequestMapper.BuildCurve(template), two)
            : CalibrationPanels.FromSurface(Qmbs.Data.Sources.CmeSdrSwaptions.Read(File.ReadAllBytes(args[2]), template.ValuationDate).Surface, two);
        Console.WriteLine(JsonSerializer.Serialize(template, RequestDto.JsonOptions));
        return 0;
    }
    var opts = Options.Parse(args.Skip(1).ToArray());
    return args[0] switch
    {
        "price" => Price(opts),
        "profile" => Profile(opts),
        "cashflows" => Cashflows(opts),
        "calibrate" => Calibrate(opts),
        "bench" => Bench(opts),
        _ => throw new ArgumentException($"Unknown command '{args[0]}'.\n{Usage}"),
    };
}
catch (Exception ex) when (ex is ArgumentException or InvalidDataException or FileNotFoundException or InvalidOperationException
                               or Qmbs.Core.QmbsException or JsonException or FormatException or NotSupportedException
                               or HttpRequestException or TaskCanceledException or IOException or Microsoft.Data.Sqlite.SqliteException)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 2;
}

static int Version()
{
    Console.WriteLine($"qmbs {typeof(ValuationService).Assembly.GetName().Version}");
    return 0;
}

static int Price(Options o)
{
    var dto = RequestDto.Load(o.File);
    var (request, calibration) = RequestMapper.Build(dto, o.Paths);
    var service = new ValuationService(new MonteCarloEngine(ManagedKernel.Instance));
    var report = service.Value(request);
    if (o.Json)
    {
        var payload = new
        {
            report.Kernel, report.RateModel, report.PrepaymentModel, report.Paths, report.ElapsedMs,
            Calibration = calibration,
            Collateral = request.Structure.Collateral,
            DynamicWac = request.Structure.Collateral.Cohorts is not null,
            ProjectionMonths = request.Structure.Collateral.ProjectionMonths,
            MeanWac = o.IncludeCashflows ? report.MeanWac : null,
            MortgageSpread = request.Market.MortgageRate.Spread,
            Securities = report.Securities.Select(s => new
            {
                s.Name, s.Face, s.Price, s.StdError, s.PresentValue, s.MarketPrice,
                OasBp = s.Oas * 1e4, ZSpreadBp = s.ZSpread * 1e4, OptionCostBp = s.OptionCost * 1e4,
                s.EffectiveDuration, s.EffectiveConvexity, s.WeightedAverageLife, s.KeyRateDurations,
                MeanInterest = o.IncludeCashflows ? s.MeanInterest : null,
                MeanPrincipal = o.IncludeCashflows ? s.MeanPrincipal : null,
            }),
        };
        Console.WriteLine(JsonSerializer.Serialize(payload, RequestDto.JsonOptions));
        return 0;
    }
    Console.WriteLine($"kernel={report.Kernel}  model={report.RateModel}  prepay={report.PrepaymentModel}  paths={report.Paths}  time={report.ElapsedMs:F0}ms");
    if (dto.Collateral.DynamicWac || dto.Collateral.FromDatabase is not null || dto.Market.MortgageRate.SpreadFromDatabase is not null)
    {
        var pool = request.Structure.Collateral;
        Console.WriteLine($"collateral {pool.Id}: balance={pool.Balance:N0} WAC={pool.Wac * 100:F3}% net={pool.NetCoupon * 100:F3}% WAM={pool.Wam} WALA={pool.Wala}" +
                          $"  mortgage spread={request.Market.MortgageRate.Spread * 1e4:F0}bp");
    }
    if (request.Structure.Collateral.Cohorts is { } cohorts)
        Console.WriteLine($"dynamic WAC: {cohorts.Count} cohorts; {request.Structure.Collateral.ProjectionMonths} projection months");
    if (calibration is not null)
        Console.WriteLine($"calibrated {report.RateModel}: kappa={calibration.Kappa:F4} sigma={calibration.Sigma * 1e4:F1}bp rmse={calibration.RmseBp:F2}bp" + (calibration.B is null ? "" : $" b={calibration.B:F5} eta={calibration.Eta:F6} rho={calibration.Rho:F5}"));
    Console.WriteLine();
    Console.WriteLine($"{"security",-12}{"face",16}{"price",12}{"±se",8}{"OAS bp",9}{"Z bp",8}{"optc bp",9}{"effDur",8}{"effCvx",9}{"WAL",7}");
    foreach (var s in report.Securities)
    {
        string F(double? v, string fmt) => v is double d ? d.ToString(fmt, CultureInfo.InvariantCulture) : "-";
        string price = s.Face > 0 ? s.Price.ToString("F4") : $"PV {s.PresentValue:N0}";
        Console.WriteLine($"{s.Name,-12}{s.Face,16:N2}{price,12}{F(s.Face > 0 ? s.StdError : null, "F4"),8}{F(s.Oas * 1e4, "F1"),9}{F(s.ZSpread * 1e4, "F1"),8}" +
                          $"{F(s.OptionCost * 1e4, "F1"),9}{F(s.EffectiveDuration, "F2"),8}{F(s.EffectiveConvexity, "F2"),9}{F(s.Face > 0 ? s.WeightedAverageLife : null, "F2"),7}");
        if (s.KeyRateDurations is { Count: > 0 } krd)
            Console.WriteLine($"{"",12}KRD: " + string.Join("  ", krd.Select(kv => $"{kv.Key}={kv.Value:F2}")));
    }
    return 0;
}

static int Profile(Options o)
{
    var dto = RequestDto.Load(o.File);
    var (request, _) = RequestMapper.Build(dto, o.Paths);
    if (o.Shifts is null) throw new ArgumentException("profile requires --shifts FROM:TO:STEP.");
    var service = new ValuationService(new MonteCarloEngine(ManagedKernel.Instance));
    var points = service.Profile(request with { Settings = request.Settings with { ComputeRisk = false } }, o.Shifts);
    if (o.Json)
    {
        Console.WriteLine(JsonSerializer.Serialize(points, RequestDto.JsonOptions));
        return 0;
    }
    var names = points[0].Prices.Keys.ToList();
    Console.WriteLine($"{"shift bp",9}{"r0 %",8}" + string.Concat(names.Select(n => $"{n,12}")));
    foreach (var p in points)
        Console.WriteLine($"{p.ShiftBp,9:F0}{p.ShortRate * 100,8:F3}" + string.Concat(names.Select(n => $"{p.Prices[n],12:F4}")));
    return 0;
}

static int Cashflows(Options o)
{
    var dto = RequestDto.Load(o.File);
    var pool = RequestMapper.BuildPool(dto);
    IPrepaymentModel model = o.Psa is double psa ? new PsaModel(psa)
        : o.Cpr is double cpr ? new ConstantCprModel(cpr)
        : RequestMapper.BuildPrepayment(dto);
    IReadOnlyList<double>? mortgageRates = null;
    if (model.IsRateDependent)
    {
        // Rate-dependent model: project along the zero-volatility (forward) path.
        var curve = RequestMapper.BuildCurve(dto);
        var (rateModel, _) = RequestMapper.BuildRateModel(dto, curve);
        var spec = rateModel.WithSigma(0).BuildPathSpec(pool.ProjectionMonths, 1.0 / 12.0, RequestMapper.BuildMortgageRate(dto, curve), Qmbs.Core.DiscountConvention.Continuous);
        mortgageRates = spec.MortgageIntercept;
    }
    var rows = StaticCashflowProjector.Project(pool, model.ToSpec(dto.ValuationDate.Month % 12), mortgageRates);
    double wal = StaticCashflowProjector.WeightedAverageLife(rows);
    double? yield = o.Price is double price ? StaticAnalytics.YieldFromPrice(rows, pool.Balance, price, pool.PaymentDelayDays) : null;
    double? modDur = yield is double y ? StaticAnalytics.ModifiedDuration(rows, pool.Balance, y, pool.PaymentDelayDays) : null;
    if (o.Json)
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Model = model.Name, Wal = wal, MortgageYield = yield,
            BondEquivalentYield = yield is double yy ? StaticAnalytics.BondEquivalentYield(yy) : (double?)null,
            ModifiedDuration = modDur,
            Rows = rows.Select(r => new { r.Period, r.BeginBalance, r.Interest, r.ScheduledPrincipal, r.Prepayment, r.Total, r.Cpr }),
        }, RequestDto.JsonOptions));
        return 0;
    }
    Console.WriteLine($"{pool.Id}: {model.Name}  WAL={wal:F2}y" + (yield is double yv ? $"  yield={yv * 100:F3}% (BEY {StaticAnalytics.BondEquivalentYield(yv) * 100:F3}%)  modDur={modDur:F2}" : ""));
    Console.WriteLine($"{"month",6}{"balance",16}{"interest",14}{"sched",14}{"prepay",14}{"CPR %",8}");
    foreach (var r in rows.Where(r => r.Period <= 12 || r.Period % 12 == 0))
        Console.WriteLine($"{r.Period,6}{r.BeginBalance,16:N2}{r.Interest,14:N2}{r.ScheduledPrincipal,14:N2}{r.Prepayment,14:N2}{r.Cpr * 100,8:F2}");
    return 0;
}

static int Calibrate(Options o)
{
    var dto = RequestDto.Load(o.File);
    var curve = RequestMapper.BuildCurve(dto);
    var (model, calibration) = RequestMapper.BuildRateModel(dto, curve);
    if (calibration is null) throw new InvalidDataException("market.rateModel.calibrate with swaptions is required.");
    var quotes = dto.Market.RateModel.Calibrate!.Swaptions;
    if (o.Json)
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            calibration.Kappa, calibration.Sigma, calibration.B, calibration.Eta, calibration.Rho, calibration.RmseBp,
            Quotes = quotes.Select((q, i) => new { q.Expiry, q.Tenor, q.Observed, q.Weight, MarketBp = q.NormalVolBp, ModelBp = calibration.ModelVols[i] * 1e4 }),
        }, RequestDto.JsonOptions));
        return 0;
    }
    Console.WriteLine($"{model.Name}: kappa={calibration.Kappa:F5} sigma={calibration.Sigma:F6} ({calibration.Sigma * 1e4:F1}bp)  rmse={calibration.RmseBp:F2}bp" + (calibration.B is null ? "" : $" b={calibration.B:F5} eta={calibration.Eta:F6} rho={calibration.Rho:F5}"));
    Console.WriteLine($"{"expiry",8}{"tenor",8}{"market",10}{"model",10}");
    for (int i = 0; i < quotes.Count; i++)
        Console.WriteLine($"{quotes[i].Expiry,8}{quotes[i].Tenor,8}{quotes[i].NormalVolBp,10:F1}{calibration.ModelVols[i] * 1e4,10:F1}");
    return 0;
}

static int Bench(Options o)
{
    var dto = RequestDto.Load(o.File);
    var (request, _) = RequestMapper.Build(dto, o.Paths);
    var pool = request.Structure.Collateral;
    var spec = request.Market.RateModel.BuildPathSpec(pool.ProjectionMonths, 1.0 / 12.0, request.Market.MortgageRate, request.Settings.Discounting);
    var prepay = request.Prepayment.ToSpec(dto.ValuationDate.Month % 12);
    var kernel = ManagedKernel.Instance;

    // Timed run on all cores, then a single-threaded simulation that must reproduce it exactly.
    var results = new List<double[]>();
    foreach (int threads in new[] { 0, 1 })
    {
        var sim = request.Settings.Simulation with { MaxDegreeOfParallelism = threads };
        var warm = kernel.Simulate(pool.ToSpec(), spec, prepay, sim with { Paths = 64 });
        kernel.PresentValues(warm, warm.TotalCashflow(), 0, pool.PaymentDelayYears, new double[warm.Paths]);
        var sw = Stopwatch.StartNew();
        var paths = kernel.Simulate(pool.ToSpec(), spec, prepay, sim);
        double simMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var pv = new double[paths.Paths];
        kernel.PresentValues(paths, paths.TotalCashflow(), 0, pool.PaymentDelayYears, pv);
        double pvMs = sw.Elapsed.TotalMilliseconds;
        results.Add(pv);
        Console.WriteLine($"simulate threads={sim.EffectiveThreads,-3} paths={paths.Paths} simulate={simMs,8:F1}ms  discount={pvMs,7:F1}ms  price={pv.Average() / pool.Balance * 100:F6}");
    }
    Console.WriteLine($"determinism: max |ΔPV| across thread counts = {results[0].Zip(results[1], (x, y) => Math.Abs(x - y)).Max():E2}");
    return 0;
}

/// <summary>Minimal argument parser (positional request file + flags).</summary>
internal sealed class Options
{
    public string File { get; private set; } = "";
    public int? Paths { get; private set; }
    public bool Json { get; private set; }
    public bool IncludeCashflows { get; private set; }
    public double[]? Shifts { get; private set; }
    public double? Psa { get; private set; }
    public double? Cpr { get; private set; }
    public double? Price { get; private set; }

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}.");
            double Num() => double.Parse(Next(), CultureInfo.InvariantCulture);
            switch (args[i])
            {
                case "--paths": o.Paths = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--json": o.Json = true; break;
                case "--cashflows": o.IncludeCashflows = true; break;
                case "--shifts": o.Shifts = ParseRange(Next()); break;
                case "--psa": o.Psa = Num(); break;
                case "--cpr": o.Cpr = Num(); break;
                case "--price": o.Price = Num(); break;
                default:
                    if (args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unknown option {args[i]}.");
                    if (o.File.Length > 0) throw new ArgumentException($"Unexpected argument {args[i]}.");
                    o.File = args[i];
                    break;
            }
        }
        if (o.File.Length == 0) throw new ArgumentException("A request file is required.");
        return o;
    }

    private static double[] ParseRange(string s)
    {
        var parts = s.Split(':').Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        if (parts.Length != 3 || parts[2] <= 0 || parts[1] < parts[0]) throw new ArgumentException("--shifts expects FROM:TO:STEP with STEP > 0.");
        var list = new List<double>();
        for (double x = parts[0]; x <= parts[1] + 1e-9; x += parts[2]) list.Add(Math.Round(x, 6));
        return list.ToArray();
    }
}

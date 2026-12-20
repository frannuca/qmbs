using System.Globalization;
using System.Text.Json;
using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Data.Sources;
using Qmbs.Data.Storage;
using Qmbs.MarketData;
using Qmbs.Requests;

namespace Qmbs.Cli;

/// <summary><c>qmbs data …</c>: collect agency loan files and market series into the local SQLite database and query it.</summary>
internal static class DataCommands
{
    public const string Usage = """
      qmbs data init         [--db PATH]
      qmbs data import       <file|dir|zip>... [--db PATH] [--force]
      qmbs data scan         <file|dir|zip>... [--db PATH]
      qmbs data sources
      qmbs data download     ginnie --from YYYY-MM [--to YYYY-MM] [--profile EMAIL:ID] [--dir DIR] [--import] [--db PATH]
      qmbs data fetch-market [--db PATH] [--from YYYY-MM-DD] [--series ID,ID,...] [--api-key KEY]
      qmbs data summary      [--db PATH] [--json]
      qmbs data pool         [--db PATH] [cohort] [--as-of YYYY-MM] [--net-coupon C | --fee-strip F] [--max-dlq N] [--json]
      qmbs data speeds       [--db PATH] [cohort] [--from YYYY-MM] [--to YYYY-MM] [--json]
      qmbs data curve        --date YYYY-MM-DD [--db PATH] [--json]
        cohort: [--agency FRE|FNM|GNM] [--vintage YYYY[:YYYY]] [--rate MIN:MAX] [--term N] [--state CA,TX] [--purpose P|C|N] [--min-fico N]
        PATH defaults to $QMBS_DB, then data/qmbs.db. --profile defaults to $GINNIE_PROFILE; --dir to data/downloads/ginnie
        next to the database. Freddie Mac and Fannie Mae have no download API: download in the browser, then import.
    """;

    public static int Run(string[] args)
    {
        if (args.Length == 0) throw new ArgumentException($"Missing data subcommand.\nUsage:\n{Usage}");
        var o = DataOptions.Parse(args.Skip(1).ToArray());
        return args[0] switch
        {
            "init" => Init(o),
            "import" => Import(o),
            "scan" => Scan(o),
            "sources" => Sources(),
            "download" => Download(o),
            "fetch-market" => FetchMarket(o),
            "summary" => Summary(o),
            "pool" => Pool(o),
            "speeds" => Speeds(o),
            "curve" => Curve(o),
            _ => throw new ArgumentException($"Unknown data subcommand '{args[0]}'.\nUsage:\n{Usage}"),
        };
    }

    private static int Init(DataOptions o)
    {
        using var db = LoanDatabase.Open(o.Database);
        Console.WriteLine($"database ready: {db.Path}");
        return 0;
    }

    private static int Import(DataOptions o)
    {
        if (o.Inputs.Count == 0) throw new ArgumentException("data import needs at least one file, directory or zip.");
        using var db = LoanDatabase.Open(o.Database);
        Console.WriteLine($"importing into {db.Path}");
        var results = new LoanDataCollector(db, Console.Out).Import(o.Inputs, o.Force);
        foreach (var r in results.Where(r => r.Kind is null)) Console.WriteLine($"  {r.Name}: {r.Status}");
        Console.WriteLine($"done: {results.Count(r => r.Status == "imported")} imported, {results.Count(r => r.Status != "imported")} skipped, " +
                          $"{results.Sum(r => r.Rows):N0} rows, {results.Sum(r => r.Rejected):N0} rejected");
        return results.Any(r => r.Rejected > 0) ? 3 : 0;
    }

    private static int Scan(DataOptions o)
    {
        if (o.Inputs.Count == 0) throw new ArgumentException("data scan needs at least one file, directory or zip.");
        using var db = LoanDatabase.Open(o.Database);
        foreach (var f in new LoanDataCollector(db).Scan(o.Inputs))
            Console.WriteLine($"  {(f.Kind is null ? "-" : f.Imported == true ? "imported" : "new"),-9}{f.Kind?.ToString() ?? "unrecognized",-22}{f.Source}");
        return 0;
    }

    private static int Sources()
    {
        foreach (var s in AgencySources.All)
        {
            Console.WriteLine($"{Agencies.Name(s.Agency)} ({s.Agency}): {s.Dataset}");
            Console.WriteLine($"  files:  {s.Files}");
            Console.WriteLine($"  access: {s.Access}");
            Console.WriteLine($"  page:   {s.DownloadPage}");
        }
        return 0;
    }

    private static int Download(DataOptions o)
    {
        if (o.Inputs is not ["ginnie" or "gnm" or "GNM"])
            throw new ArgumentException("data download supports 'ginnie' only: Freddie Mac (Clarity) and Fannie Mae (Data Dynamics) have no download API; " +
                                        "download their files in the browser and run 'qmbs data import'.");
        int from = o.FromPeriod ?? throw new ArgumentException("data download ginnie requires --from YYYY-MM.");
        var profile = (o.Profile is { } p ? GinnieProfile.Parse(p) : GinnieProfile.FromEnvironment())
                      ?? throw new ArgumentException($"Give the Ginnie Mae profile with --profile EMAIL:ID or ${GinnieProfile.EnvironmentVariable}.");
        var months = GinnieMaeDownloader.Months(from, o.ToPeriod ?? from);
        string dir = o.Directory ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(o.Database))!, "downloads", "ginnie");
        using var http = GinnieMaeDownloader.CreateHttpClient();
        Console.WriteLine($"downloading {months.Count} Ginnie Mae monthly file(s) into {dir}");
        var files = new GinnieMaeDownloader(http, profile).DownloadMonthsAsync(months, dir, Console.Out).GetAwaiter().GetResult();
        if (!o.ImportAfter) return 0;
        var ready = files.Where(f => f.Bytes > 0).Select(f => f.Path).ToList();
        if (ready.Count == 0) return 0;
        using var db = LoanDatabase.Open(o.Database);
        var results = new LoanDataCollector(db, Console.Out).Import(ready, o.Force);
        Console.WriteLine($"done: {results.Count(r => r.Status == "imported")} imported, {results.Sum(r => r.Rows):N0} rows, {results.Sum(r => r.Rejected):N0} rejected");
        return results.Any(r => r.Rejected > 0) ? 3 : 0;
    }

    private static int FetchMarket(DataOptions o)
    {
        using var db = LoanDatabase.Open(o.Database);
        using var http = FredCollector.CreateHttpClient();
        var collector = new FredCollector(http, o.ApiKey ?? Environment.GetEnvironmentVariable("FRED_API_KEY"));
        var series = o.Series ?? FredCollector.DefaultSeries.Select(s => s.Id).ToList();
        Console.WriteLine($"fetching {series.Count} series from FRED into {db.Path}");
        var stored = collector.CollectAsync(db, series, o.From, Console.Out).GetAwaiter().GetResult();
        Console.WriteLine($"done: {stored.Values.Sum():N0} observations");
        return 0;
    }

    private static int Summary(DataOptions o)
    {
        using var db = LoanDatabase.Open(o.Database, readOnly: true);
        var s = db.Summary();
        if (o.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                s.Path, s.Loans, s.LoanMonths, s.FirstPeriod, s.LastPeriod,
                ByAgency = s.ByAgency.Select(a => new { a.Agency, a.Loans, a.OriginalUpb }),
                MarketSeries = s.MarketSeries.Select(m => new { m.Series, m.Observations, m.First, m.Last }),
                Imports = s.Imports.Select(i => new { i.File, i.Kind, i.Rows, i.Rejected, i.ImportedUtc }),
            }, RequestDto.JsonOptions));
            return 0;
        }
        Console.WriteLine($"{s.Path}");
        Console.WriteLine($"loans={s.Loans:N0}  loan-months={s.LoanMonths:N0}  periods={(s.FirstPeriod is int f ? $"{YearMonth.Format(f)}..{YearMonth.Format(s.LastPeriod!.Value)}" : "-")}");
        foreach (var a in s.ByAgency) Console.WriteLine($"  {a.Agency}: {a.Loans,12:N0} loans  original UPB {a.OriginalUpb,20:N0}");
        if (s.MarketSeries.Count > 0) Console.WriteLine("market series:");
        foreach (var m in s.MarketSeries) Console.WriteLine($"  {m.Series,-14}{m.Observations,8:N0}  {m.First:yyyy-MM-dd}..{m.Last:yyyy-MM-dd}");
        if (s.Imports.Count > 0) Console.WriteLine("imports:");
        foreach (var i in s.Imports) Console.WriteLine($"  {i.ImportedUtc}  {i.File,-32}{i.Kind,-22}{i.Rows,14:N0}" + (i.Rejected > 0 ? $"  ({i.Rejected:N0} rejected)" : ""));
        return 0;
    }

    private static int Pool(DataOptions o)
    {
        using var db = LoanDatabase.Open(o.Database, readOnly: true);
        var c = CohortPoolBuilder.Build(db, o.Cohort, new PoolOptions(o.AsOf, NetCoupon: o.NetCoupon, FeeStrip: o.FeeStrip ?? 0.0075,
            MaxDelinquencyMonths: o.MaxDelinquency, PaymentDelayDays: Agencies.PaymentDelayDays(o.Cohort.Agency)));
        var p = c.Pool;
        // The "collateral" block can be pasted into a request file as-is.
        var collateral = new CollateralDto
        {
            Id = p.Id, Balance = Math.Round(p.Balance, 2), Wac = Math.Round(p.Wac, 6), NetCoupon = Math.Round(p.NetCoupon, 6),
            Wam = p.Wam, Wala = p.Wala, PaymentDelayDays = p.PaymentDelayDays,
        };
        if (o.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Cohort = c.Description, AsOf = YearMonth.Format(c.AsOf), c.Loans, c.OriginalBalance, c.WaCreditScore, c.WaLtv,
                c.ReportedBalanceShare, Collateral = collateral,
            }, RequestDto.JsonOptions));
            return 0;
        }
        Console.WriteLine($"cohort {c.Description} as of {YearMonth.Format(c.AsOf)}: {c.Loans:N0} active loans");
        Console.WriteLine($"  balance {p.Balance:N0} (original {c.OriginalBalance:N0}, factor {p.Balance / c.OriginalBalance:F4})");
        Console.WriteLine($"  WAC {p.Wac * 100:F3}%  net coupon {p.NetCoupon * 100:F3}%  WAM {p.Wam}  WALA {p.Wala}" +
                          $"  FICO {c.WaCreditScore:F0}  LTV {c.WaLtv:F1}  reported balances {c.ReportedBalanceShare:P1}");
        Console.WriteLine("collateral block:");
        Console.WriteLine(JsonSerializer.Serialize(collateral, RequestDto.JsonOptions));
        return 0;
    }

    private static int Speeds(DataOptions o)
    {
        using var db = LoanDatabase.Open(o.Database, readOnly: true);
        var rows = PrepaymentSpeeds.Compute(db, o.Cohort, o.FromPeriod, o.ToPeriod);
        if (o.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(rows.Select(r => new
            {
                Period = YearMonth.Format(r.Period), r.Loans, r.StartBalance, r.Smm, r.Cpr, r.Wac, r.Wala, r.Payoffs, r.Curtailments,
                r.MarketRate, r.Incentive,
            }), RequestDto.JsonOptions));
            return 0;
        }
        Console.WriteLine($"cohort {o.Cohort.Describe()}");
        Console.WriteLine($"{"month",8}{"loans",10}{"balance",18}{"CPR %",8}{"payoffs",9}{"WAC %",8}{"WALA",6}{"PMMS %",8}{"incent bp",10}");
        foreach (var r in rows)
            Console.WriteLine($"{YearMonth.Format(r.Period),8}{r.Loans,10:N0}{r.StartBalance,18:N0}{r.Cpr * 100,8:F2}{r.Payoffs,9:N0}{r.Wac * 100,8:F3}{r.Wala,6:F0}" +
                              $"{(r.MarketRate is double m ? (m * 100).ToString("F2", CultureInfo.InvariantCulture) : "-"),8}" +
                              $"{(r.Incentive is double i ? (i * 1e4).ToString("F0", CultureInfo.InvariantCulture) : "-"),10}");
        return 0;
    }

    private static int Curve(DataOptions o)
    {
        var date = o.Date ?? throw new ArgumentException("data curve requires --date YYYY-MM-DD.");
        using var db = LoanDatabase.Open(o.Database, readOnly: true);
        var market = new DatabaseMarket(db);
        var points = market.TreasuryPoints(date);
        var curve = market.TreasuryCurve(date);
        (DateOnly Date, double Rate)? pmms = null;
        try { pmms = market.MortgageRate(date); }
        catch (InvalidDataException) { }
        double? spread = pmms is { } m ? m.Rate - curve.ZeroRate(10) : null;
        if (o.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Date = date,
                Points = points.Select(p => new { p.Series, p.TenorYears, p.ObservationDate, p.Yield, ZeroRate = curve.ZeroRate(p.TenorYears) }),
                Mortgage30 = pmms?.Rate, MortgageSpread10Y = spread,
            }, RequestDto.JsonOptions));
            return 0;
        }
        Console.WriteLine($"Treasury curve for {date:yyyy-MM-dd}");
        Console.WriteLine($"{"series",-8}{"tenor",7}{"obs date",12}{"CMT %",8}{"zero cc %",11}");
        foreach (var p in points)
            Console.WriteLine($"{p.Series,-8}{p.TenorYears,7:0.##}{p.ObservationDate,12:yyyy-MM-dd}{p.Yield * 100,8:F3}{curve.ZeroRate(p.TenorYears) * 100,11:F3}");
        if (pmms is { } pm)
            Console.WriteLine($"PMMS 30Y {pm.Rate * 100:F2}% ({pm.Date:yyyy-MM-dd})  →  mortgage spread over 10Y zero: {spread * 1e4:F0}bp");
        return 0;
    }

    private sealed class DataOptions
    {
        public string Database { get; private set; } = Environment.GetEnvironmentVariable("QMBS_DB") is { Length: > 0 } env ? env : Path.Combine("data", "qmbs.db");
        public List<string> Inputs { get; } = [];
        public bool Force { get; private set; }
        public bool Json { get; private set; }
        public DateOnly? From { get; private set; }
        public DateOnly? Date { get; private set; }
        public int? FromPeriod { get; private set; }
        public int? ToPeriod { get; private set; }
        public int? AsOf { get; private set; }
        public List<string>? Series { get; private set; }
        public string? ApiKey { get; private set; }
        public string? Profile { get; private set; }
        public string? Directory { get; private set; }
        public bool ImportAfter { get; private set; }
        public double? NetCoupon { get; private set; }
        public double? FeeStrip { get; private set; }
        public int? MaxDelinquency { get; private set; } = 3;
        public CohortFilter Cohort { get; private set; } = new();

        public static DataOptions Parse(string[] args)
        {
            var o = new DataOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}.");
                double Num() => double.Parse(Next(), CultureInfo.InvariantCulture);
                int Int() => int.Parse(Next(), CultureInfo.InvariantCulture);
                DateOnly Day() => DateOnly.ParseExact(Next(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                switch (args[i])
                {
                    case "--db": o.Database = Next(); break;
                    case "--force": o.Force = true; break;
                    case "--json": o.Json = true; break;
                    case "--date": o.Date = Day(); break;
                    case "--from":
                        // fetch-market takes a date, speeds a month; accept both.
                        string from = Next();
                        if (from.Length == 10) o.From = DateOnly.ParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                        o.FromPeriod = YearMonth.Parse(from);
                        break;
                    case "--to": o.ToPeriod = YearMonth.Parse(Next()); break;
                    case "--as-of": o.AsOf = YearMonth.Parse(Next()); break;
                    case "--series": o.Series = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(); break;
                    case "--api-key": o.ApiKey = Next(); break;
                    case "--profile": o.Profile = Next(); break;
                    case "--dir": o.Directory = Next(); break;
                    case "--import": o.ImportAfter = true; break;
                    case "--net-coupon": o.NetCoupon = Num(); break;
                    case "--fee-strip": o.FeeStrip = Num(); break;
                    case "--max-dlq":
                        string dlq = Next();
                        o.MaxDelinquency = dlq == "none" ? null : int.Parse(dlq, CultureInfo.InvariantCulture);
                        break;
                    case "--agency": o.Cohort = o.Cohort with { Agency = Agencies.Normalize(Next()) }; break;
                    case "--vintage":
                        var (vf, vt) = Range(Next(), s => int.Parse(s, CultureInfo.InvariantCulture));
                        o.Cohort = o.Cohort with { VintageFrom = vf, VintageTo = vt };
                        break;
                    case "--rate":
                        var (rmin, rmax) = Range(Next(), s => double.Parse(s, CultureInfo.InvariantCulture));
                        o.Cohort = o.Cohort with { RateMin = rmin, RateMax = rmax };
                        break;
                    case "--term": o.Cohort = o.Cohort with { Term = Int() }; break;
                    case "--state": o.Cohort = o.Cohort with { States = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) }; break;
                    case "--purpose": o.Cohort = o.Cohort with { Purpose = Next() }; break;
                    case "--min-fico": o.Cohort = o.Cohort with { MinCreditScore = Int() }; break;
                    default:
                        if (args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unknown option {args[i]}.");
                        o.Inputs.Add(args[i]);
                        break;
                }
            }
            return o;
        }

        /// <summary>"A" → (A, A); "A:B" → (A, B).</summary>
        private static (T, T) Range<T>(string s, Func<string, T> parse)
        {
            var parts = s.Split(':');
            return parts.Length switch
            {
                1 => (parse(parts[0]), parse(parts[0])),
                2 => (parse(parts[0]), parse(parts[1])),
                _ => throw new ArgumentException($"Expected VALUE or MIN:MAX, got '{s}'."),
            };
        }
    }
}

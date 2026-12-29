using System.Globalization;
using System.IO.Compression;
using Microsoft.VisualBasic.FileIO;

namespace Qmbs.Data.Sources;

/// <summary>Research proxy from same-day public CFTC reports. No dealer mid or official ATM flag is supplied.</summary>
public static class DtccSwaptions
{
    public const int MaxCsvBytes = 128_000_000;
    public const string Source = "DTCC USD OIS paired trades (ATM estimate, flat strike)";
    public sealed record Pair(string CallId, string PutId, string Execution, DateOnly Expiry, int Years,
        double Strike, double Notional, double Premium, double VolBp);
    public sealed record Preview(SwaptionSurface Surface, List<Pair> Pairs);

    public static Uri Archive(DateOnly date) => new(FormattableString.Invariant(
        $"https://pddata.dtcc.com/ppd/api/report/cumulative/cftc/CFTC_CUMULATIVE_RATES_{date:yyyy_MM_dd}.zip"));

    public static async Task<Preview> DownloadAsync(DateOnly date, CancellationToken token)
    {
        if (date == default || date > DateOnly.FromDateTime(DateTime.UtcNow))
            throw new ArgumentException("Select a past or current UTC report date.");
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { MaxResponseContentBufferSize = 24_000_000, Timeout = TimeSpan.FromSeconds(60) };
        using var response = await client.GetAsync(Archive(date), token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"DTCC report unavailable for {date:yyyy-MM-dd} (HTTP {(int)response.StatusCode}). Try another business day.");
        var bytes = await response.Content.ReadAsByteArrayAsync(token);
        return await Task.Run(() => Read(bytes, date, token), token);
    }

    private sealed record Terms(string Timestamp, string Venue, DateOnly Expiry, DateOnly Maturity,
        double Strike, double Notional, double Premium);

    public static Preview Read(byte[] bytes, DateOnly date, CancellationToken token = default)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var entry = zip.GetEntry(Path.GetFileNameWithoutExtension(Archive(date).AbsolutePath) + ".csv");
        if (entry is null || entry.Length > MaxCsvBytes)
            throw new InvalidDataException("Unexpected DTCC report date, file name or expanded size.");
        using var stream = entry.Open();
        return ReadTrades(stream, date, Source, token);
    }

    public static Preview ReadCsv(Stream csv, DateOnly date, bool cme, CancellationToken token = default)
    {
        if (date == default || csv.Length is <= 0 or > MaxCsvBytes)
            throw new InvalidDataException("Choose a dated rates CSV of up to 128 MB.");
        return ReadTrades(csv, date, cme ? CmeSdrSwaptions.Source : Source, token);
    }

    internal static Preview ReadTrades(Stream stream, DateOnly date, string source, CancellationToken token)
    {
        bool cme = source == CmeSdrSwaptions.Source;
        using var csv = new TextFieldParser(stream);
        csv.SetDelimiters(",");
        var headers = csv.ReadFields() ?? throw new InvalidDataException("Empty rates report.");
        var index = cme ? CmeSdrSwaptions.MapHeaders(headers) : headers.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i, StringComparer.OrdinalIgnoreCase);
        var trades = new List<(Terms Terms, string Id, bool Call)>();
        var amended = new HashSet<string>();
        string day = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        static bool Amount(string text, out double n) =>
            double.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out n) && n > 0 && double.IsFinite(n);
        static bool Day(string text, out DateOnly d) =>
            DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        int rows = 0, usd = 0, premiums = 0, products = 0;
        while (!csv.EndOfData)
        {
            token.ThrowIfCancellationRequested();
            var row = csv.ReadFields();
            if (row is null) break;
            string Get(string key)
            {
                if (!index.TryGetValue(key, out int i) || i >= row.Length)
                    throw new InvalidDataException($"Unsupported rates report layout. Missing {key}.");
                string value = row[i];
                if (cme && key is "Package indicator" or "Non-standardized term indicator")
                    return value.ToUpperInvariant() is "FALSE" or "N" or "0" ? "FALSE" : value;
                return value;
            }
            if (Get("Original Dissemination Identifier") is { Length: > 0 } previous) amended.Add(previous);
            string product = Get("UPI FISN");
            rows++;
            if (Get("Notional currency-Leg 1") == "USD") usd++;
            if (Get("Option Premium Amount").Length > 0) premiums++;
            if (product is not ("NA/O Call Epn OIS USD" or "NA/O P Epn OIS USD")) continue;
            products++;
            if (Get("Action type") != "NEWT" || Get("Event type") != "TRAD" ||
                Get("Package indicator") != "FALSE" || Get("Non-standardized term indicator") != "FALSE" ||
                Get("Execution Timestamp") is not { Length: > 10 } time || !time.StartsWith(day + "T", StringComparison.Ordinal) ||
                Get("Option Premium Currency") != "USD" || Get("Notional currency-Leg 1") != "USD" ||
                Get("Strike price notation") != "3" || Get("First exercise date") != Get("Expiration Date") ||
                !Day(Get("Expiration Date"), out var expiry) || expiry <= date ||
                !Day(Get("Maturity date of the underlier"), out var maturity) ||
                !Amount(Get("Strike Price"), out double strike) || strike >= 1 ||
                !Amount(Get("Notional amount-Leg 1"), out double notional) ||
                !Amount(Get("Option Premium Amount"), out double premium)) continue;
            string leg = product.Contains("Call") ? "1" : "2";
            if (Get("Fixed rate payment frequency period-Leg " + leg) != "YEAR" ||
                Get("Fixed rate payment frequency period multiplier-Leg " + leg) != "1") continue;
            trades.Add((new(time, Get("Platform identifier"), expiry, maturity, strike, notional, premium),
                Get("Dissemination Identifier"), leg == "1"));
        }

        var pairs = new List<Pair>();
        foreach (var group in trades.Where(x => x.Id.Length > 0 && !amended.Contains(x.Id)).GroupBy(x => x.Terms))
        {
            if (group.Count() != 2 || group.Count(x => x.Call) != 1) continue;
            var t = group.Key;
            int years = (int)Math.Round((t.Maturity.DayNumber - t.Expiry.DayNumber) / 365.25);
            if (years is < 1 or > 50 || Math.Abs(t.Expiry.AddYears(years).DayNumber - t.Maturity.DayNumber) > 7) continue;
            // Equal premiums suggest F = K by put-call parity. Assume annual flat par K for the annuity.
            double expiry = (t.Expiry.DayNumber - date.DayNumber) / 365.0;
            double annuity = Enumerable.Range(1, years).Sum(i => Math.Pow(1 + t.Strike, -expiry - i));
            double vol = 1e4 * t.Premium / t.Notional / (annuity * Math.Sqrt(expiry / (2 * Math.PI)));
            if (vol is > 0 and <= 10000)
                pairs.Add(new(group.Single(x => x.Call).Id, group.Single(x => !x.Call).Id, t.Timestamp,
                    t.Expiry, years, t.Strike, t.Notional, t.Premium, vol));
        }
        if (pairs.Count == 0)
        {
            string reason = products == 0 ? "No supported European USD OIS swaptions."
                : trades.Count == 0 ? "No swaption legs passed the execution date, contract and premium filters."
                : "No eligible equal-premium call and put pairs remained after matching.";
            throw new InvalidDataException($"{(cme ? "CME SDR" : "DTCC")} report for {day} · {rows} rows · " +
                $"{usd} with USD leg 1 · {premiums} with option premiums. {reason} Try another report or a saved snapshot.");
        }
        var nodes = pairs.GroupBy(x => (x.Expiry, x.Years)).OrderBy(x => x.Key.Expiry).ThenBy(x => x.Key.Years)
            .Select(g => new NormalNode($"{g.Key.Expiry.DayNumber - date.DayNumber}D", $"{g.Key.Years}Y",
                g.Average(x => x.VolBp))).ToList();
        return new(new SwaptionSurface(date, source, "USD", "ATM_NORMAL_BP", nodes).Validate(), pairs);
    }
}

using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Qmbs.Data.Storage;

namespace Qmbs.Data.Sources;

/// <summary>A FRED series and what it is used for.</summary>
public sealed record FredSeries(string Id, string Description, double? TenorYears = null);

/// <summary>
/// Downloads market series from FRED (Federal Reserve Bank of St. Louis): the constant-maturity Treasury curve used
/// for discounting and Freddie Mac's PMMS survey rates used for the mortgage-rate spread and refinance incentive.
/// With an API key (free, fred.stlouisfed.org/docs/api/api_key.html; option or FRED_API_KEY) the JSON API is used,
/// otherwise the public CSV download.
/// </summary>
public sealed class FredCollector(HttpClient http, string? apiKey = null)
{
    public const string Source = "FRED";

    /// <summary>Treasury constant-maturity yields (percent, bond-equivalent) that make up the discount curve.</summary>
    public static readonly IReadOnlyList<FredSeries> TreasuryCurve =
    [
        new("DGS1MO", "1-month Treasury CMT", 1.0 / 12), new("DGS3MO", "3-month Treasury CMT", 0.25),
        new("DGS6MO", "6-month Treasury CMT", 0.5), new("DGS1", "1-year Treasury CMT", 1), new("DGS2", "2-year Treasury CMT", 2),
        new("DGS3", "3-year Treasury CMT", 3), new("DGS5", "5-year Treasury CMT", 5), new("DGS7", "7-year Treasury CMT", 7),
        new("DGS10", "10-year Treasury CMT", 10), new("DGS20", "20-year Treasury CMT", 20), new("DGS30", "30-year Treasury CMT", 30),
    ];

    /// <summary>Freddie Mac Primary Mortgage Market Survey, weekly (percent).</summary>
    public static readonly IReadOnlyList<FredSeries> MortgageRates =
    [
        new("MORTGAGE30US", "PMMS 30-year fixed rate"), new("MORTGAGE15US", "PMMS 15-year fixed rate"),
    ];

    public static IEnumerable<FredSeries> DefaultSeries => TreasuryCurve.Concat(MortgageRates);

    public static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("qmbs-data-collector", "1.0"));
        return client;
    }

    public async Task<IReadOnlyList<(DateOnly Date, double Value)>> FetchAsync(string seriesId, DateOnly? from = null, CancellationToken ct = default)
    {
        string start = (from ?? new DateOnly(1990, 1, 1)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string id = Uri.EscapeDataString(seriesId);
        string url = apiKey is { Length: > 0 }
            ? $"https://api.stlouisfed.org/fred/series/observations?series_id={id}&observation_start={start}&file_type=json&api_key={Uri.EscapeDataString(apiKey)}"
            : $"https://fred.stlouisfed.org/graph/fredgraph.csv?id={id}&cosd={start}";
        using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"FRED returned {(int)response.StatusCode} {response.ReasonPhrase} for {seriesId}." +
                                           (apiKey is null ? " Try an API key (--api-key or FRED_API_KEY)." : ""), null, response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (apiKey is { Length: > 0 }) return ParseApiJson(stream);
        using var reader = new StreamReader(stream);
        return ParseCsv(reader).TryGetValue(seriesId, out var obs) ? obs
            : throw new InvalidDataException($"FRED CSV for {seriesId} has no '{seriesId}' column.");
    }

    /// <summary>Fetches and stores each series; returns observations stored per series.</summary>
    public async Task<IReadOnlyDictionary<string, int>> CollectAsync(LoanDatabase db, IEnumerable<string> seriesIds, DateOnly? from = null,
        TextWriter? log = null, CancellationToken ct = default)
    {
        var stored = new Dictionary<string, int>();
        foreach (var id in seriesIds)
        {
            var observations = await FetchAsync(id, from, ct).ConfigureAwait(false);
            stored[id] = db.UpsertSeries(id, observations, Source);
            log?.WriteLine($"  {id,-14}{stored[id],8} observations");
        }
        return stored;
    }

    /// <summary>
    /// Parses a FRED-style CSV: a date column ("observation_date" or "DATE") followed by one column per series id.
    /// Missing values ("." or blank) are skipped. Also used to import CSVs downloaded by hand.
    /// </summary>
    public static IReadOnlyDictionary<string, List<(DateOnly Date, double Value)>> ParseCsv(TextReader reader)
    {
        var header = reader.ReadLine()?.Split(',').Select(h => h.Trim().Trim('"')).ToArray()
                     ?? throw new InvalidDataException("Empty CSV.");
        if (header.Length < 2 || !IsDateHeader(header[0]))
            throw new InvalidDataException($"Not a FRED CSV: first column is '{header[0]}', expected observation_date or DATE.");
        var result = header.Skip(1).ToDictionary(h => h, _ => new List<(DateOnly, double)>());
        string? line;
        int lineNo = 1;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNo++;
            if (line.Length == 0) continue;
            var cells = line.Split(',');
            if (!DateOnly.TryParseExact(cells[0].Trim('"'), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw new InvalidDataException($"Line {lineNo}: bad date '{cells[0]}'.");
            for (int c = 1; c < header.Length && c < cells.Length; c++)
                if (double.TryParse(cells[c].Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    result[header[c]].Add((date, v));
        }
        return result;
    }

    public static bool IsDateHeader(string column) =>
        column.Equals("observation_date", StringComparison.OrdinalIgnoreCase) || column.Equals("DATE", StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses the FRED API "series/observations" JSON payload.</summary>
    public static IReadOnlyList<(DateOnly Date, double Value)> ParseApiJson(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<(DateOnly, double)>();
        foreach (var o in doc.RootElement.GetProperty("observations").EnumerateArray())
        {
            if (!double.TryParse(o.GetProperty("value").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
            list.Add((DateOnly.ParseExact(o.GetProperty("date").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture), v));
        }
        return list;
    }
}

using Qmbs.Core.Time;
using Qmbs.Data.Storage;

namespace Qmbs.Data.Sources;

/// <summary>Constant-maturity research proxy. Age counts Monday–Friday, including missing reports.</summary>
public sealed record RollingDtcc(int Lookback = 20, int HalfLife = 5, int MinimumNodes = 15)
{
    public sealed record Day(DateOnly Date, int Age, double Weight, int Available, int Retained, string Status);
    public sealed record Result(SwaptionSurface? Surface, List<Day> Days);

    public void Validate()
    {
        if (Lookback is < 1 or > 60 || HalfLife is < 1 or > 60 || MinimumNodes is < 1 or > 500)
            throw new ArgumentException("Choose 1–60 weekdays for lookback and half-life, and 1–500 minimum nodes.");
    }

    public async Task<Result> BuildAsync(string database, DateOnly asOf, bool download,
        CancellationToken token, Action<Day>? progress = null,
        Func<DateOnly, CancellationToken, Task<SwaptionSurface>>? fetch = null)
    {
        Validate();
        if (asOf.Year < 2 || asOf > DateOnly.FromDateTime(DateTime.UtcNow))
            throw new ArgumentException("Choose a valuation date through today UTC.");
        fetch ??= async (date, ct) => (await DtccSwaptions.DownloadAsync(date, ct)).Surface;
        var quotes = new List<NormalNode>();
        var seen = new HashSet<(double, double)>();
        var days = new List<Day>();
        using var db = LoanDatabase.Open(database, readOnly: !download);
        using var lookup = db.Connection.CreateCommand();
        lookup.CommandText = "SELECT payload FROM swaption_surface WHERE as_of=$date AND source=$source";
        lookup.Parameters.AddWithValue("$source", DtccSwaptions.Source);
        var key = lookup.Parameters.AddWithValue("$date", "");
        for (var date = asOf; days.Count < Lookback; date = date.AddDays(-1))
        {
            token.ThrowIfCancellationRequested();
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            int age = days.Count;
            double weight = Math.Pow(2, -(double)age / HalfLife);
            key.Value = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            SwaptionSurface? daily = null;
            string status = "No saved report";
            bool cached = false;
            if (lookup.ExecuteScalar() is byte[] bytes)
            {
                daily = SwaptionSurface.Parse(bytes);
                cached = true;
                status = "Saved";
            }
            else if (download)
            {
                try
                {
                    daily = await fetch(date, token);
                    status = "Downloaded";
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is InvalidDataException or HttpRequestException or OperationCanceledException)
                {
                    status = ex.Message;
                }
            }
            token.ThrowIfCancellationRequested();
            int before = quotes.Count;
            if (daily != null)
            {
                if (daily.Date != date || daily.Source != DtccSwaptions.Source || daily.Rolling != null
                    || daily.Quotes.Any(q => q.Observed is { } observed && observed != date))
                    throw new InvalidDataException("Unexpected date or source in daily DTCC snapshot.");
                daily.Validate();
                if (!cached) daily.Save(db);
                foreach (var q in daily.Quotes)
                {
                    // Preserve duration at observation. A newer observation supersedes an identical pair.
                    if (seen.Add((Tenor.ToYears(q.Expiry), Tenor.ToYears(q.Tenor))))
                        quotes.Add(q with { Observed = date, Weight = weight });
                }
            }
            var day = new Day(date, age, weight, daily?.Quotes.Count ?? 0, quotes.Count - before, status);
            days.Add(day);
            progress?.Invoke(day);
        }
        if (quotes.Count == 0) return new(null, days);
        if (quotes.Count > 500) throw new InvalidDataException("More than 500 distinct nodes. Shorten the lookback.");
        var source = $"DTCC rolling estimate · {Lookback} weekdays · half-life {HalfLife}";
        return new(new SwaptionSurface(asOf, source, "USD", "ATM_NORMAL_BP", quotes) { Rolling = this }, days);
    }
}

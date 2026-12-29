using System.Globalization;
using System.Text.Json;
using Qmbs.Core.Time;
using Qmbs.Data.Storage;

namespace Qmbs.Data.Sources;

public sealed record NormalNode(string Expiry, string Tenor, double NormalVolBp)
{
    public DateOnly? Observed { get; init; }
    public double Weight { get; init; } = 1;
}

/// <summary>One complete USD ATM normal-volatility snapshot, in basis points.</summary>
public sealed record SwaptionSurface(DateOnly Date, string Source, string Currency, string Convention, List<NormalNode> Quotes)
{
    public RollingDtcc? Rolling { get; init; }
    public const int MaxBytes = 2_000_000;

    public SwaptionSurface Validate()
    {
        if (Date == default || string.IsNullOrWhiteSpace(Source) || Currency != "USD" || Convention != "ATM_NORMAL_BP"
            || Quotes is not { Count: > 0 and <= 500 })
            throw new InvalidDataException("Expected a dated USD ATM_NORMAL_BP snapshot with source and 1–500 quotes.");
        Rolling?.Validate();
        if (Rolling != null && Quotes.Count < Rolling.MinimumNodes)
            throw new InvalidDataException("Rolling panel falls below its minimum distinct node count.");
        var seen = new HashSet<(double, double)>();
        foreach (var q in Quotes)
        {
            if (q == null) throw new InvalidDataException("Empty swaption quote.");
            if (!(q.Weight > 0 && q.Weight <= 1) || q.Observed > Date || (Rolling != null && q.Observed == null))
                throw new InvalidDataException("Invalid observation date or swaption weight.");
            double t = Tenor.ToYears(q.Expiry), l = Tenor.ToYears(q.Tenor);
            if (!(t > 0 && t <= 100 && l >= 1 && l <= 100 && q.NormalVolBp > 0 && q.NormalVolBp <= 10000)
                || !seen.Add((t, l))) throw new InvalidDataException("Invalid or duplicate swaption node.");
        }
        return this;
    }

    public static SwaptionSurface Parse(byte[] bytes) =>
        (JsonSerializer.Deserialize<SwaptionSurface>(bytes, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing surface.")).Validate();

    public static async Task<SwaptionSurface> DownloadAsync(Uri url, CancellationToken token)
    {
        if (url.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("Use an HTTPS feed.");
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { MaxResponseContentBufferSize = MaxBytes, Timeout = TimeSpan.FromSeconds(30) };
        using var response = await client.GetAsync(url, token);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(token);
        return Parse(bytes);
    }

    public void Save(LoanDatabase db)
    {
        Validate();
        using var command = db.Connection.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO swaption_surface(as_of,source,payload) VALUES ($d,$s,$p)";
        command.Parameters.AddWithValue("$d", Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$s", Source);
        command.Parameters.AddWithValue("$p", JsonSerializer.SerializeToUtf8Bytes(this, JsonSerializerOptions.Web));
        command.ExecuteNonQuery();
    }

    // Delete only the reviewed version, even if another user refreshed this date/source.
    public bool Remove(LoanDatabase db)
    {
        using var transaction = db.Connection.BeginTransaction();
        using var command = db.Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT payload FROM swaption_surface WHERE as_of=$d AND source=$s";
        command.Parameters.AddWithValue("$d", Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$s", Source);
        if (command.ExecuteScalar() is not byte[] bytes) return false;
        var stored = Parse(bytes);
        if (stored with { Quotes = Quotes } != this || !stored.Quotes.SequenceEqual(Quotes)) return false;
        command.CommandText = "DELETE FROM swaption_surface WHERE as_of=$d AND source=$s";
        bool removed = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return removed;
    }

    public static List<SwaptionSurface> History(LoanDatabase db, DateOnly? asOf = null)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='swaption_surface'";
        if (Convert.ToInt32(command.ExecuteScalar()) == 0) return [];
        // Apply the cutoff before limiting history, including for old valuation dates.
        command.CommandText = """
            SELECT payload FROM swaption_surface
            WHERE as_of <= $cutoff AND source <> 'CME via Deriscope'
            ORDER BY as_of DESC, source LIMIT 100
            """;
        command.Parameters.AddWithValue("$cutoff", (asOf ?? DateOnly.MaxValue).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var reader = command.ExecuteReader();
        var result = new List<SwaptionSurface>();
        while (reader.Read()) result.Add(Parse((byte[])reader[0]));
        return result;
    }
}

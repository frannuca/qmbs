using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Qmbs.Core.Time;
using Qmbs.Data.Storage;

namespace Qmbs.Data.Sources;

public sealed record NormalNode(string Expiry, string Tenor, double NormalVolBp);

/// <summary>One complete USD ATM normal-volatility snapshot, in basis points.</summary>
public sealed record SwaptionSurface(DateOnly Date, string Source, string Currency, string Convention, List<NormalNode> Quotes)
{
    public const string Archive = "https://blog.deriscope.com/images/easyblog_articles/54/CMESwaptionData.xlsx";
    public const int MaxBytes = 2_000_000;

    public SwaptionSurface Validate()
    {
        if (Date == default || string.IsNullOrWhiteSpace(Source) || Currency != "USD" || Convention != "ATM_NORMAL_BP"
            || Quotes is not { Count: > 0 and <= 500 })
            throw new InvalidDataException("Expected a dated USD ATM_NORMAL_BP snapshot with source and 1–500 quotes.");
        var seen = new HashSet<(double, double)>();
        foreach (var q in Quotes)
        {
            if (q == null) throw new InvalidDataException("Empty swaption quote.");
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
        return url.AbsoluteUri == Archive ? ReadArchive(bytes) : Parse(bytes);
    }

    // Only parse the verified immutable CME workbook. Never execute workbook formulas.
    public static SwaptionSurface ReadArchive(byte[] bytes)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != "ecaa0a4c6356553f1c18ec22b3f2e17bbe058128d281b0b623b38b865ad8ad29")
            throw new InvalidDataException("Historical workbook changed. Verify its layout and units before importing.");
        using var zip = new ZipArchive(new MemoryStream(bytes));
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XDocument Read(string file)
        {
            using var stream = zip.GetEntry("xl/" + file)!.Open();
            return XDocument.Load(stream);
        }
        var strings = Read("sharedStrings.xml").Descendants(ns + "si").Select(e => e.Value).ToArray();
        var quotes = new List<NormalNode>();
        foreach (var row in Read("worksheets/sheet1.xml").Descendants(ns + "row").Skip(2))
        {
            var cells = row.Elements(ns + "c").ToDictionary(c => c.Attribute("r")!.Value[0], c => c.Element(ns + "v")?.Value);
            string Text(char column) => strings[int.Parse(cells[column]!, CultureInfo.InvariantCulture)];
            if (cells['A'] != "43200" || Text('B') != "USD" || cells['E'] != "0") throw new InvalidDataException("Expected USD ATM rows.");
            quotes.Add(new(Text('C'), Text('D'), double.Parse(cells['H']!, CultureInfo.InvariantCulture) * 10000));
        }
        if (quotes.Count != 35) throw new InvalidDataException("Incomplete CME grid.");
        return new SwaptionSurface(new(2018, 4, 10), "CME via Deriscope", "USD", "ATM_NORMAL_BP", quotes).Validate();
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

    public static List<SwaptionSurface> History(LoanDatabase db)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='swaption_surface'";
        if (Convert.ToInt32(command.ExecuteScalar()) == 0) return [];
        command.CommandText = "SELECT payload FROM swaption_surface ORDER BY as_of DESC, source LIMIT 100";
        using var reader = command.ExecuteReader();
        var result = new List<SwaptionSurface>();
        while (reader.Read()) result.Add(Parse((byte[])reader[0]));
        return result;
    }
}

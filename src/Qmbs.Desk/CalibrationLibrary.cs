using Qmbs.MarketData;
using System.Text.Json;
using Qmbs.Data.Storage;
using Qmbs.Data.Sources;
using Qmbs.Models;
using Qmbs.Requests;

namespace Qmbs.Desk;

public enum CalibrationKind { Curve, Swaptions, Rates, Speeds }

public sealed record CalibrationEntry(long Id, CalibrationKind Kind, string Name, DateOnly Date, string Detail);

// Each entry owns only its part of the request. Loading never resolves a moving "latest" reference.
public sealed record CalibrationInput(CurveDto? Curve = null, MortgageRateDto? Mortgage = null,
    CalibrationDto? Quotes = null, RateModelDto? Rates = null, PrepaymentDto? Speeds = null)
{
    // Historical chart data only. Apply never attaches these quotes to the pricing request.
    public CalibrationDto? FitPanel { get; init; }
    public HullWhiteCalibration? SavedFit { get; init; }

    public static long Save(string path, string name, CalibrationKind kind, RequestDto source,
        HullWhiteCalibration? fit = null)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 120) throw new ArgumentException("Enter a name of up to 120 characters.");
        var dto = DealTemplates.Clone(source);
        var model = dto.Market.RateModel;
        var date = dto.ValuationDate;
        CalibrationInput input;
        string detail;
        switch (kind)
        {
            case CalibrationKind.Curve:
                dto.Collateral = new();
                var frozen = RunInputs.Capture(dto, null).Request;
                var curve = RequestMapper.BuildCurve(frozen);
                RequestMapper.BuildMortgageRate(frozen, curve);
                input = new(frozen.Market.Curve, frozen.Market.MortgageRate);
                detail = $"10Y {curve.ZeroRate(10):P3} · mortgage spread {input.Mortgage!.Spread * 10000:F1} bp";
                break;
            case CalibrationKind.Swaptions:
                var panel = model.Calibrate ?? throw new ArgumentException("Choose swaption quotes first.");
                if (panel.QuoteDate > date || panel.Rolling != null && panel.QuoteDate != date)
                    throw new ArgumentException("Check the quote date or rebuild the rolling panel.");
                panel.QuoteDate ??= date;
                date = panel.QuoteDate.Value;
                new SwaptionSurface(date, panel.Source ?? "Request quotes", "USD", "ATM_NORMAL_BP",
                    panel.Swaptions.Select(q => new NormalNode(q.Expiry, q.Tenor, q.NormalVolBp)
                        { Observed = q.Observed, Weight = q.Weight }).ToList()) { Rolling = panel.Rolling }.Validate();
                input = new(Quotes: panel);
                detail = $"{panel.Swaptions.Count} nodes · {panel.Source ?? "request"}";
                break;
            case CalibrationKind.Rates:
                detail = model.Type;
                if (model.Calibrate is { } quotes)
                {
                    if (fit == null) throw new ArgumentException("Fit the current quotes before saving.");
                    if (quotes.QuoteDate > date || quotes.Rolling != null && quotes.QuoteDate != date)
                        throw new ArgumentException("Check quote dates before saving.");
                    model.Kappa = fit.Kappa;
                    model.Sigma = fit.Sigma;
                    model.B = fit.B ?? model.B;
                    model.Eta = fit.Eta ?? model.Eta;
                    model.Rho = fit.Rho ?? model.Rho;
                    detail += $" · {quotes.Swaptions.Count} nodes · RMSE {fit.RmseBp:F3} bp";
                    model.Calibrate = null;
                }
                RequestMapper.BuildRateModel(dto, RequestMapper.BuildCurve(dto));
                input = new(Rates: model) { FitPanel = source.Market.RateModel.Calibrate, SavedFit = fit };
                detail += $" · κ {model.Kappa:G5} · σ {model.Sigma * 10000:F2} bp";
                break;
            case CalibrationKind.Speeds:
                RequestMapper.BuildPrepayment(dto).ToSpec(date.Month % 12);
                input = new(Speeds: dto.Prepayment);
                detail = $"{dto.Prepayment.Type} · {dto.Collateral.Id}";
                break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
        using var db = LoanDatabase.Open(path);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "INSERT INTO named_calibration(kind,name,as_of,detail,payload) VALUES ($kind,$name,$date,$detail,$payload) RETURNING id";
        cmd.Parameters.AddWithValue("$kind", kind.ToString());
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$date", date.ToString("O"));
        cmd.Parameters.AddWithValue("$detail", detail);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(input, RequestDto.JsonOptions));
        return (long)cmd.ExecuteScalar()!;
    }

    public static List<CalibrationEntry> List(string path, CalibrationKind? kind = null)
    {
        using var db = LoanDatabase.Open(path);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT id,kind,name,as_of,detail FROM named_calibration WHERE kind <> 'Collateral' AND ($kind='' OR kind=$kind) ORDER BY id DESC";
        cmd.Parameters.AddWithValue("$kind", kind?.ToString() ?? "");
        using var reader = cmd.ExecuteReader();
        var rows = new List<CalibrationEntry>();
        while (reader.Read()) rows.Add(new(reader.GetInt64(0), Enum.Parse<CalibrationKind>(reader.GetString(1)),
            reader.GetString(2), DateOnly.ParseExact(reader.GetString(3), "O"), reader.GetString(4)));
        return rows;
    }

    public static CalibrationInput Load(string path, CalibrationEntry entry, DateOnly valuation)
    {
        using var db = LoanDatabase.Open(path, readOnly: true);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT payload FROM named_calibration WHERE id=$id AND kind=$kind AND as_of=$date";
        cmd.Parameters.AddWithValue("$id", entry.Id);
        cmd.Parameters.AddWithValue("$kind", entry.Kind.ToString());
        cmd.Parameters.AddWithValue("$date", entry.Date.ToString("O"));
        if (cmd.ExecuteScalar() is not string json ||
            JsonSerializer.Deserialize<CalibrationInput>(json, RequestDto.JsonOptions) is not { } input)
            throw new InvalidDataException("Calibration unavailable. Refresh the list.");
        if (entry.Date > valuation || input.Quotes?.Rolling != null && entry.Date != valuation)
            throw new ArgumentException("Use an input dated on or before valuation. Rolling quotes require the exact valuation date.");
        return input;
    }

    public void Apply(RequestDto dto)
    {
        if (Curve != null) dto.Market.Curve = Curve;
        if (Mortgage != null) dto.Market.MortgageRate = Mortgage;
        if (Speeds != null) dto.Prepayment = Speeds;
        if (Rates != null) dto.Market.RateModel = Rates;
        if (Quotes != null)
        {
            var model = dto.Market.RateModel;
            var coverage = CalibrationPanels.Coverage(Quotes);
            Quotes.Mode = model.Type == "g2pp" && coverage is { SupportsFull: true } ? "all"
                : coverage is { Nodes: >= 2 } ? "kappaSigma" : "sigma";
            model.Calibrate = Quotes;
        }
    }

    public static void Delete(string path, IEnumerable<long> ids)
    {
        using var db = LoanDatabase.Open(path);
        using var tx = db.Connection.BeginTransaction();
        using var cmd = db.Connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM named_calibration WHERE id=$id";
        var key = cmd.Parameters.AddWithValue("$id", 0L);
        foreach (var id in ids.Distinct())
        {
            key.Value = id;
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("The list changed. Refresh and review your selection.");
        }
        tx.Commit();
    }
}

// Source snapshots predate named inputs. Match the reviewed bytes because a refresh can replace a date/source.
public sealed record CalibrationArchive(string Name, string Date, string Key, byte[]? Surface)
{
    public static List<CalibrationArchive> List(string path, bool surfaces)
    {
        using var db = LoanDatabase.Open(path);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = surfaces
            ? "SELECT source,as_of,source,payload FROM swaption_surface ORDER BY as_of DESC,source"
            : "SELECT json_extract(payload,'$.collateral.description'),substr(created_utc,1,10),id,NULL FROM pipeline_snapshot ORDER BY created_utc DESC";
        using var reader = cmd.ExecuteReader();
        var rows = new List<CalibrationArchive>();
        while (reader.Read()) rows.Add(new(reader.IsDBNull(0) ? "Collateral and prepayment" : reader.GetString(0),
            reader.GetString(1), reader.GetString(2), surfaces ? (byte[])reader[3] : null));
        return rows;
    }

    public static void Delete(string path, IEnumerable<CalibrationArchive> rows)
    {
        using var db = LoanDatabase.Open(path);
        using var tx = db.Connection.BeginTransaction();
        foreach (var row in rows)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.Parameters.AddWithValue("$key", row.Key);
            if (row.Surface is { } bytes)
            {
                cmd.CommandText = "DELETE FROM swaption_surface WHERE source=$key AND as_of=$date AND payload=$bytes";
                cmd.Parameters.AddWithValue("$date", row.Date);
                cmd.Parameters.AddWithValue("$bytes", bytes);
            }
            else cmd.CommandText = "DELETE FROM pipeline_snapshot WHERE id=$key";
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("A snapshot changed. Refresh and review your selection.");
        }
        tx.Commit();
    }
}

using System.Globalization;
using System.Text.Json;
using Qmbs.Data.Analytics;
using Qmbs.Data.Storage;
using Qmbs.Models;
using Qmbs.MarketData;
using Qmbs.Pricing;
using Qmbs.Requests;

namespace Qmbs.Desk;

public sealed record MortgageObservation(string Series, DateOnly Date, double Rate);
public sealed record RunSources(IReadOnlyList<TreasuryPoint>? Treasury, MortgageObservation? Mortgage,
    CohortDto? LoanFilter, PoolSnapshot? Pool);

/// <summary>Data dependencies are resolved before pricing. Replay uses this same standalone request.</summary>
public sealed record RunInputs(RequestDto Request, TradeAnalysis? Analysis, RunSources Sources)
{
    public TradeAnalysis? ScenarioDefaults { get; init; }

    public static RunInputs Capture(RequestDto source, TradeAnalysis? analysis, PoolSnapshot? pool = null)
    {
        var dto = DealTemplates.Clone(source);
        if (pool != null && dto.ValuationDate < pool.AsOf)
            throw new ArgumentException("Valuation cannot precede the saved pool month end.");
        IReadOnlyList<TreasuryPoint>? points = null;
        MortgageObservation? observation = null;
        var curve = dto.Market.Curve;
        var mortgage = dto.Market.MortgageRate;
        if (curve.FromDatabase != null || mortgage.SpreadFromDatabase != null)
        {
            using var db = RequestMapper.OpenDatabase(dto);
            var market = new DatabaseMarket(db);
            if (curve.FromDatabase is { } name)
            {
                if (!name.Equals("treasury", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Expected a Treasury curve.");
                points = market.TreasuryPoints(dto.ValuationDate);
                if (points.Count < 4) throw new InvalidDataException("At least four recent Treasury tenors are required.");
                dto.Market.Curve = new CurveDto
                {
                    Interpolation = curve.Interpolation,
                    Quotes = points.Select(p => new QuoteDto
                    {
                        Type = p.TenorYears <= 1 ? "deposit" : "swap",
                        Tenor = p.TenorYears < 1 ? $"{Math.Round(12 * p.TenorYears)}M" : $"{p.TenorYears}Y",
                        Rate = p.Yield, FixedFrequency = 2
                    }).ToList()
                };
            }
            if (mortgage.SpreadFromDatabase is { } series)
            {
                if (!mortgage.Kind.Equals("tenorYield", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("spreadFromDatabase requires kind tenorYield.");
                var m = market.MortgageRate(dto.ValuationDate, series);
                observation = new(series, m.Date, m.Rate);
                mortgage.Spread = m.Rate - RequestMapper.BuildCurve(dto).ZeroRate(mortgage.TenorYears);
                mortgage.SpreadFromDatabase = null;
            }
        }
        var filter = dto.Collateral.FromDatabase;
        if (filter != null) dto.Collateral = PoolSnapshot.ToCollateral(RequestMapper.BuildPool(dto));
        dto.Database = null;
        return new(dto, analysis, new(points, observation, filter, pool));
    }

    public (PricedDeal Deal, TradeResult? Guided) Execute(DeskEngine desk)
    {
        var guided = Analysis?.Run(desk, Request);
        return (guided?.Deal ?? desk.Price(Request), guided);
    }
}

public sealed record RunOutput(ValuationReport Report, HullWhiteCalibration? Calibration,
    double? FairPrice, double? PositionFace, IReadOnlyList<ScenarioRow>? Scenarios, HedgeSummary? Hedge, HorizonRisk? Horizon = null)
{
    public static RunOutput From(PricedDeal deal, TradeResult? result) =>
        new(deal.Report, deal.Calibration, result?.FairPrice, result?.Face, result?.Scenarios, result?.Hedge, result?.Horizon);
}

public sealed record RunSummary(long Id, string CreatedUtc, string Name, string AsOf, string Pool,
    string Model, bool Dynamic, string Mode, bool Completed, double? Price, double? Oas);

public sealed record PricingRun(string Name, RunInputs Inputs, RunOutput? Output = null, long? ParentId = null)
{
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public string Json() => JsonSerializer.Serialize(this, RequestDto.JsonOptions);

    public long Save(string database)
    {
        using var db = LoanDatabase.Open(database);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO pricing_run(created_utc,name,as_of,pool,model,dynamic_wac,mode,completed,price,oas,payload)
            VALUES ($time,$name,$date,$pool,$model,$dynamic,$mode,$done,$price,$oas,$payload) RETURNING id
            """;
        var dto = Inputs.Request;
        var first = Output?.Report.Securities.FirstOrDefault(s => s.Face > 0);
        cmd.Parameters.AddWithValue("$time", CreatedUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$name", Name);
        cmd.Parameters.AddWithValue("$date", dto.ValuationDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$pool", dto.Collateral.Id);
        cmd.Parameters.AddWithValue("$model", dto.Market.RateModel.Type);
        cmd.Parameters.AddWithValue("$dynamic", dto.Collateral.DynamicWac);
        cmd.Parameters.AddWithValue("$mode", Inputs.Analysis?.Question.ToString() ?? "Pricer");
        cmd.Parameters.AddWithValue("$done", Output != null);
        cmd.Parameters.AddWithValue("$price", (object?)(Output?.FairPrice ?? first?.Price) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$oas", (object?)first?.Oas ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$payload", Json());
        return (long)cmd.ExecuteScalar()!;
    }

    public static List<RunSummary> Search(string database, string search, int offset, int limit, bool configurationsOnly = false)
    {
        using var db = LoanDatabase.Open(database);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT id,created_utc,name,as_of,pool,model,dynamic_wac,mode,completed,price,oas FROM pricing_run
            WHERE ($configs = 0 OR completed = 0) AND instr(lower(name || ' ' || pool || ' ' || as_of || ' ' || model || ' ' || mode || ' #' || id),lower($q)) > 0
            ORDER BY id DESC LIMIT $limit OFFSET $offset
            """;
        cmd.Parameters.AddWithValue("$configs", configurationsOnly);
        cmd.Parameters.AddWithValue("$q", search.Trim());
        cmd.Parameters.AddWithValue("$limit", limit);
        cmd.Parameters.AddWithValue("$offset", offset);
        using var r = cmd.ExecuteReader();
        var rows = new List<RunSummary>();
        while (r.Read()) rows.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
            r.GetString(4), r.GetString(5), r.GetBoolean(6), r.GetString(7), r.GetBoolean(8),
            r.IsDBNull(9) ? null : r.GetDouble(9), r.IsDBNull(10) ? null : r.GetDouble(10)));
        return rows;
    }

    public static PricingRun Load(string database, long id)
    {
        using var db = LoanDatabase.Open(database, readOnly: true);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT payload FROM pricing_run WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        if (cmd.ExecuteScalar() is string json && JsonSerializer.Deserialize<PricingRun>(json, RequestDto.JsonOptions) is { } run)
            return run;
        throw new InvalidDataException("Run no longer available. Refresh the list.");
    }

    public static void Delete(string database, long id) => DeleteMany(database, [id]);

    public static void DeleteMany(string database, IEnumerable<long> ids)
    {
        using var db = LoanDatabase.Open(database);
        using var tx = db.Connection.BeginTransaction();
        using var cmd = db.Connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM pricing_run WHERE id=$id";
        var key = cmd.Parameters.AddWithValue("$id", 0L);
        foreach (var id in ids.Distinct())
        {
            key.Value = id;
            if (cmd.ExecuteNonQuery() != 1)
                throw new InvalidDataException("A selected record was already removed. No changes made. Refresh the list.");
        }
        tx.Commit();
    }
}

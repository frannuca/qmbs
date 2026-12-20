using System.Text.Json;
using Qmbs.Instruments;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Pricing;
using Qmbs.Requests;

namespace Qmbs.Desk;

/// <summary>One point of the initial curve: continuously compounded zero rate and 1-month forward.</summary>
public sealed record CurvePoint(double Tenor, double ZeroRate, double ForwardRate);

/// <summary>What the market looks like to the deal at the valuation date.</summary>
/// <param name="MortgageRate">Current primary mortgage rate implied by the model (x = 0 at t = 0).</param>
/// <param name="Incentive">Pool WAC minus <paramref name="MortgageRate"/>: positive means borrowers can refinance lower.</param>
public sealed record MarketSummary(
    string RateModel, double Kappa, double Sigma, double MortgageRate, double MortgageSpread, double Incentive,
    MortgagePool Pool, IReadOnlyList<CurvePoint> Curve);

/// <summary>
/// A valued deal: the request it came from, the domain objects built from it and the base valuation. Every scenario
/// in <see cref="DeskEngine"/> starts from here and holds each security at its base spread (<see cref="Spreads"/>),
/// which is how a trader reads "price change at constant OAS".
/// </summary>
public sealed record PricedDeal(
    RequestDto Dto, ValuationRequest Request, HullWhiteCalibration? Calibration, ValuationReport Report, MarketSummary Market)
{
    /// <summary>Securities with a face amount (the CMO residual is reported but not quoted).</summary>
    public IEnumerable<SecurityValuation> Quoted => Report.Securities.Where(s => s.Face > 0);

    /// <summary>Spread each security is held at in scenarios: its solved OAS, or the request's OAS when no price was given.</summary>
    public IReadOnlyDictionary<string, double> Spreads =>
        Report.Securities.ToDictionary(s => s.Name, s => s.Oas ?? Request.Oas);

    public SecurityValuation Security(string name) =>
        Report.Securities.FirstOrDefault(s => s.Name == name) ?? throw new KeyNotFoundException($"Unknown security '{name}'.");
}

/// <summary>Loading and copying request templates.</summary>
public static class DealTemplates
{
    /// <summary>Deep copy through JSON, so a page can edit a request without touching the one it came from.</summary>
    public static RequestDto Clone(RequestDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var copy = JsonSerializer.Deserialize<RequestDto>(JsonSerializer.Serialize(dto, RequestDto.JsonOptions), RequestDto.JsonOptions)!;
        copy.BaseDirectory = dto.BaseDirectory;
        return copy;
    }

    public static string ToJson(RequestDto dto) => JsonSerializer.Serialize(dto, RequestDto.JsonOptions);

    public static RequestDto FromJson(string json, string baseDirectory = ".")
    {
        var dto = JsonSerializer.Deserialize<RequestDto>(json, RequestDto.JsonOptions)
                  ?? throw new InvalidDataException("Empty request.");
        dto.BaseDirectory = baseDirectory;
        return dto;
    }

    /// <summary>The example requests in <paramref name="directory"/>, by file name without extension.</summary>
    public static IReadOnlyDictionary<string, string> List(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.json").OrderBy(f => f, StringComparer.Ordinal)
                .ToDictionary(f => Path.GetFileNameWithoutExtension(f), f => f)
            : new Dictionary<string, string>();

    /// <summary>Summarizes the market a request implies.</summary>
    public static MarketSummary Summarize(ValuationRequest request)
    {
        var market = request.Market;
        var pool = request.Structure.Collateral;
        var spec = market.RateModel.WithSigma(0).BuildPathSpec(1, 1.0 / 12, market.MortgageRate, Qmbs.Core.DiscountConvention.Continuous);
        double mortgageRate = spec.MortgageIntercept[0];
        var tenors = new[] { 1.0 / 12, 0.25, 0.5, 1, 2, 3, 5, 7, 10, 15, 20, 25, 30 };
        var curve = tenors.Select(t => new CurvePoint(t, market.Curve.ZeroRate(t), market.Curve.ForwardRate(t, t + 1.0 / 12))).ToList();
        return new MarketSummary(market.RateModel.Name, market.RateModel.Kappa, market.RateModel.Sigma, mortgageRate,
            market.MortgageRate.Spread, pool.Wac - mortgageRate, pool, curve);
    }
}

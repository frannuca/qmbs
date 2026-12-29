using System.Text.Json;
using System.Text.Json.Serialization;

namespace Qmbs.Requests;

// JSON request schema. See examples/*.json. All rates are decimals unless the field name says Bp.

public sealed class RequestDto
{
    public DateOnly ValuationDate { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceCollateralVersion { get; set; }
    public MarketDto Market { get; set; } = new();
    public CollateralDto Collateral { get; set; } = new();
    public StructureDto Structure { get; set; } = new();
    public PrepaymentDto Prepayment { get; set; } = new();
    public SimulationDto Simulation { get; set; } = new();
    public RiskDto Risk { get; set; } = new();
    public Dictionary<string, double>? MarketPrices { get; set; }
    public double Oas { get; set; }

    /// <summary>Loan database (see <c>qmbs data</c>) for the fromDatabase sections; relative to the request file.</summary>
    public string? Database { get; set; }

    /// <summary>Directory of the request file, used to resolve <see cref="Database"/>.</summary>
    [JsonIgnore]
    public string BaseDirectory { get; set; } = ".";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false,
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static RequestDto Load(string path)
    {
        using var stream = File.OpenRead(path);
        var dto = JsonSerializer.Deserialize<RequestDto>(stream, JsonOptions)
                  ?? throw new InvalidDataException($"Empty request file '{path}'.");
        dto.BaseDirectory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return dto;
    }
}

public sealed class MarketDto
{
    public CurveDto Curve { get; set; } = new();
    public RateModelDto RateModel { get; set; } = new();
    public MortgageRateDto MortgageRate { get; set; } = new();
}

public sealed class CurveDto
{
    /// <summary>Flat continuously compounded rate (simplest curve).</summary>
    public double? FlatRate { get; set; }

    /// <summary>Continuously compounded zero rates by tenor.</summary>
    public List<TenorRateDto>? ZeroRates { get; set; }

    /// <summary>Deposits and par swaps to bootstrap.</summary>
    public List<QuoteDto>? Quotes { get; set; }

    /// <summary>"treasury": bootstrap the CMT curve stored in the loan database on the valuation date.</summary>
    public string? FromDatabase { get; set; }

    public string Interpolation { get; set; } = "logLinearDiscount";
}

public sealed class TenorRateDto
{
    public string Tenor { get; set; } = "";
    public double Rate { get; set; }
}

public sealed class QuoteDto
{
    public string Type { get; set; } = "swap";
    public string Tenor { get; set; } = "";
    public double Rate { get; set; }
    public int FixedFrequency { get; set; } = 1;
}

public sealed class RateModelDto
{
    public string Type { get; set; } = "hullWhite";
    public double Kappa { get; set; } = 0.03;
    public double Sigma { get; set; } = 0.009;
    public double B { get; set; } = 0.35;
    public double Eta { get; set; } = 0.007;
    public double Rho { get; set; } = -0.5;
    public CalibrationDto? Calibrate { get; set; }
}

public sealed class CalibrationDto
{
    /// <summary>"sigma" (κ fixed) or "kappaSigma".</summary>
    public string Mode { get; set; } = "sigma";
    public string? Source { get; set; }
    public DateOnly? QuoteDate { get; set; }
    public Qmbs.Data.Sources.RollingDtcc? Rolling { get; set; }
    public List<SwaptionDto> Swaptions { get; set; } = [];
}

public sealed class SwaptionDto
{
    public string Expiry { get; set; } = "";
    public string Tenor { get; set; } = "";
    public double NormalVolBp { get; set; }
    public double Weight { get; set; } = 1;
    public DateOnly? Observed { get; set; }
}

public sealed class MortgageRateDto
{
    public string Kind { get; set; } = "tenorYield";
    public double TenorYears { get; set; } = 10;
    public double Spread { get; set; } = 0.017;

    /// <summary>Mortgage-rate series in the loan database (e.g. "MORTGAGE30US"); sets the spread so today's model rate matches it.</summary>
    public string? SpreadFromDatabase { get; set; }
}

public sealed class CollateralDto
{
    public string Id { get; set; } = "POOL";
    public double Balance { get; set; } = 100;
    public double Wac { get; set; }
    public double NetCoupon { get; set; }
    public int Wam { get; set; } = 360;
    public int Wala { get; set; }
    public double? InitialBurnout { get; set; }
    public int PaymentDelayDays { get; set; }

    /// <summary>Project surviving loan cohorts, instead of a fixed representative WAC.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DynamicWac { get; set; }

    /// <summary>Explicit cohort balances, note rates, remaining terms, ages and historical burnout.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LoanCohortDto>? Cohorts { get; set; }

    /// <summary>Aggregate a loan cohort from the loan database instead of the fields above.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CohortDto? FromDatabase { get; set; }
}

public sealed class LoanCohortDto
{
    public double Balance { get; set; }
    public double NoteRate { get; set; }
    public int RemainingTerm { get; set; }
    public int Age { get; set; }
    public double? InitialBurnout { get; set; }
}

public sealed class CohortDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Qmbs.Data.Analytics.BorrowerGrouping? Grouping { get; set; }
    public string? Agency { get; set; }
    public int? Vintage { get; set; }
    public int? VintageFrom { get; set; }
    public int? VintageTo { get; set; }
    public double? RateMin { get; set; }
    public double? RateMax { get; set; }
    public int? Term { get; set; }
    public List<string>? States { get; set; }
    public string? Purpose { get; set; }
    public int? MinCreditScore { get; set; }

    /// <summary>Balance month "yyyy-mm"; default: latest month in the database not after the valuation date.</summary>
    public string? AsOf { get; set; }
    public double? NetCoupon { get; set; }
    public double FeeStrip { get; set; } = 0.0075;
    public int? MaxDelinquencyMonths { get; set; } = 3;
    public int PaymentDelayDays { get; set; } = 24;
}

public sealed class StructureDto
{
    /// <summary>"passThrough", "strips" or "cmo".</summary>
    public string Type { get; set; } = "passThrough";
    public string? Name { get; set; }
    public List<TrancheDto>? Tranches { get; set; }
    public PacBandDto? PacBand { get; set; }

    /// <summary>If set (with pacBand), builds the maximal PAC plus a support tranche automatically.</summary>
    public AutoPacDto? AutoPacSupport { get; set; }
}

public sealed class TrancheDto
{
    public string Name { get; set; } = "";
    public double Balance { get; set; }
    public double Coupon { get; set; }
    public string Type { get; set; } = "sequential";
}

public sealed class PacBandDto
{
    public double LowPsa { get; set; } = 100;
    public double HighPsa { get; set; } = 300;
}

public sealed class AutoPacDto
{
    public double PacCoupon { get; set; }
    public double SupportCoupon { get; set; }
}

public sealed class PrepaymentDto
{
    /// <summary>"refinance", "psa" or "cpr".</summary>
    public string Type { get; set; } = "refinance";
    public double? Speed { get; set; }
    public double? Cpr { get; set; }
    public double? TurnoverCpr { get; set; }
    public double? RefiMaxCpr { get; set; }
    public double? RefiMidpoint { get; set; }
    public double? RefiSlope { get; set; }
    public double? RampMonths { get; set; }
    public int IncentiveLagMonths { get; set; }
    public double? BurnoutBeta { get; set; }

    /// <summary>"flat", "typical", or 12 explicit multipliers via <see cref="SeasonalityValues"/>.</summary>
    public string? Seasonality { get; set; }
    public double[]? SeasonalityValues { get; set; }
}

public sealed class SimulationDto
{
    public int Paths { get; set; } = 4096;
    public ulong Seed { get; set; } = 20261219;
    public bool Antithetic { get; set; } = true;
    public int Threads { get; set; }
    public string Discounting { get; set; } = "continuous";
}

public sealed class RiskDto
{
    public bool Compute { get; set; } = true;
    public double ShiftBp { get; set; } = 25;
    public List<double>? KeyRateTenors { get; set; }
}


using System.Text.Json;
using System.Text.Json.Serialization;
using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Data.Storage;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Requests;

namespace Qmbs.Desk;

/// <summary>Reusable collateral definition. All rates are decimals. No market quote or model belongs to a pool.</summary>
public sealed record PoolDefinition
{
    public string Id { get; set; } = "";
    public string? Cusip { get; set; }
    public string Program { get; set; } = "UMBS";
    public string Agency { get; set; } = "FRE";
    public string Structure { get; set; } = "passThrough";
    public int Term { get; set; } = 360;
    public int? Vintage { get; set; }
    public string Month { get; set; } = "";
    public bool FromLoans { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DynamicWac { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BorrowerGrouping? Grouping { get; set; }
    // Explicit groups only. Database definitions retain their filter and freeze the resulting groups in PoolSnapshot.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LoanCohort[]? Cohorts { get; set; }
    public double? Coupon { get; set; }
    public double FeeStrip { get; set; } = 0.0075;
    public double? MinRate { get; set; }
    public double? MaxRate { get; set; }
    public double? OriginalFace { get; set; }
    public double Factor { get; set; } = 1;
    public double? Wac { get; set; }
    public int Wam { get; set; } = 360;
    public int Wala { get; set; }
    public double? Burnout { get; set; }

    [JsonIgnore] public int Delay => Program switch
    {
        "UMBS" => PaymentDelays.Umbs, "Ginnie I" => PaymentDelays.GinnieI,
        "Ginnie II" => PaymentDelays.GinnieII, _ => throw new ArgumentException("Unknown agency program.")
    };
    [JsonIgnore] public CohortFilter Filter => new()
    {
        Agency = Agency, VintageFrom = Vintage, VintageTo = Vintage, Term = Term, RateMin = MinRate, RateMax = MaxRate
    };

    // Exclude the reporting month and any derived coupon so refreshes keep the same identity.
    public string ResolveId(IEnumerable<string>? existing = null)
    {
        if (!string.IsNullOrWhiteSpace(Id)) return Id.Trim();
        static string Rate(double rate) => (rate * 100).ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture);
        var program = Program switch { "Ginnie I" => "GNMA-I-", "Ginnie II" => "GNMA-II-", _ => "UMBS" };
        var term = Term % 12 == 0 ? (Term / 12).ToString() : $"{Term}M";
        var name = program + term;
        if (Coupon is double coupon) name += "-" + Rate(coupon);
        if (FromLoans) name += "-" + Agency;
        if (Vintage.HasValue) name += "-" + Vintage.Value;
        if (FromLoans && (MinRate.HasValue || MaxRate.HasValue))
            name += "-NOTE-" + (MinRate is double min ? Rate(min) : "MIN") + "-" + (MaxRate is double max ? Rate(max) : "MAX");
        if (DynamicWac) name += "-DYNAMIC";
        if (Structure == "strips") name += "-IO-PO";
        if (existing is null) return name;
        var taken = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = name;
        for (int n = 2; taken.Contains(candidate); n++) candidate = $"{name}-{n}";
        return candidate;
    }

    public PoolSnapshot Preview(LoanDatabase? db)
    {
        string id = ResolveId();
        if (id.Length > 100 || id.Any(char.IsControl)) throw new ArgumentException("Use a pool ID up to 100 characters.");
        if (Structure is not ("passThrough" or "strips")) throw new ArgumentException("Choose pass-through or IO / PO strips.");
        if (Program == "UMBS" ? Agency is not ("FRE" or "FNM") : Agency != "GNM")
            throw new ArgumentException("Choose an agency that matches the program.");
        if (Cohorts is not null && (!DynamicWac || FromLoans))
            throw new ArgumentException("Enter borrower groups only for manual Dynamic WAC pools.");
        if (FromLoans)
        {
            if (db is null) throw new InvalidOperationException("Import agency loan history before building a cohort.");
            if (db.HasPendingImports) throw new InvalidOperationException("Finish pending loan imports before building a pool.");
            if (Vintage is null or < 1900 || Term is < 1 or > 600 || MinRate < 0 || MaxRate < 0 || MinRate > MaxRate || FeeStrip < 0)
                throw new ArgumentException("Enter a vintage and check the term, note-rate range and fee strip.");
        }
        int month = FromLoans && string.IsNullOrWhiteSpace(Month)
            ? CohortPoolBuilder.LatestActivePeriod(db!, Filter) ?? throw NoMatches()
            : YearMonth.Parse(Month);
        var end = YearMonth.FirstDay(month).AddMonths(1).AddDays(-1);
        if (Term is < 1 or > 600 || Vintage is < 1900 || Vintage > end.Year)
            throw new ArgumentException("Check original term and first-payment vintage against the pool month.");
        var definition = this with
        {
            Id = id, Cusip = Cusip?.Trim(), Month = YearMonth.Format(month),
            Grouping = DynamicWac && FromLoans ? Grouping ?? new BorrowerGrouping() : null
        };
        if (DynamicWac && !FromLoans)
        {
            if (Coupon is null) throw new ArgumentException("Enter the investor coupon for the dynamic pool.");
            if (Cohorts is not { Length: > 0 }) throw new ArgumentException("Add at least one borrower group.");
            for (int i = 0; i < Cohorts.Length; i++)
            {
                var row = Cohorts[i] ?? throw new ArgumentException($"Missing borrower group {i + 1}.");
                if (row.RemainingTerm > Term)
                    throw new ArgumentException($"Group {i + 1} has more months remaining than the original term.");
                try { row.Validate(); }
                catch (ArgumentException ex) { throw new ArgumentException($"Group {i + 1} · {ex.Message}", ex); }
            }
            double total = Cohorts.Sum(c => c.Balance);
            double openingWac = Cohorts.Sum(c => c.Balance / total * c.NoteRate);
            if (!(Coupon.Value >= 0 && Coupon.Value <= openingWac))
                throw new ArgumentException($"Enter an investor coupon between zero and the opening WAC of {openingWac:P3}.");
            var pool = MortgagePool.FromCohorts(id, Coupon.Value, Delay, Cohorts);
            // A manual group balance is already current face.
            definition = definition with { OriginalFace = pool.Balance, Factor = 1, Wac = pool.Wac,
                Wam = pool.Wam, Wala = pool.Wala, Burnout = pool.InitialBurnout };
            return new(definition, end, pool, null);
        }
        if (!FromLoans)
        {
            if (OriginalFace is not > 0 || Factor is not (> 0 and <= 1) || Wac is null || Coupon is null || Wam > Term)
                throw new ArgumentException("Enter original face, factor (0 to 1), WAC, coupon and WAM no longer than the original term.");
            var pool = new MortgagePool(definition.Id, OriginalFace.Value * Factor, Wac.Value, Coupon.Value, Wam, Wala, Delay)
                { InitialBurnout = Burnout };
            pool.Validate();
            return new(definition, end, pool, null);
        }

        var options = new PoolOptions(month, month, Coupon, FeeStrip, PaymentDelayDays: Delay, Id: definition.Id)
            { BurnoutThrough = end, DynamicWac = DynamicWac,
              Grouping = definition.Grouping, InitialBurnoutOverride = DynamicWac ? Burnout : null };
        var database = db!;
        CohortPool cohort;
        try { cohort = CohortPoolBuilder.Build(database, Filter, options); }
        catch (InvalidDataException ex) when (ex.Message.StartsWith("Missing MORTGAGE30US", StringComparison.Ordinal))
        {
            cohort = CohortPoolBuilder.Build(database, Filter, options with { BurnoutThrough = null });
        }
        return new(definition, end, cohort.Pool, cohort.Loans);
    }

    private InvalidDataException NoMatches() => new(
        $"No active loans in any available month for '{Filter.Describe()}'. Check the vintage, original term and note rates, or import more performance history.");
}

public sealed record PoolSnapshot(PoolDefinition Definition, DateOnly AsOf, MortgagePool Pool, long? Loans,
    int Revision = 0, DateTimeOffset Saved = default)
{
    public static List<PoolSnapshot> List(LoanDatabase db) => db.PoolRevisions()
        .Select(json => JsonSerializer.Deserialize<PoolSnapshot>(json, RequestDto.JsonOptions)
            ?? throw new InvalidDataException("Invalid pool snapshot.")).ToList();

    public PoolSnapshot Save(LoanDatabase db, int previous)
    {
        var next = this with { Saved = DateTimeOffset.UtcNow };
        int revision = db.AppendPoolRevision(Pool.Id, previous,
            number => JsonSerializer.Serialize(next with { Revision = number }, RequestDto.JsonOptions));
        return next with { Revision = revision };
    }

    public void Apply(RequestDto dto, DateOnly valuation)
    {
        if (valuation < AsOf) throw new ArgumentException("Valuation cannot precede the pool month end.");
        dto.ValuationDate = valuation;
        dto.Collateral = ToCollateral(Pool);
        dto.Structure = new() { Type = Definition.Structure };
        dto.MarketPrices = null;
        dto.SourceCollateralVersion = null;
    }

    public static CollateralDto ToCollateral(MortgagePool pool) => new()
    {
        Id = pool.Id, Balance = pool.Balance, Wac = pool.Wac, NetCoupon = pool.NetCoupon,
        Wam = pool.Wam, Wala = pool.Wala, PaymentDelayDays = pool.PaymentDelayDays, InitialBurnout = pool.InitialBurnout,
        DynamicWac = pool.Cohorts is { Count: > 0 },
        Cohorts = pool.Cohorts?.Select(c => new LoanCohortDto
        {
            Balance = c.Balance, NoteRate = c.NoteRate, RemainingTerm = c.RemainingTerm,
            Age = c.Age, InitialBurnout = c.InitialBurnout
        }).ToList()
    };
}

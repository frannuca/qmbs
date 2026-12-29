using Qmbs.Core;
using Qmbs.Core.Time;
using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Data.Storage;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Requests;

/// <summary>Turns the JSON request into domain objects, with validation and clear error messages.</summary>
public static class RequestMapper
{
    private static bool Choice(string? input, string field, string first, string second)
    {
        if (string.Equals(input, first, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(input, second, StringComparison.OrdinalIgnoreCase)) return false;
        throw new InvalidDataException($"{field}: expected {first} or {second}, got '{input}'.");
    }

    public static IDiscountCurve BuildCurve(RequestDto dto)
    {
        var c = dto.Market.Curve;
        var interp = Choice(c.Interpolation, "market.curve.interpolation", "linearZeroRate", "logLinearDiscount")
            ? CurveInterpolation.LinearZeroRate : CurveInterpolation.LogLinearDiscount;
        if (c.FromDatabase is { } source)
        {
            if (!source.Equals("treasury", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"market.curve.fromDatabase '{source}' is not supported; use \"treasury\".");
            using var db = OpenDatabase(dto);
            return new DatabaseMarket(db).TreasuryCurve(dto.ValuationDate, interp);
        }
        if (c.FlatRate is double flat) return ZeroCurve.Flat(dto.ValuationDate, flat);
        if (c.ZeroRates is { Count: > 0 } zr)
        {
            var ordered = zr.Select(z => (T: Tenor.ToYears(z.Tenor), z.Rate)).OrderBy(z => z.T).ToList();
            return ZeroCurve.FromZeroRates(dto.ValuationDate, ordered.Select(z => z.T).ToList(), ordered.Select(z => z.Rate).ToList(), interp);
        }
        if (c.Quotes is { Count: > 0 } quotes)
        {
            var rq = quotes.Select(q => new RateQuote(
                Choice(q.Type, "market.curve.quotes.type", "deposit", "swap") ? RateInstrumentKind.Deposit : RateInstrumentKind.Swap,
                Tenor.ToYears(q.Tenor), q.Rate, q.FixedFrequency));
            return CurveBootstrapper.Bootstrap(dto.ValuationDate, rq, interp);
        }
        throw new InvalidDataException("market.curve needs flatRate, zeroRates or quotes.");
    }

    public static (IShortRateModel Model, HullWhiteCalibration? Calibration) BuildRateModel(RequestDto dto, IDiscountCurve curve)
    {
        var m = dto.Market.RateModel;
        if (m.Calibrate is { Swaptions.Count: 0 })
            throw new InvalidDataException("Calibration needs a nonempty swaption panel.");
        if (m.Calibrate?.QuoteDate is DateOnly date && date > dto.ValuationDate)
            throw new InvalidDataException("Swaption quotes cannot be later than the valuation date.");
        if (m.Calibrate is { } calibration)
        {
            if (calibration.Swaptions.Any(q => q.Observed > dto.ValuationDate))
                throw new InvalidDataException("A swaption observation is later than valuation.");
            if (calibration.Rolling is { } rolling)
            {
                rolling.Validate();
                if (calibration.QuoteDate != dto.ValuationDate)
                    throw new InvalidDataException("Rebuild the DTCC lookback for the new valuation date.");
                if (calibration.Swaptions.Count < rolling.MinimumNodes || calibration.Swaptions.Any(q => q.Observed == null))
                    throw new InvalidDataException("Incomplete rolling DTCC panel.");
            }
        }
        switch (m.Type.ToLowerInvariant())
        {
            case "vasicektoy":
                return (new VasicekToyModel(curve, m.Kappa, m.Sigma), null);
            case "g2pp":
                var g2 = new G2Model(curve, m.Kappa, m.Sigma, m.B, m.Eta, m.Rho);
                if (m.Calibrate is not { Swaptions.Count: > 0 } panel) return (g2, null);
                var nodes = CalibrationPanels.Quotes(panel);
                var fitted = G2Calibration.Fit(g2, nodes, panel.Mode);
                return (new G2Model(curve, fitted.Kappa, fitted.Sigma, fitted.B!.Value, fitted.Eta!.Value, fitted.Rho!.Value), fitted);
            case "hullwhite":
                if (m.Calibrate is { Swaptions.Count: > 0 } cal)
                {
                    if (cal.Mode.ToLowerInvariant() is not ("sigma" or "kappasigma"))
                        throw new InvalidDataException("Hull–White 1F calibration requires sigma or kappaSigma.");
                    var quotes = CalibrationPanels.Quotes(cal);
                    var result = cal.Mode.Equals("kappaSigma", StringComparison.OrdinalIgnoreCase)
                        ? HullWhiteCalibrator.CalibrateKappaSigma(curve, quotes, m.Kappa, m.Sigma)
                        : HullWhiteCalibrator.CalibrateSigma(curve, m.Kappa, quotes);
                    return (new HullWhiteModel(curve, result.Kappa, result.Sigma), result);
                }
                return (new HullWhiteModel(curve, m.Kappa, m.Sigma), null);
            default:
                throw new InvalidDataException($"Unknown rateModel.type '{m.Type}'. Use hullWhite, g2pp or vasicekToy.");
        }
    }

    public static MortgageRateModel BuildMortgageRate(RequestDto dto, IDiscountCurve curve)
    {
        var m = dto.Market.MortgageRate;
        var kind = Choice(m.Kind, "market.mortgageRate.kind", "shortRateProxy", "tenorYield") ? MortgageRateKind.ShortRateProxy : MortgageRateKind.TenorYield;
        double spread = m.Spread;
        if (m.SpreadFromDatabase is { } series)
        {
            if (kind != MortgageRateKind.TenorYield) throw new InvalidDataException("spreadFromDatabase requires kind tenorYield.");
            using var db = OpenDatabase(dto);
            spread = new DatabaseMarket(db).MortgageSpread(curve, dto.ValuationDate, m.TenorYears, series);
        }
        return new MortgageRateModel(kind, m.TenorYears, spread);
    }

    public static MortgagePool BuildPool(RequestDto dto)
    {
        if (dto.Collateral.FromDatabase is not null && dto.Collateral.DynamicWac && dto.Collateral.Cohorts is not null)
            throw new InvalidDataException("Dynamic WAC requires either explicit cohorts or fromDatabase, not both.");
        return dto.Collateral.FromDatabase is not null ? BuildCohortPool(dto).Pool : BuildExplicitPool(dto);
    }

    /// <summary>Aggregates collateral.fromDatabase into a pool (see <see cref="CohortPoolBuilder"/>).</summary>
    public static CohortPool BuildCohortPool(RequestDto dto)
    {
        var c = dto.Collateral.FromDatabase ?? throw new InvalidDataException("collateral.fromDatabase is not set.");
        var filter = new CohortFilter
        {
            Agency = c.Agency, VintageFrom = c.VintageFrom ?? c.Vintage, VintageTo = c.VintageTo ?? c.Vintage,
            RateMin = c.RateMin, RateMax = c.RateMax, Term = c.Term, States = c.States, Purpose = c.Purpose,
            MinCreditScore = c.MinCreditScore,
        };
        var options = new PoolOptions(
            AsOf: c.AsOf is null ? null : YearMonth.Parse(c.AsOf), NotAfter: YearMonth.Of(dto.ValuationDate),
            NetCoupon: c.NetCoupon, FeeStrip: c.FeeStrip, MaxDelinquencyMonths: c.MaxDelinquencyMonths,
            PaymentDelayDays: c.PaymentDelayDays, Id: dto.Collateral.Id == new CollateralDto().Id ? null : dto.Collateral.Id);
        using var db = OpenDatabase(dto);
        var initial = dto.Collateral.InitialBurnout;
        if (initial is null && BuildPrepayment(dto) is RefinanceModel { BurnoutBeta: > 0, RefiMaxCpr: > 0 })
            options = options with { BurnoutThrough = dto.ValuationDate };
        if (dto.Collateral.DynamicWac && dto.Collateral.Cohorts is not null)
            throw new InvalidDataException("Dynamic WAC accepts either explicit cohorts or fromDatabase, not both.");
        if (dto.Collateral.DynamicWac)
            options = options with { DynamicWac = true, Grouping = c.Grouping, InitialBurnoutOverride = initial };
        var cohort = CohortPoolBuilder.Build(db, filter, options);
        if (initial is null || dto.Collateral.DynamicWac) return cohort;
        return cohort with { Pool = cohort.Pool with { InitialBurnout = Guard.NonNegative(initial.Value) } };
    }

    public static LoanDatabase OpenDatabase(RequestDto dto)
    {
        string path = dto.Database ?? Environment.GetEnvironmentVariable("QMBS_DB")
            ?? throw new InvalidDataException("The request uses fromDatabase but sets no \"database\" path (or QMBS_DB).");
        return LoanDatabase.Open(Path.IsPathRooted(path) ? path : Path.Combine(dto.BaseDirectory, path), readOnly: true);
    }

    private static MortgagePool BuildExplicitPool(RequestDto dto)
    {
        var c = dto.Collateral;
        if (c.DynamicWac)
        {
            if (c.Cohorts is not { Count: > 0 })
                throw new InvalidDataException("Dynamic WAC requires collateral.cohorts or collateral.fromDatabase; a pool WAC alone cannot identify borrower selection.");
            return MortgagePool.FromCohorts(c.Id, c.NetCoupon, c.PaymentDelayDays,
                c.Cohorts.Select(x => x is null ? throw new InvalidDataException("Null cohort entry.") : new LoanCohort(x.Balance, x.NoteRate, x.RemainingTerm, x.Age, x.InitialBurnout)).ToArray());
        }
        var pool = new MortgagePool(c.Id, c.Balance, c.Wac, c.NetCoupon, c.Wam, c.Wala, c.PaymentDelayDays) { InitialBurnout = c.InitialBurnout };
        pool.Validate();
        return pool;
    }

    public static ICashflowStructure BuildStructure(RequestDto dto, MortgagePool pool)
    {
        var s = dto.Structure;
        switch (s.Type.ToLowerInvariant())
        {
            case "passthrough":
                return new PassThrough(pool);
            case "strips":
                return new StrippedMbs(pool);
            case "cmo":
                var band = s.PacBand is null ? null : new PacBand(s.PacBand.LowPsa, s.PacBand.HighPsa);
                string name = s.Name ?? $"{pool.Id} CMO";
                if (s.AutoPacSupport is { } auto)
                {
                    if (band is null) throw new InvalidDataException("autoPacSupport requires pacBand.");
                    return CmoDeal.StructurePacSupport(name, pool, band, auto.PacCoupon, auto.SupportCoupon);
                }
                if (s.Tranches is not { Count: > 0 }) throw new InvalidDataException("A cmo structure needs tranches or autoPacSupport.");
                var tranches = s.Tranches.Select(t => new TrancheDefinition(t.Name, t.Balance, t.Coupon,
                    Enum.Parse<TrancheType>(t.Type, ignoreCase: true))).ToList();
                return new CmoDeal(name, pool, tranches, band);
            default:
                throw new InvalidDataException($"Unknown structure.type '{s.Type}'. Use passThrough, strips or cmo.");
        }
    }

    public static IPrepaymentModel BuildPrepayment(RequestDto dto)
    {
        var p = dto.Prepayment;
        switch (p.Type.ToLowerInvariant())
        {
            case "psa":
                return new PsaModel(p.Speed ?? 100);
            case "cpr":
                return new ConstantCprModel(p.Cpr ?? throw new InvalidDataException("prepayment.cpr is required for type cpr."));
            case "refinance":
                if (p.IncentiveLagMonths != 0)
                    throw new InvalidDataException("Pricing requires contemporaneous incentive. Refit with zero lag.");
                var d = new RefinanceModel();
                return d with
                {
                    TurnoverCpr = p.TurnoverCpr ?? d.TurnoverCpr,
                    RefiMaxCpr = p.RefiMaxCpr ?? d.RefiMaxCpr,
                    RefiMidpoint = p.RefiMidpoint ?? d.RefiMidpoint,
                    RefiSlope = p.RefiSlope ?? d.RefiSlope,
                    RampMonths = p.RampMonths ?? d.RampMonths,
                    BurnoutBeta = p.BurnoutBeta ?? d.BurnoutBeta,
                    Seasonality = p.SeasonalityValues
                        ?? (Choice(p.Seasonality ?? "flat", "prepayment.seasonality", "typical", "flat") ? RefinanceModel.TypicalSeasonality : d.Seasonality),
                };
            default:
                throw new InvalidDataException($"Unknown prepayment.type '{p.Type}'. Use refinance, psa or cpr.");
        }
    }

    public static PricingSettings BuildSettings(RequestDto dto, int? pathsOverride = null)
    {
        var s = dto.Simulation;
        var discounting = Choice(s.Discounting, "simulation.discounting", "simple", "continuous") ? DiscountConvention.Simple : DiscountConvention.Continuous;
        var settings = new PricingSettings(
            new SimulationSpec(pathsOverride ?? s.Paths, s.Seed, s.Antithetic, s.Threads),
            discounting, dto.Risk.ShiftBp, dto.Risk.Compute, dto.Risk.KeyRateTenors);
        settings.Validate();
        return settings;
    }

    public static (ValuationRequest Request, HullWhiteCalibration? Calibration) Build(RequestDto dto, int? pathsOverride = null)
    {
        var curve = BuildCurve(dto);
        var (model, calibration) = BuildRateModel(dto, curve);
        var market = new MarketEnvironment(dto.ValuationDate, model, BuildMortgageRate(dto, curve));
        var pool = BuildPool(dto);
        var request = new ValuationRequest(BuildStructure(dto, pool), BuildPrepayment(dto), market,
            BuildSettings(dto, pathsOverride), dto.MarketPrices, dto.Oas);
        return (request, calibration);
    }
}

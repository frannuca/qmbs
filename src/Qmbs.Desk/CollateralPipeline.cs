using System.Globalization;
using System.Text.Json;
using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Data.Storage;
using Qmbs.Instruments;
using Qmbs.Prepayment;
using Qmbs.Requests;

namespace Qmbs.Desk;

/// <summary>Immutable combined collateral and calibration version. WAL is conditional on a flat observed mortgage rate.</summary>
public sealed record CollateralVersion(
    string Id, string CreatedUtc, int FormatVersion, CohortFilter Filter, int? From, CohortPool Collateral,
    CellOptions CellOptions, CalibrationOptions CalibrationOptions, PrepaymentCalibration Calibration,
    double MortgageRate, double WalYears, double ObservedSmm, double ObservedCpr,
    IReadOnlyList<PrepaymentCell> Cells, IReadOnlyDictionary<int,double> MortgageRateHistory, long DatabaseLoans, long DatabaseLoanMonths, string ImportManifest);

public static class CollateralPipeline
{
    public static CollateralVersion Run(LoanDatabase db, CohortFilter filter, int asOf, int? from,
        RefinanceModel start, CalibrationOptions options, CellOptions cellsOptions, TextWriter log, CancellationToken ct = default)
    {
        if (db.HasPendingImports)
            throw new InvalidOperationException("Interrupted imports exist. Re-import the original files before calibration.");
        if (cellsOptions.IncentiveLagMonths != 0)
            throw new ArgumentException("Saved pricing versions require zero incentive lag.");
        if (from > asOf) throw new ArgumentException("Training starts after the collateral month.");
        long dataVersion = db.DataVersion;
        var cutoff = new DateOnly(YearMonth.Year(asOf), YearMonth.Month(asOf), 1).AddMonths(1).AddDays(-1);
        log.WriteLine("Preparing collateral and calibration cells");
        var poolOptions = new PoolOptions(AsOf: asOf, NotAfter: asOf, PaymentDelayDays: Agencies.PaymentDelayDays(filter.Agency));
        var collateral = CohortPoolBuilder.Build(db, filter, poolOptions);
        var cells = PrepaymentCells.Compute(db, filter, from, asOf, cellsOptions, ct);
        ct.ThrowIfCancellationRequested();
        log.WriteLine($"Calibrating {cells.Count:N0} cells");
        var calibration = PrepaymentCalibrator.Calibrate(cells, start, options, ct);
        if (!calibration.Converged)
            throw new InvalidOperationException("Fit did not converge; narrow the fitted parameters or widen history.");
        if (calibration.Model.BurnoutBeta > 0)
            collateral = CohortPoolBuilder.Build(db, filter, poolOptions with { BurnoutThrough = cutoff });
        var pmms = db.MonthlyAverages(cellsOptions.MortgageRateSeries, cutoff);
        if (!pmms.TryGetValue(asOf, out var rate))
            throw new InvalidDataException("Missing mortgage rate for the collateral month.");
        rate /= 100;
        log.WriteLine("Projecting collateral WAL and saving version");
        var model = calibration.Model;
        var spec = model.ToSpec(YearMonth.Month(asOf) % 12);
        var rows = StaticCashflowProjector.Project(collateral.Pool, spec, Enumerable.Repeat(rate, collateral.Pool.Wam).ToArray());
        double smm = Math.Clamp(cells.Sum(c => c.Unscheduled) / cells.Sum(c => c.Exposure), 0, 1);
        var coverage = db.Summary();
        var version = new CollateralVersion(Guid.NewGuid().ToString("N"), DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            1, filter, from, collateral, cellsOptions, options, calibration, rate, StaticCashflowProjector.WeightedAverageLife(rows),
            smm, PrepaymentMath.SmmToCpr(smm), cells, pmms, coverage.Loans, coverage.LoanMonths, db.ImportManifest());
        ct.ThrowIfCancellationRequested();
        if (db.DataVersion != dataVersion || db.HasPendingImports)
            throw new InvalidOperationException("The database changed during preparation. Run again against stable inputs.");
        db.SavePipelineSnapshot(version.Id, version.CreatedUtc, JsonSerializer.Serialize(version, RequestDto.JsonOptions));
        return version;
    }

    public static IReadOnlyList<CollateralVersion> List(LoanDatabase db) =>
        db.PipelineSnapshots().Select(s => JsonSerializer.Deserialize<CollateralVersion>(s, RequestDto.JsonOptions)
            ?? throw new InvalidDataException("Invalid saved pipeline version.")).ToList();

    /// <summary>Copies exact values into a portable pricing request; never resolves a moving latest-version reference.</summary>
    public static void Apply(RequestDto dto, CollateralVersion version, bool modelOnly = false)
    {
        if (version.FormatVersion != 1 || !version.Calibration.Converged || version.Calibration.IncentiveLagMonths != 0)
            throw new InvalidDataException("This saved model cannot be used in pricing.");
        int asOf = version.Collateral.AsOf;
        var end = new DateOnly(YearMonth.Year(asOf), YearMonth.Month(asOf), 1).AddMonths(1).AddDays(-1);
        if (dto.ValuationDate < end)
            throw new InvalidOperationException("Valuation date precedes the saved collateral month end.");
        var p = version.Collateral.Pool;
        var m = version.Calibration.Model;
        dto.Prepayment = new PrepaymentDto { Type = "refinance", TurnoverCpr = m.TurnoverCpr, RefiMaxCpr = m.RefiMaxCpr,
            RefiMidpoint = m.RefiMidpoint, RefiSlope = m.RefiSlope, RampMonths = m.RampMonths, BurnoutBeta = m.BurnoutBeta,
            SeasonalityValues = (double[])m.Seasonality.Clone() };
        if (modelOnly) return;
        dto.Collateral = new CollateralDto { Id = p.Id, Balance = p.Balance, Wac = p.Wac, NetCoupon = p.NetCoupon,
            Wam = p.Wam, Wala = p.Wala, InitialBurnout = p.InitialBurnout, PaymentDelayDays = p.PaymentDelayDays };
        dto.Structure = new StructureDto { Type = "passThrough" };
        dto.MarketPrices = null;
        dto.SourceCollateralVersion = version.Id;
    }
}

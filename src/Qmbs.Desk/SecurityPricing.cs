using Qmbs.Data.Storage;
using Qmbs.Requests;
using Qmbs.Instruments;

namespace Qmbs.Desk;

public static class SecurityPricing
{
    public static void Apply(RequestDto dto, StoredSecurity version, double? originalPositionFace = null, CollateralVersion? calibration = null)
    {
        var s = version.Disclosure;
        SecurityDisclosures.Validate(s);
        if (dto.ValuationDate < s.KnownDate)
            throw new InvalidOperationException("Disclosure was not known at the valuation date.");
        if (dto.ValuationDate.Year * 100 + dto.ValuationDate.Month != s.FactorMonth)
            throw new InvalidOperationException("Select a disclosure for the valuation month; no silent stale factor.");
        if (s.SecurityType != "UMBS")
            throw new InvalidOperationException("Supers are stored for look-through; price the underlying UMBS separately.");
        if (calibration is not null)
        {
            var c = calibration.Calibration;
            int month = calibration.Collateral.AsOf;
            var end = new DateOnly(month / 100, month % 100, 1).AddMonths(1).AddDays(-1);
            if (calibration.FormatVersion != 1 || !c.Converged || c.IncentiveLagMonths != 0 ||
                c.Model.BurnoutBeta != 0 || calibration.Filter.Agency != s.Agency || dto.ValuationDate < end)
                throw new InvalidOperationException("Select a converged same-agency zero-burnout model with history ending before valuation.");
        }
        else if (dto.SourceCollateralVersion is not null ||
            (dto.Prepayment.Type.Equals("refinance", StringComparison.OrdinalIgnoreCase) &&
             (dto.Prepayment.BurnoutBeta is null || dto.Prepayment.BurnoutBeta > 0)))
            throw new InvalidOperationException("Choose a compatible saved model or an explicit zero-burnout/CPR/PSA assumption.");
        if (originalPositionFace is double face && (!double.IsFinite(face) || face <= 0 || face > (double)s.OriginalUpb))
            throw new ArgumentException("Original position face must be positive and no larger than the security original balance.");
        dto.Collateral = new CollateralDto { Id = s.Cusip, Balance = originalPositionFace is double f ? f * (double)s.Factor : (double)s.CurrentUpb,
            Wac = s.Wac, NetCoupon = s.Coupon, Wam = s.Wam, Wala = s.Wala, PaymentDelayDays = PaymentDelays.Umbs };
        dto.Structure = new StructureDto { Type = "passThrough" };
        dto.MarketPrices = null;
        if (calibration is not null)
        {
            var m = calibration.Calibration.Model;
            dto.Prepayment = new PrepaymentDto { Type = "refinance", TurnoverCpr = m.TurnoverCpr,
                RefiMaxCpr = m.RefiMaxCpr, RefiMidpoint = m.RefiMidpoint, RefiSlope = m.RefiSlope,
                RampMonths = m.RampMonths, BurnoutBeta = 0, SeasonalityValues = (double[])m.Seasonality.Clone() };
        }
        dto.SourceCollateralVersion = calibration?.Id;
        dto.SourceSecurityVersion = version.Id;
    }
}

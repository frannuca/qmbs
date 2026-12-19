using Qmbs.Core;

namespace Qmbs.Prepayment;

/// <summary>Prepayment speed conventions (Sec. 4.2–4.3).</summary>
public static class PrepaymentMath
{
    /// <summary>SMM = 1 − (1 − CPR)^{1/12} (Prop. 4.3).</summary>
    public static double CprToSmm(double cpr) => 1.0 - Math.Pow(1.0 - Guard.InRange(cpr, 0, 1), 1.0 / 12.0);

    /// <summary>CPR = 1 − (1 − SMM)^{12}.</summary>
    public static double SmmToCpr(double smm) => 1.0 - Math.Pow(1.0 - Guard.InRange(smm, 0, 1), 12.0);

    /// <summary>CPR under the PSA benchmark: (psa/100) · 6% · min(age/30, 1).</summary>
    public static double PsaCpr(int ageMonths, double psaPercent)
        => Math.Min(psaPercent / 100.0 * 0.06 * Math.Min(Guard.NonNegative(ageMonths) / 30.0, 1.0), 1.0);
}

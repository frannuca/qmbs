using Qmbs.Core;
using Qmbs.Kernels;

namespace Qmbs.Prepayment;

/// <summary>Constant CPR at every age and in every state.</summary>
public sealed record ConstantCprModel(double Cpr) : IPrepaymentModel
{
    public string Name => $"CPR {Cpr:P1}";
    public bool IsRateDependent => false;

    public PrepaymentSpec ToSpec(int startCalendarMonth)
        => new(Guard.InRange(Cpr, 0, 1), 0, 0, 0, 0, 0, PrepaymentSpec.FlatSeasonality(), startCalendarMonth);
}

/// <summary>PSA benchmark at a percentage speed (100 = 100% PSA). A convention, not a forecast (Sec. 4.3).</summary>
public sealed record PsaModel(double Speed) : IPrepaymentModel
{
    public string Name => $"{Speed:0.#}% PSA";
    public bool IsRateDependent => false;

    public PrepaymentSpec ToSpec(int startCalendarMonth)
        => new(Math.Min(0.06 * Guard.NonNegative(Speed) / 100.0, 1.0), 0, 0, 0, 30, 0, PrepaymentSpec.FlatSeasonality(), startCalendarMonth);
}

/// <summary>
/// Structural refinancing model (Sec. 4.4): seasoning ramp × (turnover with seasonality + S-curve refinancing
/// with burnout). Defaults reproduce the worked example of Sec. 12.
/// </summary>
public sealed record RefinanceModel : IPrepaymentModel
{
    /// <summary>Base turnover CPR (housing turnover, curtailment, buyouts).</summary>
    public double TurnoverCpr { get; init; } = 0.06;

    /// <summary>Maximum additional CPR from refinancing (S-curve plateau).</summary>
    public double RefiMaxCpr { get; init; } = 0.35;

    /// <summary>Incentive (WAC − market mortgage rate) at which refinancing reaches half its maximum.</summary>
    public double RefiMidpoint { get; init; } = 0.0075;

    /// <summary>S-curve steepness per unit of incentive (200 ⇒ ~1% incentive moves through most of the curve).</summary>
    public double RefiSlope { get; init; } = 200.0;

    /// <summary>Seasoning ramp length in months (PSA uses 30).</summary>
    public double RampMonths { get; init; } = 30.0;

    /// <summary>Burnout decay per unit of accumulated in-the-money exposure (rate × years). 0 disables burnout.</summary>
    public double BurnoutBeta { get; init; }

    /// <summary>Monthly turnover multipliers, January first.</summary>
    public double[] Seasonality { get; init; } = PrepaymentSpec.FlatSeasonality();

    /// <summary>Typical agency turnover seasonality: slow winters, fast summers (mean 1).</summary>
    public static double[] TypicalSeasonality => [0.80, 0.80, 0.92, 1.00, 1.08, 1.18, 1.20, 1.18, 1.06, 0.98, 0.92, 0.88];

    public string Name => "Refinance S-curve";
    public bool IsRateDependent => RefiMaxCpr > 0;

    public PrepaymentSpec ToSpec(int startCalendarMonth)
    {
        var spec = new PrepaymentSpec(TurnoverCpr, RefiMaxCpr, RefiMidpoint, RefiSlope, RampMonths, BurnoutBeta,
            (double[])Seasonality.Clone(), startCalendarMonth);
        spec.Validate();
        return spec;
    }

    /// <summary>CPR for a given incentive at full seasoning, without burnout or seasonality (for plotting the S-curve).</summary>
    public double CprAtIncentive(double incentive)
        => Math.Min(TurnoverCpr + RefiMaxCpr / (1.0 + Math.Exp(-RefiSlope * (incentive - RefiMidpoint))), 0.9999);
}

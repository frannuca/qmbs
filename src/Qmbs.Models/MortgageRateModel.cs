using Qmbs.Core;

namespace Qmbs.Models;

public enum MortgageRateKind
{
    /// <summary>R_mkt = model zero yield of tenor <see cref="MortgageRateModel.TenorYears"/> + spread (production).</summary>
    TenorYield,

    /// <summary>R_mkt = short rate + spread (the crude proxy of the theory notes, Sec. 7.3).</summary>
    ShortRateProxy,
}

/// <summary>Maps the simulated rate state to the primary market mortgage rate that drives refinancing.</summary>
public sealed record MortgageRateModel(MortgageRateKind Kind = MortgageRateKind.TenorYield, double TenorYears = 10.0, double Spread = 0.017)
{
    public void Validate()
    {
        if (Kind == MortgageRateKind.TenorYield) Guard.Positive(TenorYears);
        Guard.Finite(Spread);
    }
}

using Qmbs.Kernels;

namespace Qmbs.Instruments;

/// <summary>Pass-through: investors own a pro-rata share of all pool cash flows (Sec. 3.3).</summary>
public sealed class PassThrough(MortgagePool collateral) : ICashflowStructure
{
    public string Name => Collateral.Id;
    public MortgagePool Collateral { get; } = collateral;

    public IReadOnlyList<TrancheCashflows> Allocate(PathSet paths)
        => [new TrancheCashflows(Name, Collateral.Balance, paths.Interest, paths.TotalPrincipal())];
}

/// <summary>Interest-only and principal-only strips of a pass-through (Sec. 10). IO is quoted per 100 of notional.</summary>
public sealed class StrippedMbs(MortgagePool collateral) : ICashflowStructure
{
    public string Name => $"{Collateral.Id} IO/PO";
    public MortgagePool Collateral { get; } = collateral;

    public IReadOnlyList<TrancheCashflows> Allocate(PathSet paths)
    {
        var zeros = new double[paths.Interest.Length];
        return
        [
            new TrancheCashflows("IO", Collateral.Balance, paths.Interest, zeros),
            new TrancheCashflows("PO", Collateral.Balance, zeros, paths.TotalPrincipal()),
        ];
    }
}

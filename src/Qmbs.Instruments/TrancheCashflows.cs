namespace Qmbs.Instruments;

/// <summary>Path-wise cash flows of one security, row-major [path, step] aligned with a <see cref="Kernels.PathSet"/>.</summary>
/// <param name="Name">Security name.</param>
/// <param name="Face">Face/notional used to quote prices per 100 (0 for a residual, priced in currency).</param>
public sealed record TrancheCashflows(string Name, double Face, double[] Interest, double[] Principal)
{
    public double[] Total()
    {
        var t = new double[Interest.Length];
        for (int k = 0; k < t.Length; k++) t[k] = Interest[k] + Principal[k];
        return t;
    }
}

/// <summary>Splits collateral cash flows into securities.</summary>
public interface ICashflowStructure
{
    string Name { get; }
    MortgagePool Collateral { get; }
    IReadOnlyList<TrancheCashflows> Allocate(Kernels.PathSet collateral);
}

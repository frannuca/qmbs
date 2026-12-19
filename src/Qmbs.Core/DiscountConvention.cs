namespace Qmbs.Core;

/// <summary>How a per-period short rate r is turned into a one-period discount factor.</summary>
public enum DiscountConvention
{
    /// <summary>exp(-r dt). Consistent with the Hull–White curve fit (exact in expectation).</summary>
    Continuous = 0,

    /// <summary>1 / (1 + r dt). The convention used in the theory notes (Eq. 2).</summary>
    Simple = 1,
}

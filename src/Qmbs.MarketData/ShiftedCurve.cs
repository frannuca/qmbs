namespace Qmbs.MarketData;

/// <summary>
/// A base curve with an additive shift to its zero rates: P'(t) = P(t)·exp(−shift(t)·t).
/// Used for parallel and key-rate risk.
/// </summary>
public sealed class ShiftedCurve : IDiscountCurve
{
    private readonly IDiscountCurve _base;
    private readonly Func<double, double> _zeroShift;

    public ShiftedCurve(IDiscountCurve baseCurve, Func<double, double> zeroShift)
    {
        _base = baseCurve ?? throw new ArgumentNullException(nameof(baseCurve));
        _zeroShift = zeroShift ?? throw new ArgumentNullException(nameof(zeroShift));
    }

    public DateOnly ReferenceDate => _base.ReferenceDate;

    public double DiscountFactor(double t) => t <= 0 ? 1.0 : _base.DiscountFactor(t) * Math.Exp(-_zeroShift(t) * t);

    public static ShiftedCurve Parallel(IDiscountCurve baseCurve, double shift) => new(baseCurve, _ => shift);

    /// <summary>
    /// Triangular key-rate bump: full size at <paramref name="keys"/>[index], linearly decaying to zero at the
    /// neighbouring keys, flat beyond the first and last key.
    /// </summary>
    public static ShiftedCurve KeyRate(IDiscountCurve baseCurve, IReadOnlyList<double> keys, int index, double shift)
    {
        if (index < 0 || index >= keys.Count) throw new ArgumentOutOfRangeException(nameof(index));
        double k = keys[index];
        double left = index > 0 ? keys[index - 1] : double.NegativeInfinity;
        double right = index < keys.Count - 1 ? keys[index + 1] : double.PositiveInfinity;
        return new ShiftedCurve(baseCurve, t =>
        {
            if (t <= k) return double.IsNegativeInfinity(left) ? shift : t <= left ? 0 : shift * (t - left) / (k - left);
            return double.IsPositiveInfinity(right) ? shift : t >= right ? 0 : shift * (right - t) / (right - k);
        });
    }
}

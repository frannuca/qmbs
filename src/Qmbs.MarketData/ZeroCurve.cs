using Qmbs.Core;

namespace Qmbs.MarketData;

public enum CurveInterpolation
{
    /// <summary>Linear in ln P(0,t): piecewise-flat instantaneous forwards. Robust, keeps P positive.</summary>
    LogLinearDiscount,

    /// <summary>Linear in the continuously compounded zero rate.</summary>
    LinearZeroRate,
}

/// <summary>
/// Pillar-based discount curve. An implicit pillar (0, P=1) anchors the short end; beyond the last pillar
/// the last forward rate is held flat.
/// </summary>
public sealed class ZeroCurve : IDiscountCurve
{
    private readonly double[] _times;
    private readonly double[] _logDf;
    private readonly CurveInterpolation _interpolation;

    public DateOnly ReferenceDate { get; }
    public IReadOnlyList<double> Times => _times;
    public CurveInterpolation Interpolation => _interpolation;

    private ZeroCurve(DateOnly referenceDate, double[] times, double[] logDf, CurveInterpolation interpolation)
    {
        ReferenceDate = referenceDate;
        _times = times;
        _logDf = logDf;
        _interpolation = interpolation;
    }

    public static ZeroCurve FromZeroRates(DateOnly referenceDate, IReadOnlyList<double> times, IReadOnlyList<double> zeroRates,
        CurveInterpolation interpolation = CurveInterpolation.LogLinearDiscount)
    {
        Validate(times, zeroRates.Count);
        var t = new double[times.Count + 1];
        var l = new double[times.Count + 1];
        for (int i = 0; i < times.Count; i++)
        {
            t[i + 1] = times[i];
            l[i + 1] = -Guard.Finite(zeroRates[i]) * times[i];
        }
        return new ZeroCurve(referenceDate, t, l, interpolation);
    }

    public static ZeroCurve FromDiscountFactors(DateOnly referenceDate, IReadOnlyList<double> times, IReadOnlyList<double> discountFactors,
        CurveInterpolation interpolation = CurveInterpolation.LogLinearDiscount)
    {
        Validate(times, discountFactors.Count);
        var t = new double[times.Count + 1];
        var l = new double[times.Count + 1];
        for (int i = 0; i < times.Count; i++)
        {
            t[i + 1] = times[i];
            l[i + 1] = Math.Log(Guard.Positive(discountFactors[i]));
        }
        return new ZeroCurve(referenceDate, t, l, interpolation);
    }

    /// <summary>A flat continuously compounded curve.</summary>
    public static ZeroCurve Flat(DateOnly referenceDate, double rate) => FromZeroRates(referenceDate, [50.0], [rate]);

    private static void Validate(IReadOnlyList<double> times, int valueCount)
    {
        ArgumentNullException.ThrowIfNull(times);
        if (times.Count == 0) throw new ArgumentException("At least one pillar is required.");
        if (times.Count != valueCount) throw new ArgumentException("Times and values must have the same length.");
        double prev = 0;
        foreach (double t in times)
        {
            if (!(t > prev) || !double.IsFinite(t)) throw new ArgumentException("Pillar times must be positive and strictly increasing.");
            prev = t;
        }
    }

    public double DiscountFactor(double t)
    {
        if (t <= 0) return 1.0;
        int n = _times.Length;
        if (t >= _times[n - 1])
        {
            // Flat extrapolation of the last forward.
            double fwd = (_logDf[n - 2] - _logDf[n - 1]) / (_times[n - 1] - _times[n - 2]);
            return Math.Exp(_logDf[n - 1] - fwd * (t - _times[n - 1]));
        }
        int hi = Array.BinarySearch(_times, t);
        if (hi >= 0) return Math.Exp(_logDf[hi]);
        hi = ~hi;
        int lo = hi - 1;
        double w = (t - _times[lo]) / (_times[hi] - _times[lo]);
        if (_interpolation == CurveInterpolation.LogLinearDiscount || lo == 0)
            return Math.Exp(_logDf[lo] + w * (_logDf[hi] - _logDf[lo]));
        double zlo = -_logDf[lo] / _times[lo], zhi = -_logDf[hi] / _times[hi];
        return Math.Exp(-(zlo + w * (zhi - zlo)) * t);
    }
}

namespace Qmbs.Core.Numerics;

/// <summary>Standard normal distribution functions.</summary>
public static class NormalDistribution
{
    private const double InvSqrt2Pi = 0.39894228040143267794;

    public static double Pdf(double x) => InvSqrt2Pi * Math.Exp(-0.5 * x * x);

    /// <summary>Φ(x), computed from <see cref="Erfc"/>.</summary>
    public static double Cdf(double x) => 0.5 * Erfc(-x / Math.Sqrt(2.0));

    /// <summary>Complementary error function using W. J. Cody's rational approximations (double precision).</summary>
    public static double Erfc(double x)
    {
        if (double.IsNaN(x)) return double.NaN;
        double ax = Math.Abs(x);
        double result;
        if (ax < 0.5)
        {
            // erf(x) = x * P(x^2)/Q(x^2)
            double z = x * x;
            double p = ((((1.85777706184603153e-1 * z + 3.16112374387056560e0) * z + 1.13864154151050156e2) * z
                         + 3.77485237685302021e2) * z + 3.20937758913846947e3);
            double q = ((((z + 2.36012909523441209e1) * z + 2.44024637934444173e2) * z
                         + 1.28261652607737228e3) * z + 2.84423683343917062e3);
            return 1.0 - x * p / q;
        }
        if (ax < 4.0)
        {
            double p = ((((((((2.15311535474403846e-8 * ax + 5.64188496988670089e-1) * ax + 8.88314979438837594e0) * ax + 6.61191906371416295e1) * ax
                            + 2.98635138197400131e2) * ax + 8.81952221241769090e2) * ax + 1.71204761263407058e3) * ax
                            + 2.05107837782607147e3) * ax + 1.23033935479799725e3);
            double q = (((((((ax + 1.57449261107098347e1) * ax + 1.17693950891312499e2) * ax + 5.37181101862009858e2) * ax
                            + 1.62138957456669019e3) * ax + 3.29079923573345963e3) * ax + 4.36261909014324716e3) * ax
                            + 3.43936767414372164e3) * ax + 1.23033935480374942e3;
            result = Math.Exp(-ax * ax) * p / q;
        }
        else
        {
            double z = 1.0 / (ax * ax);
            double p = ((((1.63153871373020978e-2 * z + 3.05326634961232344e-1) * z + 3.60344899949804439e-1) * z
                         + 1.25781726111229246e-1) * z + 1.60837851487422766e-2) * z + 6.58749161529837803e-4;
            double q = ((((z + 2.56852019228982242e0) * z + 1.87295284992346725e0) * z + 5.27905102951428412e-1) * z
                         + 6.05183413124413191e-2) * z + 2.33520497626869185e-3;
            result = Math.Exp(-ax * ax) / ax * (0.56418958354775628695 - z * p / q);
        }
        return x < 0 ? 2.0 - result : result;
    }

    /// <summary>
    /// Inverse of Φ, Wichura's algorithm AS 241 (PPND16), relative accuracy ~1e-16.
    /// The native kernel implements the identical algorithm so simulated paths agree across runtimes.
    /// </summary>
    public static double InverseCdf(double p)
    {
        if (!(p > 0.0 && p < 1.0))
        {
            if (p == 0.0) return double.NegativeInfinity;
            if (p == 1.0) return double.PositiveInfinity;
            return double.NaN;
        }
        double q = p - 0.5;
        if (Math.Abs(q) <= 0.425)
        {
            double r = 0.180625 - q * q;
            return q * (((((((2509.0809287301226727 * r + 33430.575583588128105) * r + 67265.770927008700853) * r
                        + 45921.953931549871457) * r + 13731.693765509461125) * r + 1971.5909503065514427) * r
                        + 133.14166789178437745) * r + 3.387132872796366608)
                   / (((((((5226.495278852545925 * r + 28729.085735721942674) * r + 39307.89580009271061) * r
                        + 21213.794301586595867) * r + 5394.1960214247511077) * r + 687.1870074920579083) * r
                        + 42.313330701600911252) * r + 1.0);
        }
        double rr = q < 0 ? p : 1.0 - p;
        rr = Math.Sqrt(-Math.Log(rr));
        double val;
        if (rr <= 5.0)
        {
            rr -= 1.6;
            val = (((((((7.7454501427834140764e-4 * rr + 0.0227238449892691845833) * rr + 0.24178072517745061177) * rr
                    + 1.27045825245236838258) * rr + 3.64784832476320460504) * rr + 5.7694972214606914055) * rr
                    + 4.6303378461565452959) * rr + 1.42343711074968357734)
                / (((((((1.05075007164441684324e-9 * rr + 5.475938084995344946e-4) * rr + 0.0151986665636164571966) * rr
                    + 0.14810397642748007459) * rr + 0.68976733498510000455) * rr + 1.6763848301838038494) * rr
                    + 2.05319162663775882187) * rr + 1.0);
        }
        else
        {
            rr -= 5.0;
            val = (((((((2.01033439929228813265e-7 * rr + 2.71155556874348757815e-5) * rr + 0.0012426609473880784386) * rr
                    + 0.026532189526576123093) * rr + 0.29656057182850489123) * rr + 1.7848265399172913358) * rr
                    + 5.4637849111641143699) * rr + 6.6579046435011037772)
                / (((((((2.04426310338993978564e-15 * rr + 1.4215117583164458887e-7) * rr + 1.8463183175100546818e-5) * rr
                    + 7.868691311456132591e-4) * rr + 0.0148753612908506148525) * rr + 0.13692988092273580531) * rr
                    + 0.59983220655588793769) * rr + 1.0);
        }
        return q < 0 ? -val : val;
    }
}

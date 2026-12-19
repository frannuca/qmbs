namespace Qmbs.Solvers;

/// <summary>Brent's one-dimensional minimizer (golden section + parabolic interpolation) on [lower, upper].</summary>
public static class BrentMinimizer
{
    private const double Golden = 0.3819660112501051;

    public static MinimizationResult Minimize(Func<double, double> f, double lower, double upper, double tolerance = 1e-10, int maxIterations = 200)
    {
        ArgumentNullException.ThrowIfNull(f);
        double a = lower, b = upper;
        double x = a + Golden * (b - a), w = x, v = x;
        double fx = f(x), fw = fx, fv = fx;
        double d = 0, e = 0;
        for (int iter = 1; iter <= maxIterations; iter++)
        {
            double xm = 0.5 * (a + b);
            double tol1 = tolerance * Math.Abs(x) + 1e-12, tol2 = 2 * tol1;
            if (Math.Abs(x - xm) <= tol2 - 0.5 * (b - a))
                return new MinimizationResult([x], fx, iter, true);
            if (Math.Abs(e) > tol1)
            {
                double r = (x - w) * (fx - fv);
                double q = (x - v) * (fx - fw);
                double p = (x - v) * q - (x - w) * r;
                q = 2 * (q - r);
                if (q > 0) p = -p; else q = -q;
                double etemp = e;
                e = d;
                if (Math.Abs(p) >= Math.Abs(0.5 * q * etemp) || p <= q * (a - x) || p >= q * (b - x))
                {
                    e = x >= xm ? a - x : b - x;
                    d = Golden * e;
                }
                else
                {
                    d = p / q;
                    double u0 = x + d;
                    if (u0 - a < tol2 || b - u0 < tol2) d = xm - x >= 0 ? tol1 : -tol1;
                }
            }
            else
            {
                e = x >= xm ? a - x : b - x;
                d = Golden * e;
            }
            double u = Math.Abs(d) >= tol1 ? x + d : x + (d >= 0 ? tol1 : -tol1);
            double fu = f(u);
            if (fu <= fx)
            {
                if (u >= x) a = x; else b = x;
                v = w; fv = fw; w = x; fw = fx; x = u; fx = fu;
            }
            else
            {
                if (u < x) a = u; else b = u;
                if (fu <= fw || w == x) { v = w; fv = fw; w = u; fw = fu; }
                else if (fu <= fv || v == x || v == w) { v = u; fv = fu; }
            }
        }
        return new MinimizationResult([x], fx, maxIterations, false);
    }
}

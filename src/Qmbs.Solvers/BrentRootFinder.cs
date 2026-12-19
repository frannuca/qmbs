using Qmbs.Core;

namespace Qmbs.Solvers;

/// <summary>
/// Brent's method: inverse quadratic interpolation / secant steps safeguarded by bisection.
/// Guaranteed to converge for a continuous function with a sign change in the bracket.
/// </summary>
public sealed class BrentRootFinder : IRootFinder
{
    private const double MachineEpsilon = 2.220446049250313e-16;

    public static BrentRootFinder Instance { get; } = new();

    public RootResult Solve(Func<double, double> f, double lower, double upper, SolverOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(f);
        options ??= SolverOptions.Default;
        double a = lower, b = upper;
        double fa = f(a), fb = f(b);
        int evals = 2;
        if (fa == 0) return new RootResult(a, fa, evals, true);
        if (fb == 0) return new RootResult(b, fb, evals, true);
        if (Math.Sign(fa) == Math.Sign(fb))
            throw new QmbsException($"Root is not bracketed: f({a})={fa}, f({b})={fb}.");

        double c = a, fc = fa, d = b - a, e = d;
        while (evals < options.MaxIterations)
        {
            if (Math.Sign(fb) == Math.Sign(fc))
            {
                c = a; fc = fa; d = b - a; e = d;
            }
            if (Math.Abs(fc) < Math.Abs(fb))
            {
                a = b; b = c; c = a;
                fa = fb; fb = fc; fc = fa;
            }
            double tol = 2.0 * MachineEpsilon * Math.Abs(b) + 0.5 * options.AbsoluteTolerance;
            double m = 0.5 * (c - b);
            if (Math.Abs(m) <= tol || Math.Abs(fb) <= options.FunctionTolerance)
                return new RootResult(b, fb, evals, true);

            if (Math.Abs(e) >= tol && Math.Abs(fa) > Math.Abs(fb))
            {
                double s = fb / fa, p, q;
                if (a == c)
                {
                    p = 2.0 * m * s;
                    q = 1.0 - s;
                }
                else
                {
                    double qq = fa / fc, r = fb / fc;
                    p = s * (2.0 * m * qq * (qq - r) - (b - a) * (r - 1.0));
                    q = (qq - 1.0) * (r - 1.0) * (s - 1.0);
                }
                if (p > 0) q = -q; else p = -p;
                if (2.0 * p < Math.Min(3.0 * m * q - Math.Abs(tol * q), Math.Abs(e * q)))
                {
                    e = d;
                    d = p / q;
                }
                else
                {
                    d = m; e = m;
                }
            }
            else
            {
                d = m; e = m;
            }
            a = b; fa = fb;
            b += Math.Abs(d) > tol ? d : (m > 0 ? tol : -tol);
            fb = f(b);
            evals++;
        }
        return new RootResult(b, fb, evals, false);
    }
}

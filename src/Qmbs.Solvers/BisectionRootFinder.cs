using Qmbs.Core;

namespace Qmbs.Solvers;

/// <summary>Plain bisection. Slow but unconditionally robust; used as a reference and fallback.</summary>
public sealed class BisectionRootFinder : IRootFinder
{
    public static BisectionRootFinder Instance { get; } = new();

    public RootResult Solve(Func<double, double> f, double lower, double upper, SolverOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(f);
        options ??= SolverOptions.Default;
        double a = lower, b = upper, fa = f(a), fb = f(b);
        int evals = 2;
        if (fa == 0) return new RootResult(a, fa, evals, true);
        if (fb == 0) return new RootResult(b, fb, evals, true);
        if (Math.Sign(fa) == Math.Sign(fb))
            throw new QmbsException($"Root is not bracketed: f({a})={fa}, f({b})={fb}.");
        while (evals < options.MaxIterations)
        {
            double m = 0.5 * (a + b), fm = f(m);
            evals++;
            if (Math.Abs(fm) <= options.FunctionTolerance || 0.5 * Math.Abs(b - a) <= options.AbsoluteTolerance)
                return new RootResult(m, fm, evals, true);
            if (Math.Sign(fm) == Math.Sign(fa)) { a = m; fa = fm; } else { b = m; fb = fm; }
        }
        double x = 0.5 * (a + b);
        return new RootResult(x, f(x), evals + 1, false);
    }
}

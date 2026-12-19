using Qmbs.Core;

namespace Qmbs.Solvers;

/// <summary>
/// Newton–Raphson safeguarded by a bracket: any step that leaves the bracket (or fails to shrink it fast enough)
/// is replaced by a bisection step. Requires the derivative.
/// </summary>
public sealed class NewtonRootFinder
{
    public static NewtonRootFinder Instance { get; } = new();

    /// <param name="f">Function and its derivative evaluated together: returns (f(x), f'(x)).</param>
    public RootResult Solve(Func<double, (double Value, double Derivative)> f, double lower, double upper, double initialGuess, SolverOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(f);
        options ??= SolverOptions.Default;
        double lo = lower, hi = upper;
        var (flo, _) = f(lo);
        var (fhi, _) = f(hi);
        int evals = 2;
        if (flo == 0) return new RootResult(lo, 0, evals, true);
        if (fhi == 0) return new RootResult(hi, 0, evals, true);
        if (Math.Sign(flo) == Math.Sign(fhi))
            throw new QmbsException($"Root is not bracketed: f({lo})={flo}, f({hi})={fhi}.");
        if (flo > 0) (lo, hi) = (hi, lo); // orient so f(lo) < 0 < f(hi)

        double x = initialGuess;
        if (!(x > Math.Min(lo, hi) && x < Math.Max(lo, hi))) x = 0.5 * (lo + hi);
        double dxOld = Math.Abs(hi - lo), dx = dxOld;
        var (fx, dfx) = f(x);
        evals++;
        while (evals < options.MaxIterations)
        {
            if (Math.Abs(fx) <= options.FunctionTolerance) return new RootResult(x, fx, evals, true);
            bool newtonOutOfRange = ((x - hi) * dfx - fx) * ((x - lo) * dfx - fx) > 0;
            bool newtonTooSlow = Math.Abs(2.0 * fx) > Math.Abs(dxOld * dfx);
            dxOld = dx;
            if (newtonOutOfRange || newtonTooSlow || dfx == 0)
            {
                dx = 0.5 * (hi - lo);
                x = lo + dx;
            }
            else
            {
                dx = fx / dfx;
                x -= dx;
            }
            if (Math.Abs(dx) <= options.AbsoluteTolerance)
            {
                (fx, _) = f(x);
                return new RootResult(x, fx, evals + 1, true);
            }
            (fx, dfx) = f(x);
            evals++;
            if (fx < 0) lo = x; else hi = x;
        }
        return new RootResult(x, fx, evals, false);
    }
}

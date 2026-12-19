namespace Qmbs.Solvers;

/// <summary>Finds a root of a scalar function inside a bracket [lower, upper] with f(lower)·f(upper) ≤ 0.</summary>
public interface IRootFinder
{
    RootResult Solve(Func<double, double> f, double lower, double upper, SolverOptions? options = null);
}

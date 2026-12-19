namespace Qmbs.Solvers;

/// <summary>Outcome of a one-dimensional root search.</summary>
/// <param name="Root">Best estimate of x with f(x) = 0.</param>
/// <param name="FunctionValue">f(Root).</param>
/// <param name="Iterations">Number of function evaluations used.</param>
/// <param name="Converged">True if the tolerance was met.</param>
public readonly record struct RootResult(double Root, double FunctionValue, int Iterations, bool Converged);

/// <summary>Outcome of a minimization.</summary>
public readonly record struct MinimizationResult(double[] Arguments, double Value, int Iterations, bool Converged);

/// <summary>Common solver settings.</summary>
/// <param name="AbsoluteTolerance">Stop when the bracket (or step) is narrower than this.</param>
/// <param name="FunctionTolerance">Stop when |f(x)| is below this.</param>
/// <param name="MaxIterations">Hard cap on function evaluations.</param>
public sealed record SolverOptions(double AbsoluteTolerance = 1e-12, double FunctionTolerance = 1e-14, int MaxIterations = 200)
{
    public static SolverOptions Default { get; } = new();
}

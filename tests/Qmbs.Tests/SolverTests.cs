using Qmbs.Core;
using Qmbs.Solvers;

namespace Qmbs.Tests;

public class SolverTests
{
    private static double F(double x) => x * x * x - 2 * x - 5; // root ≈ 2.0945514815423265

    private const double Root = 2.0945514815423265;

    [Fact]
    public void Brent_finds_root() => Assert.Equal(Root, BrentRootFinder.Instance.Solve(F, 2, 3).Root, 1e-12);

    [Fact]
    public void Bisection_finds_root() => Assert.Equal(Root, BisectionRootFinder.Instance.Solve(F, 2, 3).Root, 1e-11);

    [Fact]
    public void Newton_finds_root()
    {
        var r = NewtonRootFinder.Instance.Solve(x => (F(x), 3 * x * x - 2), 0, 3, 0.1);
        Assert.True(r.Converged);
        Assert.Equal(Root, r.Root, 1e-12);
    }

    [Fact]
    public void Brent_is_faster_than_bisection()
        => Assert.True(BrentRootFinder.Instance.Solve(F, 2, 3).Iterations < BisectionRootFinder.Instance.Solve(F, 2, 3).Iterations);

    [Fact]
    public void Unbracketed_root_throws() => Assert.Throws<QmbsException>(() => BrentRootFinder.Instance.Solve(F, 3, 4));

    [Fact]
    public void Bracketing_expands_to_sign_change()
    {
        var (lo, hi) = Bracketing.Expand(x => x - 10, 0, 1);
        Assert.True(lo <= 10 && hi >= 10);
    }

    [Fact]
    public void BrentMinimizer_finds_minimum()
        => Assert.Equal(1.3, BrentMinimizer.Minimize(x => (x - 1.3) * (x - 1.3) + 2, -5, 5).Arguments[0], 1e-6);

    [Fact]
    public void NelderMead_minimizes_rosenbrock()
    {
        var r = NelderMead.Minimize(p => 100 * Math.Pow(p[1] - p[0] * p[0], 2) + Math.Pow(1 - p[0], 2), [-1.2, 1], [0.5, 0.5], 1e-14, 10000);
        Assert.Equal(1.0, r.Arguments[0], 1e-4);
        Assert.Equal(1.0, r.Arguments[1], 1e-4);
    }
}

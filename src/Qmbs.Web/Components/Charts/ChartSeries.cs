namespace Qmbs.Web.Components.Charts;

public enum SeriesKind { Line, Band, Bars }

/// <summary>
/// One series of a <see cref="Chart"/>. A band fills between <see cref="Y"/> (lower) and <see cref="Y2"/> (upper).
/// <see cref="Color"/> is any CSS color, typically a palette variable such as <c>var(--s1)</c>.
/// </summary>
public sealed record ChartSeries(string Name, double[] X, double[] Y, string Color, SeriesKind Kind = SeriesKind.Line)
{
    public double[]? Y2 { get; init; }
    public bool Dashed { get; init; }
    public bool Markers { get; init; }
    public double MarkerRadius { get; init; } = 3.2;
    public IReadOnlyList<string>? PointTitles { get; init; }
    public double Width { get; init; } = 2;
    public bool ShowInLegend { get; init; } = true;
}

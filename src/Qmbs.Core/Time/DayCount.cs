namespace Qmbs.Core.Time;

public enum DayCountConvention
{
    Actual365Fixed,
    Actual360,
    Thirty360,
}

public static class DayCount
{
    public static double YearFraction(DateOnly start, DateOnly end, DayCountConvention convention = DayCountConvention.Actual365Fixed)
    {
        switch (convention)
        {
            case DayCountConvention.Actual365Fixed:
                return (end.DayNumber - start.DayNumber) / 365.0;
            case DayCountConvention.Actual360:
                return (end.DayNumber - start.DayNumber) / 360.0;
            case DayCountConvention.Thirty360:
                int d1 = Math.Min(start.Day, 30);
                int d2 = end.Day == 31 && d1 == 30 ? 30 : end.Day;
                return ((end.Year - start.Year) * 360 + (end.Month - start.Month) * 30 + (d2 - d1)) / 360.0;
            default:
                throw new ArgumentOutOfRangeException(nameof(convention));
        }
    }
}

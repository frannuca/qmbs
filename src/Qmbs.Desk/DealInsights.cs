namespace Qmbs.Desk;

public enum InsightLevel { Info, Watch, Warning }

/// <summary>A one-line reading of the numbers, of the kind a trader writes next to a run.</summary>
public sealed record Insight(InsightLevel Level, string Title, string Text);

/// <summary>Rule-based commentary on a valued deal. Thresholds are conventional desk rules of thumb, not model output.</summary>
public static class DealInsights
{
    public static IReadOnlyList<Insight> Build(PricedDeal deal)
    {
        var list = new List<Insight>();
        var m = deal.Market;
        double incBp = m.Incentive * 1e4;
        if (incBp > 50)
            list.Add(new(InsightLevel.Watch, "In the money",
                $"WAC is {incBp:F0}bp above the current mortgage rate ({m.MortgageRate * 100:F2}%). Refinancing drives speeds; a premium pass-through loses when speeds rise."));
        else if (incBp < -50)
            list.Add(new(InsightLevel.Info, "Out of the money",
                $"WAC is {-incBp:F0}bp below the current mortgage rate. Speeds are mostly turnover; the risk is extension if rates rise further."));
        else
            list.Add(new(InsightLevel.Watch, "At the money",
                $"Incentive {incBp:+0;-0}bp: the pool sits on the steep part of the S-curve, where negative convexity is strongest."));

        foreach (var s in deal.Quoted)
        {
            string who = deal.Report.Securities.Count(x => x.Face > 0) > 1 ? $"{s.Name}: " : "";
            if (s.EffectiveConvexity is double cvx && cvx < -1)
                list.Add(new(InsightLevel.Watch, $"{who}Negative convexity",
                    $"Effective convexity {cvx:F2}. Gains in a rally are capped by prepayments while losses in a sell-off are not; the position is short an option."));
            if (s.OptionCost is double oc && s.ZSpread is double z && z > 0 && oc > 0)
                list.Add(new(oc / z > 0.4 ? InsightLevel.Watch : InsightLevel.Info, $"{who}Option cost",
                    $"{oc * 1e4:F0}bp of the {z * 1e4:F0}bp Z-spread ({oc / z * 100:F0}%) pays for the borrowers' call; OAS {(s.Oas ?? 0) * 1e4:F0}bp is the spread left after it."));
            if (s.Price > 102)
                list.Add(new(InsightLevel.Info, $"{who}Premium",
                    $"Priced at {s.Price:F2}: each prepaid dollar is returned at par, so faster speeds cost {s.Price - 100:F2} points per unit prepaid."));
            else if (s.Price < 98)
                list.Add(new(InsightLevel.Info, $"{who}Discount",
                    $"Priced at {s.Price:F2}: faster speeds return principal early at par and help the position."));
            if (s.StdError > 0.05)
                list.Add(new(InsightLevel.Warning, $"{who}Monte Carlo noise",
                    $"Standard error {s.StdError:F3} points. Increase the number of paths before trading on differences of this size."));
        }

        if (deal.Calibration is { RmseBp: > 2 } cal)
            list.Add(new(InsightLevel.Warning, "Vol calibration",
                $"Hull–White fits the swaption vols with {cal.RmseBp:F1}bp RMSE; the OAS depends on that vol level."));
        return list;
    }
}

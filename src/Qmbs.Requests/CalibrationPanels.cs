using Qmbs.Data.Sources;
using Qmbs.MarketData;
using Qmbs.Models;

namespace Qmbs.Requests;

public static class CalibrationPanels
{
    public static CalibrationDto FromSurface(SwaptionSurface surface, bool twoFactor) => new()
    {
        QuoteDate = surface.Date, Source = surface.Source, Mode = FitMode(surface, twoFactor),
        Swaptions = surface.Quotes.Select(q => new SwaptionDto
            { Expiry = q.Expiry, Tenor = q.Tenor, NormalVolBp = q.NormalVolBp }).ToList()
    };

    private static string FitMode(SwaptionSurface surface, bool twoFactor)
    {
        var quotes = surface.Quotes;
        if (quotes.Count == 1) return "sigma";
        if (twoFactor && quotes.Count >= 5 &&
            quotes.Select(q => Qmbs.Core.Time.Tenor.ToYears(q.Expiry)).Distinct().Count() >= 2 &&
            quotes.Select(q => Qmbs.Core.Time.Tenor.ToYears(q.Tenor)).Distinct().Count() >= 2) return "all";
        return "kappaSigma";
    }

    public static CalibrationDto Synthetic(IDiscountCurve curve, bool twoFactor)
    {
        var g2 = new G2Model(curve, 0.045, 0.012, 0.4, 0.008, -0.55);
        var hw = new HullWhiteModel(curve, 0.045, 0.012);
        var panel = new CalibrationDto { Mode = twoFactor ? "all" : "kappaSigma",
            Source = twoFactor ? "Synthetic G2++" : "Synthetic HW1F" };
        foreach (int t in new[] { 1, 2, 5, 10 })
            foreach (int l in new[] { 1, 2, 5, 10, 20 })
            {
                var q = new SwaptionQuote(t, l, 0);
                double vol = twoFactor ? G2Calibration.ModelAtmVol(g2, q) : HullWhiteCalibrator.ModelAtmVol(hw, q);
                panel.Swaptions.Add(new SwaptionDto { Expiry = $"{t}Y", Tenor = $"{l}Y", NormalVolBp = vol * 1e4 });
            }
        return panel;
    }
}

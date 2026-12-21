using Qmbs.Data.Sources;
using Qmbs.MarketData;
using Qmbs.Models;

namespace Qmbs.Requests;

public static class CalibrationPanels
{
    public static CalibrationDto FromSurface(SwaptionSurface surface, bool twoFactor) => new()
    {
        QuoteDate = surface.Date, Source = surface.Source, Mode = twoFactor ? "all" : "kappaSigma",
        Swaptions = surface.Quotes.Select(q => new SwaptionDto
            { Expiry = q.Expiry, Tenor = q.Tenor, NormalVolBp = q.NormalVolBp }).ToList()
    };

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

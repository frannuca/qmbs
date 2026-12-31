using Qmbs.Core.Time;
using Qmbs.Data.Sources;
using Qmbs.MarketData;
using Qmbs.Models;

namespace Qmbs.Requests;

public static class CalibrationPanels
{
    public static CalibrationDto FromSurface(SwaptionSurface surface, bool twoFactor)
    {
        surface.Validate();
        var panel = new CalibrationDto
        {
            QuoteDate = surface.Date, Source = surface.Source, Rolling = surface.Rolling,
            Swaptions = surface.Quotes.Select(q => new SwaptionDto
                { Expiry = q.Expiry, Tenor = q.Tenor, NormalVolBp = q.NormalVolBp, Weight = q.Weight, Observed = q.Observed }).ToList()
        };
        var coverage = SwaptionCoverage.Measure(Quotes(panel));
        panel.Mode = twoFactor && coverage.SupportsFull ? "all" : coverage.Nodes >= 2 ? "kappaSigma" : "sigma";
        return panel;
    }

    public static List<SwaptionQuote> Quotes(CalibrationDto panel) => panel.Swaptions.Select(s =>
        new SwaptionQuote(Tenor.ToYears(s.Expiry), Tenor.ToYears(s.Tenor), s.NormalVolBp * 1e-4) { Weight = s.Weight }).ToList();

    public static SwaptionCoverage? Coverage(CalibrationDto panel)
    {
        try { return SwaptionCoverage.Measure(Quotes(panel)); }
        catch (Exception e) when (e is ArgumentException or FormatException) { return null; }
    }

    public static HullWhiteCalibration Refit(IDiscountCurve curve, CalibrationDto panel,
        HullWhiteCalibration start, RateParameter free)
    {
        var quotes = Quotes(panel);
        if (start.B is double b && start.Eta is double eta && start.Rho is double rho)
            return G2Calibration.Fit(new G2Model(curve, start.Kappa, start.Sigma, b, eta, rho), quotes, free);
        return free switch
        {
            RateParameter.Kappa => HullWhiteCalibrator.CalibrateKappa(curve, start.Sigma, quotes),
            RateParameter.Sigma => HullWhiteCalibrator.CalibrateSigma(curve, start.Kappa, quotes),
            RateParameter.Kappa | RateParameter.Sigma => HullWhiteCalibrator.CalibrateKappaSigma(curve, quotes, start.Kappa, start.Sigma),
            _ => throw new ArgumentException("Choose κ, σ or both for Hull–White 1F.")
        };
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

using Qmbs.MarketData;
using Qmbs.Models;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 10 — calibrating volatility (Sec. 7, Remark 7.3).
/// The curve fixes α; the volatility σ (and mean reversion κ) come from swaption prices, because the refinancing
/// option is economically a book of options on long rates. Code: src/Qmbs.Models/Bachelier.cs,
/// HullWhiteModel.SwaptionPrice (Jamshidian), HullWhiteCalibrator.cs.
/// </summary>
public class HullWhiteCalibration
{
    private static IDiscountCurve Curve => Fixtures.UpwardCurve;

    [Fact]
    public void Step1_Swaptions_are_quoted_in_normal_Bachelier_volatility()
    {
        // ATM payer = annuity · σ√T · φ(0) = annuity · σ · √(T/2π). The quote is σ in bp/year.
        double annuity = Curve.Annuity(5, 15), forward = Curve.ParSwapRate(5, 15);
        double price = Bachelier.SwaptionPrice(annuity, forward, forward, 0.0095, 5);
        Assert.Equal(annuity * 0.0095 * Math.Sqrt(5 / (2 * Math.PI)), price, 14);
        Assert.Equal(0.0095, Bachelier.AtmImpliedVol(price, annuity, 5), 14);
    }

    [Fact]
    public void Step2_Hull_White_prices_swaptions_in_closed_form()
    {
        // Jamshidian: a payer swaption is a put on a coupon bond = a sum of puts on zero-coupon bonds.
        // Payer − receiver = forward swap (put–call parity), whatever the model parameters.
        var hw = new HullWhiteModel(Curve, 0.03, 0.009);
        double k = 0.037;
        double parity = Curve.Annuity(5, 15) * (Curve.ParSwapRate(5, 15) - k);
        Assert.Equal(parity, hw.SwaptionPrice(5, 10, k, payer: true) - hw.SwaptionPrice(5, 10, k, payer: false), 12);
    }

    [Fact]
    public void Step3_More_short_rate_volatility_means_more_swaption_volatility()
    {
        var q = new SwaptionQuote(5, 10, 0);
        double low = HullWhiteCalibrator.ModelAtmVol(new HullWhiteModel(Curve, 0.03, 0.007), q);
        double high = HullWhiteCalibrator.ModelAtmVol(new HullWhiteModel(Curve, 0.03, 0.011), q);
        Assert.True(high > low);
        // Mean reversion damps long-dated rates: same σ, larger κ, lower vol on a 5y×10y.
        Assert.True(HullWhiteCalibrator.ModelAtmVol(new HullWhiteModel(Curve, 0.10, 0.011), q) < high);
    }

    [Fact]
    public void Step4_Calibration_recovers_the_parameters_that_generated_the_quotes()
    {
        // Generate "market" vols from known parameters, then ask the calibrator to find them again.
        var truth = new HullWhiteModel(Curve, 0.04, 0.011);
        var quotes = new[] { (1.0, 10.0), (3.0, 10.0), (5.0, 10.0), (10.0, 10.0), (2.0, 5.0) }
            .Select(e => new SwaptionQuote(e.Item1, e.Item2, 0))
            .Select(q => q with { NormalVol = HullWhiteCalibrator.ModelAtmVol(truth, q) }).ToList();

        // σ alone with κ fixed (the usual desk setup: one vol point per pricing date)...
        Assert.Equal(0.011, HullWhiteCalibrator.CalibrateSigma(Curve, 0.04, quotes).Sigma, 7);
        // ...or κ and σ together when quotes span several expiries.
        var both = HullWhiteCalibrator.CalibrateKappaSigma(Curve, quotes, 0.02, 0.008);
        Assert.Equal(0.04, both.Kappa, 3);
        Assert.Equal(0.011, both.Sigma, 5);
        Assert.True(both.RmseBp < 0.05);
    }
}

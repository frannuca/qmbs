using System.IO.Compression;
using Qmbs.Data.Sources;
using Qmbs.Requests;

namespace Qmbs.Tests;

public class DtccSwaptionsTests
{
    private static readonly DateOnly Day = new(2026, 12, 24);
    private const string Header = "Dissemination Identifier,Original Dissemination Identifier,Action type,Event type,Execution Timestamp,UPI FISN,Package indicator,Non-standardized term indicator,Option Premium Currency,Notional currency-Leg 1,Strike price notation,First exercise date,Expiration Date,Maturity date of the underlier,Strike Price,Notional amount-Leg 1,Option Premium Amount,Platform identifier,Fixed rate payment frequency period-Leg 1,Fixed rate payment frequency period multiplier-leg 1,Fixed rate payment frequency period-Leg 2,Fixed rate payment frequency period multiplier-leg 2";
    private const string Call = """1,,NEWT,TRAD,2026-12-24T14:00:00Z,NA/O Call Epn OIS USD,FALSE,FALSE,USD,USD,3,2027-01-25,2027-01-25,2037-01-27,0.05,"10,000,000","75,000",BILT,YEAR,1,,""";
    private static string Put => Call.Replace("1,,NEWT", "2,,NEWT").Replace("Call Epn", "P Epn").Replace("YEAR,1,,", ",,YEAR,1");

    private static byte[] Report(params string[] rows)
        => Zip("CFTC_CUMULATIVE_RATES_2026_12_24.csv", Header, rows);

    private static byte[] Zip(string name, string header, params string[] rows)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry(name).Open()))
        {
            writer.WriteLine(header);
            foreach (string row in rows) writer.WriteLine(row);
        }
        return buffer.ToArray();
    }

    [Fact]
    public void Cme_non_usd_swap_report_explains_why_there_are_no_quotes()
    {
        using var csv = new MemoryStream("""
            originalDisseminationIdentifier,fisn,leg1NotionalCurrency,optionPremiumAmount
            ,NA/Swap Fxd Flt NOK,NOK,
            ,NA/Swap OIS SEK,SEK,
            """u8.ToArray());
        var error = Assert.Throws<InvalidDataException>(() => DtccSwaptions.ReadCsv(csv, Day, true));
        Assert.Contains("2 rows · 0 with USD leg 1 · 0 with option premiums", error.Message);
        Assert.Contains("No supported European USD OIS swaptions", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Standalone_csv_matches_zip_and_filters_execution_date(bool cme)
    {
        var header = cme ? Header.Replace("UPI FISN", "fisn")
            .Replace("Non-standardized term indicator", "nonStandardTermIndicator")
            .Replace("Strike Price", "optionStrikePrice").Replace("Strike price notation", "optionStrikePriceNotation")
            .Replace("Maturity date of the underlier", "underlierExpirationDate")
            .Replace("Fixed rate payment frequency period multiplier-leg 1", "leg1FixedRatePaymentFrequencyMultiplier") : Header;
        MemoryStream Csv() => new(System.Text.Encoding.UTF8.GetBytes($"\uFEFF{header}\r\n{Call}\r\n{Put}"));
        var expected = cme
            ? CmeSdrSwaptions.Read(Zip("RT.IRS.20261224.csv", header, Call, Put), Day)
            : DtccSwaptions.Read(Report(Call, Put), Day);
        var actual = DtccSwaptions.ReadCsv(Csv(), Day, cme);
        Assert.Equal(expected.Surface.Source, actual.Surface.Source);
        Assert.Equal(expected.Surface.Quotes, actual.Surface.Quotes);
        Assert.Equal(expected.Pairs, actual.Pairs);
        Assert.Throws<InvalidDataException>(() => DtccSwaptions.ReadCsv(Csv(), Day.AddDays(-1), cme));
        Assert.Throws<InvalidDataException>(() => DtccSwaptions.ReadCsv(new MemoryStream(), Day, cme));
    }

    [Fact]
    public void Cme_zip_checks_date_schema_and_source_before_estimating()
    {
        Assert.Equal("https://www.cmegroup.com/ftp/sdr/rates/2026/12/RT.IRS.20261224.csv.zip",
            CmeSdrSwaptions.Archive(Day).AbsoluteUri);
        const string file = "RT.IRS.20261224.csv";
        string header = Header.Replace("Execution Timestamp", "Execution Date Time")
            .Replace("UPI FISN", "FISN").Replace("Notional amount-Leg 1", "Leg1 Notional Amount");
        var zip = Zip(file, header, Call, Put);
        var preview = CmeSdrSwaptions.Read(zip, Day);
        Assert.Equal(CmeSdrSwaptions.Source, preview.Surface.Source);
        Assert.Equal(Assert.Single(DtccSwaptions.Read(Report(Call, Put), Day).Surface.Quotes),
            Assert.Single(preview.Surface.Quotes));
        Assert.Throws<InvalidDataException>(() => CmeSdrSwaptions.Read(zip, Day.AddDays(-1)));
        Assert.Throws<InvalidDataException>(() => CmeSdrSwaptions.Read(Report(Call, Put), Day));
        Assert.Throws<InvalidDataException>(() => CmeSdrSwaptions.Read(Zip(file, header, Call), Day));
        Assert.Throws<InvalidDataException>(() => CmeSdrSwaptions.Read(Zip(file, "bad", "1"), Day));
    }

    [Fact]
    public void Paired_premiums_estimate_a_single_node_and_select_sigma_only()
    {
        var preview = DtccSwaptions.Read(Report(Call, Put), Day);
        var q = Assert.Single(preview.Surface.Quotes);
        Assert.Equal("32D", q.Expiry);
        Assert.Equal("10Y", q.Tenor);
        double annuity = Math.Pow(1.05, -32.0 / 365) * (1 - Math.Pow(1.05, -10)) / .05;
        Assert.Equal(75 / (annuity * Math.Sqrt(32.0 / 365 / (2 * Math.PI))), q.NormalVolBp, 8);
        Assert.Equal("sigma", CalibrationPanels.FromSurface(preview.Surface, true).Mode);
        Assert.Equal("sigma", CalibrationPanels.FromSurface(preview.Surface, false).Mode);
        preview.Surface.Quotes.Add(new("1Y", "10Y", 80));
        Assert.Equal("kappaSigma", CalibrationPanels.FromSurface(preview.Surface, true).Mode);
        preview.Surface.Quotes.AddRange([new("1Y", "5Y", 70), new("2Y", "5Y", 75), new("2Y", "10Y", 76)]);
        Assert.Equal("all", CalibrationPanels.FromSurface(preview.Surface, true).Mode);
    }

    [Fact]
    public void Unpaired_ambiguous_amended_and_wrong_day_trades_are_not_quotes()
    {
        foreach (var report in new[] { Report(Call), Report(Call, Put, Put),
            Report(Call, Put, Call.Replace("1,,NEWT", "3,2,CORR")),
            Report(Call, Put.Replace("75,000", "76,000")), Report(Call, Put.Replace("FALSE", "TRUE")),
            Report(Call, Put.Replace("10,000,000", "10,000,000+")), Report(Call, Put.Replace("24T", "23T")) })
            Assert.Throws<InvalidDataException>(() => DtccSwaptions.Read(report, Day));
        Assert.Throws<InvalidDataException>(() => DtccSwaptions.Read(Report(Call, Put), Day.AddDays(-1)));
    }
}

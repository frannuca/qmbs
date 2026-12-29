using System.IO.Compression;

namespace Qmbs.Data.Sources;

/// <summary>Local Part 43 rates report. CME publishes transactions, not ATM marks.</summary>
public static class CmeSdrSwaptions
{
    public const string Source = "CME SDR USD OIS paired trades (ATM estimate, flat strike)";
    public const int MaxBytes = 24_000_000;
    public static Uri Archive(DateOnly day) => new(FormattableString.Invariant(
        $"https://www.cmegroup.com/ftp/sdr/rates/{day:yyyy/MM}/RT.IRS.{day:yyyyMMdd}.csv.zip"));

    public static DtccSwaptions.Preview Read(byte[] bytes, DateOnly day, CancellationToken token = default)
    {
        if (day == default || bytes.Length > MaxBytes) throw new InvalidDataException("Check the CME report date and ZIP size.");
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var expected = Path.GetFileNameWithoutExtension(Archive(day).AbsolutePath);
        if (zip.Entries.Count != 1 || !zip.Entries[0].Name.Equals(expected, StringComparison.OrdinalIgnoreCase)
            || zip.Entries[0].Length > DtccSwaptions.MaxCsvBytes)
            throw new InvalidDataException($"Expected one CME rates file named {expected} of at most 128 MB.");
        using var stream = zip.Entries[0].Open();
        return DtccSwaptions.ReadTrades(stream, day, Source, token);
    }

    internal static Dictionary<string, int> MapHeaders(string[] headers)
    {
        static string Key(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Map(string target, params string[] alternatives)
        {
            var keys = alternatives.Append(target).Select(Key).ToHashSet();
            for (int i = 0; i < headers.Length; i++)
                if (keys.Contains(Key(headers[i])) && !index.TryAdd(target, i))
                    throw new InvalidDataException($"Ambiguous CME column for {target}.");
        }
        Map("Dissemination Identifier", "Dissemination ID");
        Map("Original Dissemination Identifier", "Original Dissemination ID");
        Map("Action type", "Action");
        Map("Event type", "Event");
        Map("Execution Timestamp", "Execution Date Time");
        Map("UPI FISN", "FISN");
        Map("Package indicator");
        Map("Non-standardized term indicator", "Non-standardised term indicator", "nonStandardTermIndicator");
        Map("Option Premium Currency");
        Map("Notional currency-Leg 1", "Leg1 Notional Currency");
        Map("Strike price notation", "optionStrikePriceNotation");
        Map("First exercise date");
        Map("Expiration Date");
        Map("Maturity date of the underlier", "Underlier maturity date", "underlierExpirationDate");
        Map("Strike Price", "optionStrikePrice");
        Map("Notional amount-Leg 1", "Leg1 Notional Amount");
        Map("Option Premium Amount");
        Map("Platform identifier", "Platform ID");
        foreach (int leg in new[] { 1, 2 })
        {
            Map($"Fixed rate payment frequency period-Leg {leg}", $"Leg{leg} Fixed Rate Payment Frequency Period");
            Map($"Fixed rate payment frequency period multiplier-Leg {leg}", $"Leg{leg} Fixed Rate Payment Frequency Period Multiplier",
                $"leg{leg}FixedRatePaymentFrequencyMultiplier");
        }
        return index;
    }
}

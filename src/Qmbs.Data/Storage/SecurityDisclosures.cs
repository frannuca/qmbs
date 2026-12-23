using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Qmbs.Data.Storage;

public sealed record SecurityFactor(int Month, decimal Factor);
public sealed record SecurityComponent(string Pool, string Cusip, decimal OriginalUpb, decimal CurrentUpb,
    double Wac, int Wam, int Wala);
public sealed record SecurityDisclosure(string Cusip, string Pool, string Agency, string SecurityType,
    DateOnly IssueDate, int MaturityMonth, int FactorMonth, DateOnly KnownDate, string Source,
    decimal OriginalUpb, decimal CurrentUpb, decimal Factor, double Coupon, double Wac, int Wam, int Wala,
    int OriginalLoans, int CurrentLoans, int StatedDelayDays,
    IReadOnlyList<SecurityFactor> Factors, IReadOnlyList<SecurityComponent> Components);
public sealed record StoredSecurity(string Id, SecurityDisclosure Disclosure);

/// <summary>Immutable normalized security disclosures. Dates record when information was actually known.</summary>
public static class SecurityDisclosures
{
    public const int MaxBytes = 4 * 1024 * 1024;
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    { AllowDuplicateProperties = false };

    public static bool ValidCusip(string? value)
    {
        if (value is null || value.Length != 9 || value[8] is < '0' or > '9') return false;
        int sum = 0;
        for (int i = 0; i < 8; i++)
        {
            char c = value[i];
            int d = c is >= '0' and <= '9' ? c - '0' : c is >= 'A' and <= 'Z' ? c - 'A' + 10 :
                c == '*' ? 36 : c == '@' ? 37 : c == '#' ? 38 : -1;
            if (d < 0) return false;
            d *= i % 2 + 1;
            sum += d / 10 + d % 10;
        }
        return (10 - sum % 10) % 10 == value[8] - '0';
    }

    private static DateOnly Start(int month) => new(month / 100, month % 100, 1);
    public static void Validate(SecurityDisclosure s)
    {
        if (!ValidCusip(s.Cusip) || string.IsNullOrWhiteSpace(s.Pool) || s.Agency != "FNM" ||
            s.SecurityType is not ("UMBS" or "Supers"))
            throw new InvalidDataException("Expected a valid Fannie Mae UMBS or Supers disclosure.");
        if (s.KnownDate < Start(s.FactorMonth) || s.IssueDate > Start(s.FactorMonth) ||
            Start(s.MaturityMonth) < Start(s.FactorMonth))
            throw new InvalidDataException("Invalid disclosure dates.");
        if (!Uri.TryCreate(s.Source, UriKind.Absolute, out var source) || source.Scheme != "https" ||
            source.UserInfo.Length != 0 || source.Query.Length != 0 || source.Fragment.Length != 0)
            throw new InvalidDataException("Provide a public HTTPS source reference without credentials or query parameters.");
        if (s.OriginalUpb <= 0 || s.CurrentUpb <= 0 || s.CurrentUpb > s.OriginalUpb ||
            s.Factor <= 0 || s.Factor > 1 ||
            Math.Abs(s.OriginalUpb * s.Factor - s.CurrentUpb) > s.OriginalUpb * 0.000000005m + 0.02m)
            throw new InvalidDataException("Reported factor and balances do not reconcile.");
        if (!double.IsFinite(s.Wac) || !double.IsFinite(s.Coupon) || s.Wac < s.Coupon ||
            s.Coupon <= 0 || s.Wac > .5 || s.Wam is < 1 or > 600 || s.Wala is < 0 or > 600 ||
            s.CurrentLoans <= 0 || s.CurrentLoans > s.OriginalLoans || s.StatedDelayDays != 55)
            throw new InvalidDataException("Invalid collateral attributes or unsupported delay.");
        if (s.Factors is null || s.Components is null ||
            s.Factors.Select(x => x.Month).Distinct().Count() != s.Factors.Count ||
            s.Factors.Any(x => Start(x.Month) > Start(s.FactorMonth) || x.Factor < 0 || x.Factor > 1) ||
            !s.Factors.Any(x => x.Month == s.FactorMonth && x.Factor == s.Factor))
            throw new InvalidDataException("Invalid or incomplete factor observations.");
        if (s.Components.Any(x => !ValidCusip(x.Cusip) || x.Cusip == s.Cusip || x.OriginalUpb <= 0 ||
            x.CurrentUpb < 0 || x.CurrentUpb > x.OriginalUpb || !double.IsFinite(x.Wac) ||
            x.Wac < s.Coupon || x.Wac > .5 || x.Wam is < 1 or > 600 || x.Wala < 0) ||
            s.Components.Select(x => x.Cusip).Distinct().Count() != s.Components.Count)
            throw new InvalidDataException("Invalid or duplicate security constituent.");
        if (s.SecurityType == "UMBS" && s.Components.Count != 0 ||
            s.SecurityType == "Supers" && (s.Components.Count == 0 ||
            Math.Abs(s.Components.Sum(x => x.CurrentUpb) - s.CurrentUpb) > .05m))
            throw new InvalidDataException("Security constituents do not reconcile.");
    }

    public static async Task<SecurityDisclosure> ReadAsync(Stream input, CancellationToken ct = default)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int n;
        while ((n = await input.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + n > MaxBytes) throw new InvalidDataException("Disclosure exceeds 4 MiB.");
            buffer.Write(chunk, 0, n);
        }
        buffer.Position = 0;
        var s = await JsonSerializer.DeserializeAsync<SecurityDisclosure>(buffer, JsonOptions, ct)
            ?? throw new InvalidDataException("Empty security disclosure.");
        Validate(s);
        return s;
    }

    public static StoredSecurity Save(LoanDatabase db, SecurityDisclosure s)
    {
        Validate(s);
        s = s with { Factors = s.Factors.OrderBy(x => x.Month).ToArray(),
            Components = s.Components.OrderBy(x => x.Cusip, StringComparer.Ordinal).ToArray() };
        string payload = JsonSerializer.Serialize(s, JsonOptions);
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        db.Execute("INSERT OR IGNORE INTO security_disclosure VALUES ($id,$cusip,$month,$known,$payload)",
            ("$id", id), ("$cusip", s.Cusip), ("$month", s.FactorMonth),
            ("$known", s.KnownDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("$payload", payload));
        return new(id, s);
    }

    public static IReadOnlyList<StoredSecurity> List(LoanDatabase db, string? cusip = null, DateOnly? knownThrough = null)
    {
        using var r = db.Reader("""
            SELECT id,payload FROM security_disclosure
            WHERE ($cusip IS NULL OR cusip=$cusip) AND known_date <= $date
            ORDER BY factor_month DESC,known_date DESC,id
            """, ("$cusip", cusip), ("$date", (knownThrough ?? DateOnly.MaxValue).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        var result = new List<StoredSecurity>();
        while (r.Read())
        {
            var s = JsonSerializer.Deserialize<SecurityDisclosure>(r.GetString(1), JsonOptions)
                ?? throw new InvalidDataException("Invalid stored disclosure.");
            Validate(s);
            result.Add(new(r.GetString(0), s));
        }
        return result;
    }
}

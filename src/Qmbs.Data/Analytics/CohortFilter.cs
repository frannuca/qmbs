using System.Globalization;
using System.Text;

namespace Qmbs.Data.Analytics;

/// <summary>
/// Selects a cohort of loans by origination attributes. Every criterion is optional. Vintage is the year of the first
/// payment date (available in both agencies' files). Rates are decimals and match the original note rate.
/// </summary>
public sealed record CohortFilter
{
    public string? Agency { get; init; }
    public int? VintageFrom { get; init; }
    public int? VintageTo { get; init; }
    public double? RateMin { get; init; }
    public double? RateMax { get; init; }
    public int? Term { get; init; }
    public IReadOnlyList<string>? States { get; init; }

    /// <summary>Loan purpose code: P (purchase), C (cash-out refi), N/R (no cash-out refi), as published.</summary>
    public string? Purpose { get; init; }

    public int? MinCreditScore { get; init; }

    public string Describe()
    {
        var parts = new List<string>();
        if (Agency is not null) parts.Add(Agency);
        if (VintageFrom is not null || VintageTo is not null)
            parts.Add(VintageFrom == VintageTo ? $"{VintageFrom}" : $"{VintageFrom?.ToString(CultureInfo.InvariantCulture) ?? "…"}-{VintageTo?.ToString(CultureInfo.InvariantCulture) ?? "…"}");
        if (RateMin is not null || RateMax is not null)
            parts.Add(FormattableString.Invariant($"{(RateMin ?? 0) * 100:0.###}-{(RateMax is double m ? (m * 100).ToString("0.###", CultureInfo.InvariantCulture) : "…")}%"));
        if (Term is not null) parts.Add($"{Term}m");
        if (States is { Count: > 0 }) parts.Add(string.Join('/', States));
        if (Purpose is not null) parts.Add($"purpose {Purpose}");
        if (MinCreditScore is not null) parts.Add($"FICO≥{MinCreditScore}");
        return parts.Count == 0 ? "all loans" : string.Join(' ', parts);
    }

    /// <summary>Appends "AND …" conditions on the <c>loan</c> alias <paramref name="alias"/> and the matching parameters.</summary>
    internal void AppendSql(StringBuilder sql, List<(string, object?)> parameters, string alias = "l")
    {
        void Add(string condition, string name, object value)
        {
            sql.Append(" AND ").Append(condition);
            parameters.Add((name, value));
        }

        if (Agency is not null) Add($"{alias}.agency = $agency", "$agency", Agencies.Normalize(Agency));
        if (VintageFrom is int vf) Add($"{alias}.first_payment >= $vfrom", "$vfrom", vf * 100 + 1);
        if (VintageTo is int vt) Add($"{alias}.first_payment <= $vto", "$vto", vt * 100 + 12);
        // Rates are stored from 3-decimal percentages; a small tolerance keeps inclusive bounds inclusive.
        if (RateMin is double rmin) Add($"{alias}.orig_rate >= $rmin", "$rmin", rmin - 1e-9);
        if (RateMax is double rmax) Add($"{alias}.orig_rate <= $rmax", "$rmax", rmax + 1e-9);
        if (Term is int term) Add($"{alias}.orig_term = $term", "$term", term);
        if (Purpose is not null) Add($"{alias}.purpose = $purpose", "$purpose", Purpose.ToUpperInvariant());
        if (MinCreditScore is int fico) Add($"{alias}.fico >= $fico", "$fico", fico);
        if (States is { Count: > 0 } states)
        {
            sql.Append($" AND {alias}.state IN (");
            for (int i = 0; i < states.Count; i++)
            {
                sql.Append(i == 0 ? "" : ", ").Append($"$st{i}");
                parameters.Add(($"$st{i}", states[i].Trim().ToUpperInvariant()));
            }
            sql.Append(')');
        }
    }
}

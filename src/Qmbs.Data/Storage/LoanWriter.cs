using Microsoft.Data.Sqlite;

namespace Qmbs.Data.Storage;

/// <summary>
/// Bulk upserts of loans and loan-months with prepared statements, committing every <c>batchSize</c> rows so that
/// multi-GB agency files stream through with bounded memory. Upserts make re-imports idempotent.
/// </summary>
public sealed class LoanWriter : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly int _batchSize;
    private readonly SqliteCommand _loan;
    private readonly SqliteCommand _month;
    private readonly SqliteCommand _terms;
    private SqliteTransaction _tx;
    private int _pending;

    internal LoanWriter(SqliteConnection connection, int batchSize)
    {
        _connection = connection;
        _batchSize = Math.Max(1, batchSize);
        _tx = connection.BeginTransaction();
        _loan = Create("""
            INSERT OR REPLACE INTO loan (loan_id, agency, first_payment, orig_date, maturity, orig_upb, orig_rate, orig_term,
                ltv, cltv, dti, fico, borrowers, first_time_buyer, purpose, occupancy, property_type, units, channel,
                state, zip3, msa, mi_pct, amortization, interest_only, seller, servicer)
            VALUES ($p0, $p1, $p2, $p3, $p4, $p5, $p6, $p7, $p8, $p9, $p10, $p11, $p12, $p13, $p14, $p15, $p16, $p17, $p18,
                $p19, $p20, $p21, $p22, $p23, $p24, $p25, $p26);
            """, 27);
        _month = Create("""
            INSERT OR REPLACE INTO loan_month (loan_id, period, upb, upb_reported, rate, loan_age, remaining_months, dlq,
                mod_flag, zero_balance_code, zero_balance_date, removal_upb)
            VALUES ($p0, $p1, $p2, $p3, $p4, $p5, $p6, $p7, $p8, $p9, $p10, $p11);
            """, 12);
        _terms = Create("SELECT orig_upb, orig_rate, orig_term FROM loan WHERE loan_id = $p0;", 1);
    }

    public long LoansWritten { get; private set; }

    public long MonthsWritten { get; private set; }

    public void Write(LoanRecord l)
    {
        Bind(_loan, l.LoanId, l.Agency, l.FirstPayment, l.OriginationDate, l.Maturity, l.OriginalUpb, l.OriginalRate, l.OriginalTerm,
            l.Ltv, l.Cltv, l.Dti, l.CreditScore, l.Borrowers, l.FirstTimeBuyer, l.Purpose, l.Occupancy, l.PropertyType, l.Units,
            l.Channel, l.State, l.Zip3, l.Msa, l.MiPercent, l.Amortization, l.InterestOnly, l.Seller, l.Servicer);
        _loan.ExecuteNonQuery();
        LoansWritten++;
        Tick();
    }

    public void Write(LoanMonthRecord m)
    {
        Bind(_month, m.LoanId, m.Period, m.Upb, m.UpbReported ? 1 : 0, m.Rate, m.LoanAge, m.RemainingMonths, m.Delinquency,
            m.ModificationFlag, m.ZeroBalanceCode, m.ZeroBalanceDate, m.RemovalUpb);
        _month.ExecuteNonQuery();
        MonthsWritten++;
        Tick();
    }

    /// <summary>Origination terms of a stored (or just written) loan, used to estimate masked balances; null if unknown.</summary>
    public LoanTerms? GetTerms(string loanId)
    {
        _terms.Parameters[0].Value = loanId;
        using var r = _terms.ExecuteReader();
        return r.Read() ? new LoanTerms(r.GetDouble(0), r.GetDouble(1), r.GetInt32(2)) : null;
    }

    /// <summary>Commits the rows written since the last batch boundary.</summary>
    public void Complete()
    {
        _tx.Commit();
        _tx.Dispose();
        _tx = _connection.BeginTransaction();
        Attach();
        _pending = 0;
    }

    /// <summary>Disposing without <see cref="Complete"/> rolls back the current (uncommitted) batch only.</summary>
    public void Dispose()
    {
        _tx.Dispose();
        _loan.Dispose();
        _month.Dispose();
        _terms.Dispose();
    }

    private void Tick()
    {
        if (++_pending >= _batchSize) Complete();
    }

    private SqliteCommand Create(string sql, int parameters)
    {
        var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = _tx;
        for (int i = 0; i < parameters; i++) cmd.Parameters.Add(new SqliteParameter($"$p{i}", null));
        cmd.Prepare();
        return cmd;
    }

    private void Attach()
    {
        _loan.Transaction = _tx;
        _month.Transaction = _tx;
        _terms.Transaction = _tx;
    }

    private static void Bind(SqliteCommand cmd, params object?[] values)
    {
        for (int i = 0; i < values.Length; i++) cmd.Parameters[i].Value = values[i] ?? DBNull.Value;
    }
}

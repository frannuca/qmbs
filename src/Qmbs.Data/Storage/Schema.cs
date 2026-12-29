namespace Qmbs.Data.Storage;

/// <summary>
/// SQLite schema of the local loan database. Loans are keyed by an agency-prefixed id ("FRE:F20Q10000001",
/// "FNM:100000123456"); monthly rows are keyed by (loan, period) so re-importing a file overwrites instead of duplicating.
/// </summary>
internal static class Schema
{
    public const int Version = 1;

    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS schema_info (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS swaption_surface (
            as_of TEXT NOT NULL, source TEXT NOT NULL, payload BLOB NOT NULL,
            PRIMARY KEY(as_of, source)
        );

        CREATE TABLE IF NOT EXISTS pool_revision (
            pool_id TEXT NOT NULL COLLATE NOCASE,
            revision INTEGER NOT NULL,
            payload TEXT NOT NULL,
            PRIMARY KEY(pool_id, revision)
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS removed_pool_revision (
            pool_id TEXT PRIMARY KEY COLLATE NOCASE, last_revision INTEGER NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS named_calibration (
            id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, name TEXT NOT NULL,
            as_of TEXT NOT NULL, detail TEXT NOT NULL, payload TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS pricing_run (
            id INTEGER PRIMARY KEY AUTOINCREMENT, created_utc TEXT NOT NULL,
            name TEXT NOT NULL, as_of TEXT NOT NULL, pool TEXT NOT NULL, model TEXT NOT NULL,
            dynamic_wac INTEGER NOT NULL, mode TEXT NOT NULL, completed INTEGER NOT NULL,
            price REAL, oas REAL, payload TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS pipeline_snapshot (
            id TEXT PRIMARY KEY, created_utc TEXT NOT NULL, payload TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS pending_import (
            file_name TEXT NOT NULL, sha256 TEXT NOT NULL, PRIMARY KEY(file_name, sha256)
        );

        -- One row per successfully imported file. A file with the same name and SHA-256 is skipped unless forced.
        CREATE TABLE IF NOT EXISTS import_log (
            id           INTEGER PRIMARY KEY,
            file_name    TEXT    NOT NULL,
            kind         TEXT    NOT NULL,
            sha256       TEXT    NOT NULL,
            rows         INTEGER NOT NULL,
            rejected     INTEGER NOT NULL,
            imported_utc TEXT    NOT NULL,
            UNIQUE (file_name, sha256)
        );

        -- Origination attributes. Rates are decimals; ltv/cltv/dti/mi_pct are percent; dates are yyyymm.
        CREATE TABLE IF NOT EXISTS loan (
            loan_id          TEXT PRIMARY KEY,
            agency           TEXT    NOT NULL,
            first_payment    INTEGER NOT NULL,
            orig_date        INTEGER,
            maturity         INTEGER,
            orig_upb         REAL    NOT NULL,
            orig_rate        REAL    NOT NULL,
            orig_term        INTEGER NOT NULL,
            ltv              REAL,
            cltv             REAL,
            dti              REAL,
            fico             INTEGER,
            borrowers        INTEGER,
            first_time_buyer TEXT,
            purpose          TEXT,
            occupancy        TEXT,
            property_type    TEXT,
            units            INTEGER,
            channel          TEXT,
            state            TEXT,
            zip3             TEXT,
            msa              TEXT,
            mi_pct           REAL,
            amortization     TEXT,
            interest_only    TEXT,
            seller           TEXT,
            servicer         TEXT
        );
        CREATE INDEX IF NOT EXISTS loan_cohort ON loan (agency, first_payment, orig_rate);

        -- Monthly performance. upb is always set; upb_reported = 0 marks a balance masked by the agency and
        -- estimated from the amortization schedule. dlq = months delinquent (999 = REO acquired, NULL = unknown).
        CREATE TABLE IF NOT EXISTS loan_month (
            loan_id           TEXT    NOT NULL,
            period            INTEGER NOT NULL,
            upb               REAL    NOT NULL,
            upb_reported      INTEGER NOT NULL,
            rate              REAL    NOT NULL,
            loan_age          INTEGER,
            remaining_months  INTEGER,
            dlq               INTEGER,
            mod_flag          TEXT,
            zero_balance_code TEXT,
            zero_balance_date INTEGER,
            removal_upb       REAL,
            PRIMARY KEY (loan_id, period)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS loan_month_period ON loan_month (period);

        -- Daily/weekly market observations (FRED series ids: DGS10, MORTGAGE30US, ...). Values in percent, as published.
        CREATE TABLE IF NOT EXISTS market_series (
            series_id TEXT NOT NULL,
            obs_date  TEXT NOT NULL,
            value     REAL NOT NULL,
            source    TEXT NOT NULL,
            PRIMARY KEY (series_id, obs_date)
        ) WITHOUT ROWID;
        """;
}


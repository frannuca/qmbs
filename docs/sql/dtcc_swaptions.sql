-- SQLite. Run from the project root with
-- sqlite3 -readonly -header -column data/qmbs.db < docs/sql/dtcc_swaptions.sql
-- Query 1 lists all snapshots. Query 2 uses one valuation date.
-- A quote is a calibrated input estimate. Raw trade rows remain in the DTCC report.

SELECT as_of, source,
       json_array_length(CAST(payload AS TEXT), '$.quotes') AS nodes,
       json_extract(CAST(payload AS TEXT), '$.rolling.lookback') AS weekdays,
       json_extract(CAST(payload AS TEXT), '$.rolling.halfLife') AS half_life
FROM swaption_surface
WHERE source LIKE 'DTCC %'
ORDER BY as_of DESC, source;

-- Change the date here. Set selection to 'daily', 'rolling' or 'both'.
WITH settings(valuation_date, selection) AS (VALUES ('2026-12-18', 'both')),
panels AS (
    SELECT s.as_of, s.source, CAST(s.payload AS TEXT) AS doc,
           CASE WHEN json_type(CAST(s.payload AS TEXT), '$.rolling') = 'object'
                THEN 'rolling' ELSE 'daily' END AS panel
    FROM swaption_surface AS s
    JOIN settings ON s.as_of = settings.valuation_date
    WHERE s.source LIKE 'DTCC %'
)
SELECT p.as_of, p.panel,
       COALESCE(json_extract(q.value, '$.observed'), p.as_of) AS observed,
       json_extract(q.value, '$.expiry') AS expiry,
       json_extract(q.value, '$.tenor') AS swap_tenor,
       ROUND(json_extract(q.value, '$.normalVolBp'), 4) AS normal_vol_bp,
       ROUND(COALESCE(json_extract(q.value, '$.weight'), 1.0), 6) AS weight,
       p.source
FROM panels AS p
CROSS JOIN settings
CROSS JOIN json_each(p.doc, '$.quotes') AS q
WHERE settings.selection IN ('both', p.panel)
ORDER BY p.panel, p.source, observed DESC, CAST(expiry AS INTEGER), CAST(swap_tenor AS INTEGER);

-- QMBS calibration walkthrough: run in one SQLite session.
-- Source: docs/latex/calibration_walkthrough.tex (SQL listings in order).
-- TEMP views only. Adjust walk_settings to your database.

SELECT agency, COUNT(*) AS unique_loans,
       MIN(first_payment) AS earliest,
       MAX(first_payment) AS latest
FROM loan GROUP BY agency;

SELECT MIN(period), MAX(period), COUNT(*) AS rows,
       COUNT(DISTINCT loan_id) AS unique_loans
FROM loan_month;

DROP VIEW IF EXISTS temp.walk_settings;
CREATE TEMP VIEW walk_settings AS
SELECT 'FRE' AS agency, 201901 AS first_vintage,
       202112 AS last_vintage, 360 AS term,
       0 AS lag_months, 30 AS min_age,
       12 AS holdout_months;

SELECT m.loan_id, m.period, m.upb, m.rate,
       m.loan_age, m.remaining_months, m.upb_reported,
       m.dlq, m.mod_flag, m.zero_balance_code
FROM loan_month m
WHERE m.loan_id = (
    SELECT l.loan_id FROM loan l CROSS JOIN walk_settings s
    WHERE l.agency = s.agency AND l.orig_term = s.term
      AND l.first_payment BETWEEN s.first_vintage
                              AND s.last_vintage
    ORDER BY l.loan_id LIMIT 1
)
ORDER BY m.period;

DROP VIEW IF EXISTS temp.loan_pairs;
CREATE TEMP VIEW loan_pairs AS
WITH history AS (
  SELECT l.loan_id, l.agency, l.first_payment,
         l.orig_term, m.period AS current_period,
         m.upb AS eop, m.upb_reported AS eop_reported,
         m.loan_age AS current_age, m.dlq AS current_dlq,
         m.mod_flag AS current_mod_flag,
         m.zero_balance_code,
         LAG(m.period) OVER w AS previous_period,
         LAG(m.upb) OVER w AS bop,
         LAG(m.upb_reported) OVER w AS bop_reported,
         LAG(m.rate) OVER w AS note_rate,
         LAG(m.remaining_months) OVER w AS wam,
         LAG(m.loan_age) OVER w AS previous_age,
         LAG(m.dlq) OVER w AS previous_dlq,
         LAG(m.mod_flag) OVER w AS previous_mod_flag
  FROM loan_month m JOIN loan l USING (loan_id)
  CROSS JOIN walk_settings s
  WHERE l.agency = s.agency AND l.orig_term = s.term
    AND l.first_payment BETWEEN s.first_vintage
                            AND s.last_vintage
  WINDOW w AS (PARTITION BY l.loan_id ORDER BY m.period)
)
SELECT *,
       COALESCE(current_age, previous_age + 1,
          12 * (current_period / 100 - first_payment / 100)
          + current_period % 100 - first_payment % 100
       ) AS age
FROM history
WHERE current_period = CASE
    WHEN previous_period % 100 = 12
    THEN previous_period + 89 ELSE previous_period + 1 END;

DROP VIEW IF EXISTS temp.prepayment_observations;
CREATE TEMP VIEW prepayment_observations AS
WITH amort AS (
  SELECT *, note_rate / 12.0 AS r,
    CASE
      WHEN COALESCE(wam, 1) <= 1 THEN bop
      WHEN note_rate <= 0 THEN bop / wam
      ELSE MIN(bop, bop * (note_rate/12.0) /
        (POWER(1.0 + note_rate/12.0, wam) - 1.0))
    END AS scheduled_principal
  FROM loan_pairs WHERE bop > 0
), principal AS (
  SELECT *, bop - scheduled_principal AS exposure,
            bop - scheduled_principal - eop AS implied_up
  FROM amort
), classified AS (
  SELECT *,
    CASE
      WHEN exposure <= 0 THEN NULL
      WHEN zero_balance_code = '01' THEN exposure
      WHEN zero_balance_code IS NOT NULL THEN NULL
      WHEN bop_reported = 1 AND eop_reported = 1
        THEN MIN(exposure, MAX(0.0, implied_up))
      ELSE 0.0
    END AS unscheduled_principal,
    CASE
      WHEN exposure <= 0 THEN 'NO_EXPOSURE'
      WHEN zero_balance_code = '01' THEN 'VOLUNTARY_PAYOFF'
      WHEN zero_balance_code IS NOT NULL THEN 'OTHER_EXIT'
      WHEN bop_reported = 0 OR eop_reported = 0 THEN 'MASKED'
      WHEN implied_up < 0 THEN 'NEGATIVE_RAW_UP'
      WHEN implied_up > exposure THEN 'RAW_UP_ABOVE_E'
      ELSE 'REPORTED'
    END AS diagnostic
  FROM principal
), speeds AS (
  SELECT *, unscheduled_principal /
       NULLIF(exposure, 0.0) AS smm
  FROM classified
)
SELECT *, 1.0 - POWER(1.0 - smm, 12.0) AS cpr
FROM speeds;

SELECT diagnostic, COUNT(*) AS loan_months,
       SUM(bop) AS starting_balance,
       SUM(exposure) AS exposure
FROM prepayment_observations GROUP BY diagnostic;

SELECT loan_id, current_period, bop, eop,
       scheduled_principal, exposure, unscheduled_principal,
       smm, cpr, diagnostic
FROM prepayment_observations
ORDER BY loan_id, current_period LIMIT 20;

DROP VIEW IF EXISTS temp.monthly_mortgage_rates;
CREATE TEMP VIEW monthly_mortgage_rates AS
SELECT CAST(STRFTIME('%Y%m', obs_date) AS INTEGER) AS period,
       AVG(value) / 100.0 AS mortgage_rate,
       COUNT(*) AS weekly_count,
       MIN(obs_date) AS first_obs, MAX(obs_date) AS last_obs
FROM market_series
WHERE series_id = 'MORTGAGE30US'
GROUP BY 1;

DROP VIEW IF EXISTS temp.calibration_observations;
CREATE TEMP VIEW calibration_observations AS
WITH dated AS (
  SELECT p.*, CAST(STRFTIME('%Y%m',
    PRINTF('%04d-%02d-01', current_period/100,
                           current_period%100),
    PRINTF('-%d months', s.lag_months)) AS INTEGER)
      AS incentive_period
  FROM prepayment_observations p CROSS JOIN walk_settings s
  WHERE p.smm IS NOT NULL AND p.exposure > 0
)
SELECT d.*, m.mortgage_rate, m.weekly_count,
       note_rate - m.mortgage_rate AS incentive,
       10000.0*(note_rate - m.mortgage_rate) AS incentive_bp
FROM dated d LEFT JOIN monthly_mortgage_rates m
  ON m.period = d.incentive_period;

SELECT current_period, COUNT(*) AS missing_loan_months,
       SUM(exposure) AS missing_exposure
FROM calibration_observations
WHERE mortgage_rate IS NULL GROUP BY current_period;

SELECT COUNT(*) AS loan_months,
       COUNT(DISTINCT loan_id) AS unique_loans,
       SUM(exposure) AS exposure, AVG(exposure) AS avg_e,
       MIN(incentive_bp), MAX(incentive_bp)
FROM calibration_observations WHERE mortgage_rate IS NOT NULL;

DROP VIEW IF EXISTS temp.empirical_s_curve;
CREATE TEMP VIEW empirical_s_curve AS
WITH b AS (
  SELECT *, FLOOR(ROUND(incentive_bp, 8)/25.0) AS bucket
  FROM calibration_observations CROSS JOIN walk_settings
  WHERE mortgage_rate IS NOT NULL AND age >= min_age
), pooled AS (
  SELECT bucket, COUNT(*) AS loan_months,
         SUM(exposure) AS total_exposure,
         SUM(unscheduled_principal) AS total_up,
         SUM(exposure*incentive_bp)/SUM(exposure) AS mean_bp,
         SUM(unscheduled_principal)/SUM(exposure) AS smm
  FROM b GROUP BY bucket
)
SELECT *, 25*bucket AS lower_bp, 25*(bucket+1) AS upper_bp,
       25*(bucket+0.5) AS midpoint_bp,
       1-POWER(1-smm,12.0) AS cpr
FROM pooled;
SELECT midpoint_bp, loan_months, total_exposure,
       100*smm AS smm_pct, 100*cpr AS cpr_pct
FROM empirical_s_curve ORDER BY bucket;

DROP VIEW IF EXISTS temp.scurve_calibration_cells;
CREATE TEMP VIEW scurve_calibration_cells AS
WITH grid AS (
  SELECT *, note_rate/0.00125 AS q,
         FLOOR(note_rate/0.00125) AS qlow
  FROM calibration_observations CROSS JOIN walk_settings
  WHERE mortgage_rate IS NOT NULL AND age >= min_age
), buckets AS (
  SELECT *,
    CASE WHEN q-qlow = 0.5
         THEN CAST(qlow AS INTEGER) +
              ABS(CAST(qlow AS INTEGER) % 2)
         ELSE ROUND(q) END AS rate_bucket,
    CAST(MAX(age-1,0)/3 AS INTEGER) AS age_bucket
  FROM grid
)
SELECT current_period, rate_bucket, age_bucket,
       COUNT(*) AS loan_months,
       SUM(exposure) AS total_exposure,
       SUM(unscheduled_principal) AS total_up,
       SUM(CASE WHEN zero_balance_code='01' THEN 1 ELSE 0 END)
          AS payoffs,
       SUM(unscheduled_principal)/SUM(exposure) AS observed_smm,
       SUM(note_rate*exposure)/SUM(exposure) AS weighted_note_rate,
       SUM(incentive*exposure)/SUM(exposure) AS incentive,
       SUM(age*exposure)/SUM(exposure) AS weighted_age
FROM buckets
GROUP BY current_period, rate_bucket, age_bucket;

SELECT * FROM scurve_calibration_cells
ORDER BY current_period, rate_bucket, age_bucket LIMIT 20;

DROP VIEW IF EXISTS temp.scurve_training;
CREATE TEMP VIEW scurve_training AS
WITH last_month AS (
  SELECT MAX(current_period) AS last_period
  FROM scurve_calibration_cells
), cutoff AS (
  SELECT s.holdout_months, CAST(STRFTIME('%Y%m',
     PRINTF('%04d-%02d-01', last_period/100,last_period%100),
     PRINTF('%+d months',1-s.holdout_months)) AS INTEGER)
       AS holdout_from
  FROM last_month CROSS JOIN walk_settings s
)
SELECT c.* FROM scurve_calibration_cells c CROSS JOIN cutoff h
WHERE h.holdout_months=0 OR c.current_period<h.holdout_from;

DROP VIEW IF EXISTS temp.scurve_weighted_cells;
CREATE TEMP VIEW scurve_weighted_cells AS
WITH stats AS (
  SELECT SUM(total_exposure)/NULLIF(SUM(loan_months),0)
           AS average_exposure,
         SUM(loan_months) AS total_loan_months
  FROM scurve_training
)
SELECT c.*, s.average_exposure, s.total_loan_months,
       c.total_exposure/s.average_exposure AS weight
FROM scurve_training c CROSS JOIN stats s;

SELECT COUNT(*) AS cells, SUM(loan_months) AS loan_months,
       SUM(total_exposure) AS exposure,
       MAX(average_exposure) AS avg_e, SUM(weight) AS sum_w
FROM scurve_weighted_cells;

DROP VIEW IF EXISTS temp.scurve_parameters;
CREATE TEMP VIEW scurve_parameters AS
SELECT 0.06 AS turnover, 0.35 AS refi_max,
       0.0075 AS midpoint, 200.0 AS slope, 1.0 AS lambda;

DROP VIEW IF EXISTS temp.scurve_predictions;
CREATE TEMP VIEW scurve_predictions AS
WITH annual AS (
  SELECT c.*, MIN(0.9999,MAX(0.0,
    p.turnover+p.refi_max/(1.0+EXP(-p.slope*
                                      (c.incentive-p.midpoint)))
  )) AS predicted_cpr
  FROM scurve_weighted_cells c CROSS JOIN scurve_parameters p
), monthly AS (
  SELECT *, MIN(1.0-1e-12,MAX(1e-12,
    1.0-POWER(1.0-predicted_cpr,1.0/12.0))) AS predicted_smm
  FROM annual
)
SELECT *, observed_smm-predicted_smm AS residual,
       total_exposure*predicted_smm AS predicted_up,
       weight*(observed_smm*LN(predicted_smm)
       +(1-observed_smm)*LN(1-predicted_smm)) AS quasi_loglik,
       2*weight*(
         CASE WHEN observed_smm>0
           THEN observed_smm*LN(observed_smm/predicted_smm)
           ELSE 0 END
         + CASE WHEN observed_smm<1
           THEN (1-observed_smm)*
                LN((1-observed_smm)/(1-predicted_smm))
           ELSE 0 END) AS deviance
FROM monthly;

SELECT SUM(quasi_loglik) AS quasi_loglik,
       SUM(deviance) AS deviance,
       SUM(deviance)+p.lambda*(
          POWER((p.turnover-0.06)/0.02,2)
         +POWER((p.refi_max-0.35)/0.10,2)
         +POWER((p.midpoint-0.0075)/0.0025,2)
         +POWER((p.slope-200.0)/100.0,2)
       ) AS penalized_objective
FROM scurve_predictions CROSS JOIN scurve_parameters p;

WITH sample AS (
  SELECT * FROM calibration_observations
  WHERE mortgage_rate IS NOT NULL
  ORDER BY loan_id, current_period LIMIT 20
)
SELECT p.loan_id, p.current_period, p.age,
       COUNT(m.period) AS covered_prior_months,
       12*(p.current_period/100-p.first_payment/100)
         +p.current_period%100-p.first_payment%100
           AS expected_prior_months,
       COALESCE(SUM(MAX(p.note_rate-m.mortgage_rate,0.0)),0.0)
         /12.0 AS burnout_fixed_rate_zero_lag
FROM sample p LEFT JOIN monthly_mortgage_rates m
  ON m.period>=p.first_payment AND m.period<p.current_period
GROUP BY p.loan_id,p.current_period;

WITH test AS (
  SELECT c.*
  FROM scurve_calibration_cells c
  WHERE NOT EXISTS (
    SELECT 1 FROM scurve_training t
    WHERE t.current_period=c.current_period
      AND t.rate_bucket=c.rate_bucket
      AND t.age_bucket=c.age_bucket
  )
), annual AS (
  SELECT c.*, MIN(0.9999,MAX(0.0,
    p.turnover+p.refi_max/(1.0+EXP(-p.slope*
                              (c.incentive-p.midpoint)))
  )) AS predicted_cpr
  FROM test c CROSS JOIN scurve_parameters p
), monthly AS (
  SELECT *, 1.0-POWER(1.0-predicted_cpr,1.0/12.0) AS p
  FROM annual
), pooled AS (
  SELECT current_period,
         SUM(total_exposure) AS exposure,
         SUM(loan_months) AS loan_months,
         SUM(total_up)/SUM(total_exposure) AS observed_smm,
         SUM(total_exposure*p)/SUM(total_exposure) AS model_smm
  FROM monthly GROUP BY current_period
)
SELECT *, 1.0-POWER(1.0-observed_smm,12.0) AS observed_cpr,
          1.0-POWER(1.0-model_smm,12.0) AS predicted_cpr,
          POWER(1.0-observed_smm,12.0)
            -POWER(1.0-model_smm,12.0) AS cpr_bias
FROM pooled ORDER BY current_period;

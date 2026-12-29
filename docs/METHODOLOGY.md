# From one mortgage payment to a stressed MBS price

Start with one question. **If rates fall, how much principal comes back sooner, and what is that change worth?** A borrower can refinance. A pass-through investor receives principal earlier and loses future coupon payments. To measure the net effect, change the discount curve and project the borrower's decisions again on every path.

## Learning plan

Prerequisites are compound interest, discounted cash flow and the mean and variance of a sample. For the model derivations, review conditional normal distributions. You can complete stages 1–3 before studying stochastic calculus. Keep one worksheet with a column for units, one for your prediction and one for the engine result. At each stage change one input and explain the difference before continuing.

Use the [theory PDF](MBS_Theory.pdf) for derivations, [numbered tutorial tests](../tests/Qmbs.Tests/Tutorial/README.md) for executable examples and [code guide](qmbs_code_guide.pdf) §16 for the desk screens. The last column is the completion check.

| Stage | Read and run | Produce |
|---|---|---|
| 1. Borrower and investor | §§1–3, supplement A, tests 01–03 | A month-one ledger separating borrower interest, fees and investor interest |
| 2. Early principal | §4, tests 04–07 | A balance roll-forward under zero CPR, 100 PSA and refinancing |
| 3. Market inputs | §7, supplements B and E, tests 08–10 | Repriced deposits and swaps, then a table of swaption errors by expiry and tenor |
| 4. Rate paths | §§6–8, test 11 and [G2 tests](../tests/Qmbs.Tests/G2Tests.cs) | A discount-factor check and a one-factor limit for G2++ |
| 5. Price and spreads | §9, supplement D, test 12 | A model price, a solved spread and a round trip back to the quote |
| 6. Security design | §§10–11, tests 14–15 | Pathwise conservation of collateral cash flows through strips and a waterfall |
| 7. Risk | §§5, 8.3 and 12, tests 13 and 16 | Zero-shock reconciliation, duration, convexity and full-revaluation stress P&L |
| 8. Evidence | Supplement C, tests 17–18 | An as-of data record, out-of-sample speed comparison and numerical convergence report |

From the repository root with .NET 10, run a single topic first. The build script runs the full suite. Use a copy of the [illustrative request](../examples/umbs30_hullwhite.json) for experiments.

```bash
dotnet test tests/Qmbs.Tests/Qmbs.Tests.csproj --filter 'FullyQualifiedName~Tutorial.LevelPaymentMortgage'
bash scripts/build.sh
Q=src/Qmbs.Cli/bin/Release/net10.0/qmbs.dll
dotnet "$Q" cashflows examples/umbs30_hullwhite.json --psa 100 --price 100.5
dotnet "$Q" calibrate examples/umbs30_hullwhite.json
dotnet "$Q" price examples/umbs30_hullwhite.json --json
```

The cashflows command above imposes PSA. The price command uses the request's refinancing model. Expect different principal schedules.

## 1–2. Build the first two rows by hand

Use the controlled case in supplement A. Set the curve to `{"flatRate":0.037}`, remove `rateModel.calibrate`, set Hull–White sigma to zero, remove top-level `marketPrices` and set `oas` to zero. Keep the original seasonality, 180 bp mortgage spread and 24-day payment delay. All rates in these calculations are annual decimals.

For opening balance B = 10,000,000, monthly borrower rate j = 0.0625/12 and n = 352 payments left, the instalment is B j / [1 − (1+j)^(−n)]. Its interest component is jB. Subtract it to get scheduled principal S. The investor earns 0.055 B/12, leaving 6,250 in monthly fees.

The mortgage proxy is 5.50%. The incentive of 75 bp is at the logistic midpoint. January's turnover multiplier is 0.80 and the pool reaches age nine. Annual conditional prepayment rate (CPR) is (9/30) × (0.065 × 0.80 + 0.40/2) = 7.56%. Monthly mortality (SMM) is 1 − (1 − CPR)^(1/12), so unscheduled principal U = (B − S) × SMM.

| Month one | Amount |
|---|---:|
| Scheduled principal | 9,968.08 |
| Unscheduled principal | 65,229.48 |
| Investor interest | 45,833.33 |
| Investor cash flow | 121,030.89 |
| Closing principal | 9,924,802.44 |

For February start with the unrounded closing balance and 351 payments. Recompute the instalment. Burnout now includes 0.0075/12, so the refinancing term acquires the factor exp(−15 × 0.0075/12). Turnover keeps its own calendar multiplier. Trace this ordering in [ManagedKernel](../src/Qmbs.Kernels/ManagedKernel.cs). The controlled price is about **107.27794** per 100. If the price comes back at 100.50, check whether the quote is still present.

Repeat with no prepayment and with 100 PSA (annual CPR rises by 0.2 percentage points per month of age up to 6%). Principal must sum to the opening balance. Compare principal-weighted payment times, or weighted average life (WAL). Faster principal shortens WAL even if the contractual final date stays fixed.

## 3–4. Go from quotes to conditional mortgage rates

Restore the original request. Follow [RequestMapper](../src/Qmbs.Requests/RequestMapper.cs) through curve, model, mortgage proxy and pool construction.

1. Bootstrap discount factors. For a simple deposit use P(T) = 1/(1+rT). For each par swap verify K × Σ ΔᵢP(tᵢ) = 1 − P(T). The sample uses a single curve and evenly spaced coupons. Check the last forward extrapolation because a 10-year proxy evaluated in year 25 needs year 35.
2. Convert ATM normal volatility from bp by multiplying by 0.0001. At expiry T, divide the ATM payer price by the discounted swap annuity and multiply by √(2π/T) to recover normal volatility. Compare this with each input quote. The six 10-year-tenor quotes give Hull–White κ ≈ 0.0457011, σ ≈ 0.0125385 and RMSE ≈ 0.39486 normal bp. These are fitted outputs. The JSON κ and σ are starting values.
3. In [Hull–White](../src/Qmbs.Models/HullWhiteModel.cs), write r = α + x. Over Δ = 1/12, x becomes exp(−κΔ)x plus a zero-mean normal shock with variance σ²(1 − exp(−2κΔ))/(2κ). The deterministic shift compensates for the variance of accumulated rates. With continuous discounting and zero spread, compare mean simulated discount factors with input P(T) at 1, 5 and 10 years. Exclude investor delay from this check.
4. In [G2++](../src/Qmbs.Models/G2Model.cs), r = α + x + y. The second factor uses b and η. Shock covariance is ρση[1 − exp(−(κ+b)Δ)]/(κ+b). Divide by both shock standard deviations to obtain the innovation correlation. For equal reversions the combined variance rate is σ² + η² + 2ρση. Compare bond and swaption prices with a one-factor model using its square root. Different random streams can produce different finite-sample prices.
5. With the tenor proxy, the borrower sees −log P(t,t+L)/L plus the mortgage spread. The two state loadings are (1 − exp(−kL))/(kL) for k equal to κ and b. Different reversions let the short discount rate and refinancing incentive respond differently. Mortgage spread affects behaviour. OAS enters discounting.

For a G2++ exercise change the model type to `g2pp`, specify `kappa`, `sigma`, `b`, `eta` and `rho`, and first remove calibration. Set η to zero and match Hull–White. Then restore η and compare WAL. To fit all five parameters use mode `all` with at least five distinct nodes spanning multiple expiries and tenors. The original single-tenor slice cannot do that. Repeat from different starting points and inspect held-out nodes. Similar fit errors can hide materially different hedge sensitivities.

## 5. Separate the price question from the spread question

For cash flow Cᵢ on one path, form its continuous discount factor through month i using the short rate plus spread s. Multiply again by exp[−(rᵢ+s) × 24/365] for the example delay. This freezes the last interval rate through the delay. Sum discounted payments on each path, average those PVs, then scale by 100/current face. Averaging the cash flows and discount factors separately discards their covariance.

In [MonteCarloEngine](../src/Qmbs.Pricing/MonteCarloEngine.cs), keep the cash flows and random draws fixed while solving P(s) = 100.50. Increasing spread reduces the PV of positive payments. Compare three runs of the original example.

| Run | Held fixed | Expected result |
|---|---|---:|
| Remove marketPrices, set oas = 0 | Calibrated model | 106.839735 per 100 |
| Restore marketPrices | Quote 100.50 | OAS 127.943616 bp |
| Zero both factor volatilities and solve again | Same quote | Z-spread 166.886702 bp |

The model's option cost is Z minus OAS, about 38.9431 bp. This is a spread difference. For a dollar option comparison specify two cash-flow models and value both at a common spread. A solved price matching the input only tests the inversion. Test predictive value separately against independent marks.

## 6. Check allocation before interpreting tranche risk

Read [PassThrough and StrippedMbs](../src/Qmbs.Instruments/PassThrough.cs) and [CmoDeal](../src/Qmbs.Instruments/Cmo.cs). For each path and month, IO gets interest and PO gets principal. With identical discounting their dollar PVs sum to the pass-through PV. Faster prepayment reduces future IO coupons and accelerates PO payments. Hold rates fixed to isolate this effect.

For a CMO, pay the planned amortization class (PAC) to its target, then non-PAC balances in order, then any further PAC principal. Include residual R in both conservation checks. The implementation prorates interest when available interest is insufficient. Simulate below and above the PSA band and identify the first month the target cannot be maintained. Verify actual deal rules independently. R has zero face and is reported in currency, so exclude it from per-100 arithmetic.

## 7. Reconcile a stress before aggregating it

**Start at zero.** [Value, AddRisk and Profile](../src/Qmbs.Pricing/Valuation.cs) and [DeskEngine.RateShocks](../src/Qmbs.Desk/DeskEngine.cs) hold each quoted security at its fitted base OAS. Unquoted rows use the request OAS. Use the same seed, path count, model and spreads throughout. A quote key must match the security name exactly.

Run this diagnostic from the same shell as above.

```bash
dotnet "$Q" profile examples/umbs30_hullwhite.json --shifts -100:100:25 --json
```

The unchanged request produces the third column. For the second column remove `marketPrices` and set `oas` to 0. As a cross-check for this single pass-through, remove the quote and set `oas` to 0.012794361625662758. This should reproduce the third column. A single scalar cannot generally match multiple quoted tranches.

| Parallel zero shift (bp) | Request OAS 0 | Fitted OAS | Long 10m P&L at fitted OAS |
|---:|---:|---:|---:|
| −100 | 112.550576 | 105.917633 | +541,763 |
| −25 | 108.168567 | 101.827561 | +132,756 |
| 0 | 106.839735 | 100.500000 | 0 |
| +25 | 105.541497 | 99.168065 | −133,194 |
| +100 | 101.692192 | 95.095635 | −540,436 |

These are illustrative .NET 10 results with 8,192 paths and seed 20261219. P&L = signed current face × (shocked price − same-basis base price)/100. Subtracting 100.50 from the zero-spread profile at zero shock would manufacture a gain of 633,973.47. Reject the comparison if the zero row fails.

With h = 25 × 0.0001 and unrounded prices, calculate

- Effective duration D = (P₋ − P₊)/(2hP₀) ≈ 5.29253 years.
- Effective convexity C = (P₋ + P₊ − 2P₀)/(h²P₀) ≈ −6.96474 years².
- Positive loss sensitivity for a +1 bp rise = D × 10,050,000 × 0.0001 ≈ 5,319 currency units.

Compare P₀(−DΔy + CΔy²/2) with the full +100 bp price change. Explain the residual by examining WAL and first-year CPR across shocks. Recompute at smaller bumps and compare the sum of key-rate durations with parallel duration. The key shifts interpolate between adjacent tenors and extend the end weights. A finite bump leaves nonlinear differences.

### Stress lab

| Experiment | Change | Keep fixed | Inspect |
|---|---|---|---|
| Parallel and twist | Shift zero rates, then steepen 2s/10s with opposite key shocks | Model parameters, mortgage spread and OAS | Price, WAL and key exposures |
| Discount spread | Add 50 bp to each base OAS | Simulated paths and payments | PV should fall for positive cash flows |
| Mortgage basis | Add 50 bp to the borrower proxy spread | Discount curve and OAS | Incentive, CPR and principal timing |
| Volatility | Multiply volatilities by 0.8 and 1.2 | Reversions, correlation and OAS | Hull–White scales σ. G2++ scales σ and η. A refitted OAS at the old mark answers a separate question |
| Joint stress | Combine a rate rise, spread widening and lower turnover | Starting positions and seed | Full P&L less sum of isolated effects measures interaction |

Construct custom joint shocks in the pricing API. Preserve base security spreads and rerun simulation and allocation for changes affecting payments. A curve shift here is a zero-rate shock. A hedge-instrument quote shock requires changing quotes and bootstrapping again. These are instantaneous scenarios. A horizon loss distribution also needs a real-world scenario law, roll-down, interim payments and position evolution.

## 8. Decide whether the result is usable

- **Data.** Record the commit, input snapshot, source and publication times, pool factor, current face, WAC, WAM, WALA, settlement and price convention. The engine assumes settlement at valuation with no accrued interest. Reconcile delayed payments, accrued interest and agency calendars independently.
- **Behaviour.** Match historical cohorts by age and incentive. Compute realized SMM using principal remaining after scheduled amortization. Separate voluntary payoffs from buyouts and data exits. Fit on earlier months and compare held-out CPR and WAL by cohort, including rate reversals. Record missing coverage.
- **Numerics.** Repeat at 8,192 and 32,768 paths across independent seeds. Within a run pair each shocked path with its base path, then average antithetic partners. Estimate P&L error from the sample standard deviation of these pair means divided by the square root of the pair count. Repeating a seed checks reproducibility. Changing seeds measures sampling variation.
- **Release exercise.** Deliver a ledger, calibration residuals, base-to-stress table and independent benchmark comparison. Agree tolerances for each instrument and purpose before testing. Investigate differences in cash flows before attributing them to spreads. Use the [production review](PRODUCTION_REVIEW.md) for input changes and remaining validation work.

**Seasoned pool exercise.** Compare [historical cells](../src/Qmbs.Data/Analytics/PrepaymentCells.cs) and the [structural fit](../src/Qmbs.Desk/PrepaymentCalibrator.cs) with the pricing kernel. Hold out the latest months, inspect convergence and compare exposure-weighted errors by incentive and age. The historical fit can include prior burnout and a lagged incentive. Projection uses contemporaneous incentive. Refit with zero lag before pricing. The explicit examples set `collateral.initialBurnout` to zero to preserve the controlled exercise. Try 0.02 instead (two years of 100 bp incentive), remove the price target, hold OAS fixed and compare first-year CPR, WAL and price. A fixed market price would hide the impact in the solved spread.

**SQL calibration walkthrough.** Read the worked SQLite/S-curve section in [MBS Theory](MBS_Theory.pdf) ([LaTeX source](latex/calibration_walkthrough.tex)). Use [the coverage query](sql/scurve_walkthrough.sql) to find your latest performance month. Then run the listings in the theory guide in order in one SQLite session. The exercise follows loan-month pairs, amortization, voluntary SMM/CPR, monthly PMMS, incentive buckets, cells, exposure weights, quasi-likelihood and a numerical Fisher-scoring step. The SQL fit is a teaching restriction to seasoned loans; use the structural calibrator for production.

For implementation details continue to the [architecture map](ARCHITECTURE.md).


## Operational data pipeline and reproducible pricing inputs

Use **Loan data & speeds** in order:

1. Create/open the SQLite database. Import local agency files (including ZIPs) or
   select **Authenticated download** for an operator-configured Freddie/Fannie
   file list. Ginnie uses its existing profile-cookie download. Fetch FRED
   Treasury and mortgage series over the entire loan history.
2. Select a cohort and enter a specific reporting month (YYYY-MM). Run
   **Prepare & calibrate**. Choose training start, hold-out length and optional
   ramp, burnout and seasonality parameters; turnover and refinance curve are
   fitted by default with the current pricing model as the prior.
3. Review the job log and the saved version's fit statistics. Inspect more
   detailed fit/bucket diagnostics using the existing calibration panel. A
   cancelled/interrupted file import must be rerun from the same source bytes
   before a new pricing version can be created.
4. In **Saved collateral and prepayment versions**, select the version and
   apply it. The Pricer has the same picker; Refresh versions if necessary.
   Applying copies exact parameters and initial burnout, clears old quotes,
   switches to pass-through and preserves the current valuation date, curve and
   OAS. Check date, actual security collateral, curve and quote before pricing.
   The request JSON preserves the source version ID and the copied inputs.

### Authenticated Freddie/Fannie acquisition

The server does not automate interactive portal login or assume a public
download API exists. Only configure exact file URLs and credentials obtained
through your agency account under the applicable terms. In local development,
use .NET user secrets or the server environment (never commit the URL if it
contains a signature or any credential). Example configuration **keys**:

| Environment variable | Required value |
| --- | --- |
| Qmbs__AgencyDownloads__0__Agency | FRE or FNM |
| Qmbs__AgencyDownloads__0__FileName | Actual agency archive basename ending in .zip |
| Qmbs__AgencyDownloads__0__Url | Exact authorized HTTPS ZIP URL |
| Qmbs__AgencyDownloads__0__Auth | cookie, bearer, or none (only for already-authorized signed links) |
| Qmbs__AgencyDownloads__0__SecretEnvironment | Name of an environment variable holding the authorized cookie header value or bearer token |

Add entries with successive indices. The selected agency's configured files
download as a batch before import so origination precedes servicing. Redirects
are intentionally rejected to avoid forwarding credentials to another origin;
configure a permitted final URL, or use manual upload if the agency requires
interactive authentication. No real endpoint or credential is distributed.
The download writes a unique temporary file, checks ZIP structure and expected
agency filenames, then replaces the destination. Download progress is byte
based; cancellation removes the partial file. Retries are explicit.

### SQLite and calibration lifecycle

Schema additions are idempotent on opening the database for writing:
`pending_import` records file name and SHA-256 before streaming batches,
`pipeline_snapshot` stores an immutable JSON version. Existing tables,
loan keys and month keys are unchanged. A failed/cancelled import may have
committed earlier batches; re-importing the same inputs upserts them and
clears the pending marker. Completely rejected inputs remain pending; review
the log and missing origination dependencies. If the original input is lost,
restore a known-clean database rather than treating partial history as complete.
Partial row rejections are counted in the import log; examine them before
production use. Hashing and row loading check cancellation; a SQLite query
already executing may not stop immediately.

Each saved version records the filter, explicit as-of, training start, model
and starting parameters, calibration and cell settings, aggregated cells,
monthly mortgage rates, hold-out diagnostics, import-name/hash manifest and
collateral summary. Rates are decimals, except stored FRED values (percent).
The pipeline checks for changes from other SQLite connections before persisting.
Do not run CLI imports concurrently with production calibration; a full source
snapshot/versioned raw data lake and point-in-time release/vintage tracking are
not implemented.

For each eligible consecutive loan-month, exposure is beginning UPB minus
scheduled principal; voluntary payoffs and observed curtailments are the
unscheduled numerator. Pooled SMM = sum(unscheduled)/sum(exposure);
CPR = 1 - (1 - SMM)^12. Fit the existing exposure-weighted binomial
quasi-likelihood on month/rate/age cells, never using performance after the
collateral month. Hold out the last requested calendar months of available
cells. Missing PMMS months are excluded by the cell builder. With nonzero
burnout, the pool builder also requires PMMS coverage from first payment.
Review exposure, hold-out error, identification/bounds and coverage before
approving a version; numerical convergence alone is not approval.

WAC, WAM and WALA are current-UPB-weighted loan attributes (maturity and age
rounded to months). WAL is a projection, not a weighted maturity: the saved
WAL uses the calibrated model under constant as-of-month PMMS,
with the same monthly principal recursion as the pricer. WAL =
sum(month * principal)/(12 * sum(principal)). Monte Carlo pricing produces
a separate scenario-dependent expected WAL. A cohort is not necessarily the
actual security pool; saved versions are research/pricing inputs, not market
quotes, and current disclosure release lags are not modelled.

## Optional dynamic WAC: cohort-level Monte Carlo

The representative model remains the default. Use
`examples/umbs30_dynamic_wac.json` (or set `collateral.dynamicWac` with
`fromDatabase`). In the explicit request the two $500,000 cohorts have note
rates 6% and 7%, terms 360 and 300 months, ages 0 and 60 months. Thus opening
WAC = 6.50%, WAM = 330 months, but **projection horizon = 360 months**.
The example's zero historical burnout is intentional and synthetic.

At interval i starting at t_i, compute the common model mortgage rate R_i
and short rate r_i. For cohort j, q_j = noteRate_j / 12 and
n_ji = remainingTerm_j − i. Compute:

- SP_ji = B_ji [q_j/(1−(1+q_j)^(-n_ji)) − q_j]; with q=0,
  use B_ji/n_ji. At the final cohort date repay all surviving principal.
- Incentive I_ji = noteRate_j − R_i. Pass I_ji, cohort age plus i+1,
  calendar month and prior H_ji to the prepayment S-curve.
- SMM_ji = 1 − (1−CPR_ji)^(1/12); UP_ji = SMM_ji (B_ji−SP_ji).
- B_j,i+1 = B_ji − SP_ji − UP_ji;
  H_j,i+1 = H_ji + max(I_ji,0)/12.
- Sum SP and UP over cohorts. Investor interest is fixed net coupon
  times total opening balance / 12. WAC_i = sum(B_ji noteRate_j)/sum(B_ji).

WAC is a diagnostic of selection, **not** a replacement for each cohort's
contractual rate when calculating amortization or incentive. OAS and the
short rate discount the aggregated security cash flow, including the
existing payment delay. A single cohort reduces to the aggregate model.

For a hand calculation, choose mature equal-balance $500,000 cohorts at 6%
and 7%, both with 360 months remaining, a 5.50% mortgage rate, turnover 6%,
refi maximum 40%, slope 300, midpoint 75 bp, zero burnout and flat seasonality.
Compute the two monthly payments and apply the S-curve separately. Higher
note rates have a larger refinancing incentive and generally pay down faster.
WAC can also increase when lower-coupon cohorts mature sooner; monotonic
decrease is not an assumption.

The database builder uses the same active-loan filters as the aggregate
builder. Default intervals are 25 bp for note rates, one month for remaining term
and 12 months for age. Pool Manager and `collateral.fromDatabase.grouping`
accept custom intervals. A blank field (JSON `null`) assigns all loans the same key on that axis. Omitted fields retain defaults. With all three disabled the pool has one representative cohort. Group rates, ages, remaining terms and historical exposures
are balance-weighted. Ages and remaining terms are rounded to whole months.
Coarser term intervals can alter maturity and cash flows. With nonzero refinance burnout, the default prior
exposure is replayed from historical PMMS, as in aggregate mode, but
retained per cohort. A common explicit override is possible; it does not
recover individual history. Explicit seasoned cohorts require their own
initial burnout. Saved aggregate snapshots do not contain this distribution.

Run `dotnet test --filter FullyQualifiedName~DynamicWac` and compare
the price request with dynamicWac enabled and disabled at a **common OAS**.
Use the Pricer WAC plot or CLI `--json --cashflows` to inspect `meanWac`.
It is the mean of path WACs conditional on surviving collateral; it is not
the ratio of expected coupon dollars to expected balance. It is null after
all paths have redeemed. The same rate paths and seeds are shared, with
the same cohort selection in risk, spread inversion and zero-volatility
valuation. Complexity is proportional to paths × months × cohort count;
balances and burnout are per-path and no loan-by-path cube is stored.
Validate calibrated parameters on held-out cohorts before production;
explicit coupon selection changes the interpretation of fitted burnout.

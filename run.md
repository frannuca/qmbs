# Run QMBS: download, calibrate, select a model, and price

This is the practical companion to [MBS theory](docs/MBS_Theory.pdf), the [code guide](docs/qmbs_code_guide.pdf)
and the [methodology walkthrough](docs/METHODOLOGY.md). All commands below are from the repository root.
Rates in JSON/SQL loan tables are decimals (6% = 0.06); FRED values are stored in percent (6% = 6.0).

## 1. Build and prepare a database

Install the .NET 10 SDK (check `dotnet --version`); optional Python 3.12+ for notebooks and SQLite CLI for inspection.

```bash
git clone https://github.com/frannuca/qmbs.git
cd qmbs
dotnet build Qmbs.slnx -c Debug
dotnet test Qmbs.slnx -c Debug
Q="dotnet src/Qmbs.Cli/bin/Debug/net10.0/qmbs.dll"
export QMBS_DB="$PWD/data/qmbs.db"
mkdir -p data/downloads data/runs
$Q data init
$Q data sources
$Q data help
```

Windows PowerShell: use `$env:QMBS_DB = "$PWD/data/qmbs.db"` and replace `$Q` with
`dotnet src/Qmbs.Cli/bin/Debug/net10.0/qmbs.dll`. Keep the database and licensed files outside git.

## 2. Download/import loan-level data and FRED market rates

Choose an agency and a history with sufficient variation in coupons and refinancing rates. Start small.
The following Freddie example uses first-payment vintage 2021 and assumes you obtained history through May 2024.
Replace dates/filters with the coverage of your own files.

- Freddie Mac: register/sign in to [Clarity](https://clarity.freddiemac.com/), accept the appropriate data terms,
  download authorized origination and monthly performance files (or a sample ZIP) to `data/downloads/freddie/`.
- Fannie Mae: use the authorized [Data Dynamics](https://datadynamics.fanniemae.com/) portal; download
  the relevant quarterly ZIP files to a separate folder.
- The Loan data web page also accepts user-configured exact authorized HTTPS ZIP links for FRE/FNM.
  The CLI does not automate these portal logins.
- Ginnie Mae: obtain your own Disclosure Data Download profile. The layout-2 monthly files are supported
  from July 2026. Configure the profile privately, not in source control:

```bash
# Freddie or Fannie: after obtaining the authorized files
$Q data scan data/downloads/freddie
$Q data import data/downloads/freddie
# OR for Ginnie, using a privately set GINNIE_PROFILE=email:id
$Q data download ginnie --from 2026-07 --to 2026-10 --import
# Market history should cover the earliest loan first-payment month, not only the pricing date.
$Q data fetch-market --from 2020-01-01
$Q data summary
```

FRED supports CSV without an API key or JSON via a privately set `FRED_API_KEY`.
Import skips files already logged by name and SHA-256; check rejected rows and incomplete imports.
The Ginnie example has only four months of the supported layout, generally insufficient for a multi-parameter S-curve fit.

Inspect the actual SQLite tables, not a hypothetical prepayment-observations table:

```sql
SELECT agency, MIN(first_payment), MAX(first_payment), COUNT(*) FROM loan GROUP BY agency;
SELECT l.agency, MIN(m.period), MAX(m.period), COUNT(*)
FROM loan_month m JOIN loan l ON l.loan_id=m.loan_id GROUP BY l.agency;
SELECT file_name, kind, rows, rejected FROM import_log ORDER BY id;
SELECT series_id, MIN(obs_date), MAX(obs_date), COUNT(*)
FROM market_series GROUP BY series_id;
SELECT * FROM pending_import;
```

Run them with `sqlite3 "$QMBS_DB"`, or inspect the DB using Rider's database tool.

## 3. Build the cohort and compute historical speeds

```bash
$Q data pool --agency FRE --vintage 2021 --term 360 --as-of 2024-05 --json
$Q data speeds --agency FRE --vintage 2021 --term 360 --from 2021-02 --to 2024-05 --json > data/runs/speeds.json
$Q data curve --date 2024-06-28 --json
```

For each surviving loan, from consecutive loan-month rows, calculate scheduled principal
`SP = B * (r/(1-(1+r)^(-n)) - r)` where r = note rate/12, n = remaining months at the start.
Exposure `E=B-SP`; voluntary unscheduled principal U = exposure for a full payoff or positive
exposure minus reported closing balance for a curtailment. Exclude involuntary exits and don't infer
curtailments from masked balances. Pool monthly SMM = sum(U)/sum(E), CPR = 1-(1-SMM)^12.
Refinancing incentive = previous note rate minus monthly-average PMMS.

The actual fit groups loans by performance month, coupon (12.5 bp default) and age (3 months default);
see `PrepaymentCells.Compute`. The balance-weighted SMM and exposure, not the count of payoffs alone, drive the fit.

## 4. Calibrate the refinance S-curve and save a named version

First inspect a standalone calibration (does not persist a version):

```bash
$Q data calibrate --agency FRE --vintage 2021 --term 360 --from 2021-02 --to 2024-05 \
    --fit turnover,scurve --holdout 6 --rate-bucket 12.5 --age-bucket 3 --json > data/runs/fit.json
```

The annual model speed is ramp(age) × [turnover × seasonality + refinance plateau /
(1+exp(-slope × (incentive-midpoint))) × exp(-burnoutBeta × burnout)].
The fitter converts CPR into SMM and minimizes exposure-weighted binomial deviance plus optional prior.
Check convergence, standard errors/bounds, deviance explained, dispersion, weighted CPR RMSE and holdout
bias. Fit ramp/burnout/seasonality only when the data identifies those parameters; run sensitivity tests.
Use zero incentive lag for pricing. Historical PMMS and held-out months must not include future data.

Now persist the exact selected collateral/model pair (no rounded JSON parameters):

```bash
$Q data prepare --agency FRE --vintage 2021 --term 360 --as-of 2024-05 --from 2021-02 \
    --fit turnover,scurve --holdout 6 --json > data/runs/version.json
$Q data versions --json
VERSION=$(python3 -c 'import json; print(json.load(open("data/runs/version.json"))["id"])')
$Q data version "$VERSION" --json > data/runs/selected-version.json
```

The version ID points to `pipeline_snapshot`. The cutoff is the as-of month; held-out cells are excluded
from the parameter fit. The snapshot contains collateral, cells, fitted parameters and diagnostics,
market rate history and an import manifest. Re-run to create another candidate; choose the intended ID,
never implicitly choose the latest. A version is not a complete market calibration.

```sql
SELECT id, created_utc, json_extract(payload, '$.collateral.asOf') AS as_of,
       json_extract(payload, '$.calibration.model.refiMidpoint') AS midpoint
FROM pipeline_snapshot ORDER BY created_utc DESC;
```

## 5. Apply the selected model and price

```bash
$Q data apply-version "$VERSION" examples/db_cohort.json --json > data/runs/selected-request.json
$Q price data/runs/selected-request.json --paths 4096 --json --cashflows > data/runs/price.json
$Q cashflows data/runs/selected-request.json --json > data/runs/static-cashflows.json
$Q profile data/runs/selected-request.json --shifts -100:100:25 --paths 4096 --json > data/runs/profile.json
```

`apply-version` uses the same `CollateralPipeline.Apply` as the web app. It replaces collateral and
prepayment with exact snapshot values, sets pass-through structure, clears any market price and records
`sourceCollateralVersion`. It keeps valuation date, market, simulation and OAS settings of the template,
and writes the database path as an absolute path. Make sure the template valuation date is on/after
the balance month end and its curve/PMMS date and rate-model parameters are appropriate. The example
uses Treasury CMT + illustrative Hull–White parameters. Set `oas` (decimal) for model price; set the
matching security's `marketPrices` quote (per 100) to solve for OAS. Do not confuse mortgage spread
(PMMS less model 10Y zero yield at t=0) with discounting OAS.

To compare dynamic WAC without changing the selected prepayment parameters, copy the request,
replace its aggregate collateral block with `dynamicWac: true` and the original database filter
(`fromDatabase`, with explicit as-of and same fee strip/payment delay), and remove
`sourceCollateralVersion` since collateral is now read live. Alternatively provide explicit cohort
balances, coupons, ages, terms and burnouts for frozen dynamic collateral. The calibration remains
frozen, but live cohort reconstruction depends on the database. See
[dynamic example](examples/umbs30_dynamic_wac.json) and [methodology](docs/METHODOLOGY.md).

## 6. Same workflow in the web app

```bash
QMBS_DB="$QMBS_DB" scripts/web.sh
```

Open http://localhost:5285. Under **Loan data & speeds**, import/download agency files and FRED,
select the cohort and explicit Pool as of, then **Prepare, calibrate and save pricing version**.
Set training from and hold-out months, choose optional additional parameters and click
**Prepare & calibrate**. Under **Saved collateral and prepayment versions**, refresh, choose the
saved ID and **Use version in pricer**. In Pricer use the matching valuation date and market; click
**Price**. Export the dealt request from **Request JSON** (revert to current to refresh first).

## 7. Debug the complete pipeline in Rider

```bash
dotnet test tests/Qmbs.Tests -c Debug --filter FullyQualifiedName~EndToEndWorkflowTests
dotnet test tests/Qmbs.Tests -c Debug --filter FullyQualifiedName~PrepaymentCalibrationTests
dotnet test tests/Qmbs.Tests -c Debug --filter FullyQualifiedName~DynamicWacTests
```

Open `Qmbs.slnx` in Rider; navigate to
[`EndToEndWorkflowTests.Download_import_calibrate_reload_selected_model_and_price`](tests/Qmbs.Tests/EndToEndWorkflowTests.cs)
and select **Debug Test** from the gutter. It uses synthetic agency ZIP and FRED HTTP responses, but
the actual downloader, importer, SQLite, calibration, snapshot reload and pricing code. No internet
or credentials are needed. Inspect the temporary DB path before the test disposes it.
Suggested breakpoint order:

| Breakpoint | Inspect |
|---|---|
| `ConfiguredAgencyDownloader.DownloadAsync` | HTTP/ZIP validation and downloaded path |
| `LoanDataCollector.Import` | file kind, sorted files, loan IDs and rejected lines |
| `FredCollector.CollectAsync` | percent-valued Treasury/PMMS observations |
| `PrepaymentCells.Compute` | previous balance, scheduled principal, exposure, SMM, incentive, burnout, bucket |
| `PrepaymentCalibrator.Calibrate` | fit/holdout, y, weights, parameter vector, probabilities, score, Fisher matrix, objective |
| `CollateralPipeline.Run` / `List` / `Apply` | exact selected ID, stored diagnostics and request parameters |
| `RequestMapper.Build` | curve, mortgage spread, rate model, collateral and selected prepayment model |
| `ManagedKernel.SimulatePath` | rate state, mortgage rate, CPR, SMM, scheduled principal, prepayment, surviving WAC |
| `ValuationService.Value` / `MonteCarloEngine.Price` | discounted cash flows, expected PV, price and risk |

To debug real data from Rider, add a **.NET Project** configuration for `Qmbs.Cli`, repository root
as working directory, set QMBS_DB in environment variables, and use arguments from steps 2–5.
Do not set the debugger on an entire large import initially; use a conditional breakpoint on a loan ID.

## 8. Python notebook

Launch `scripts/notebooks.sh` and open
[`09_data_calibration_pricing.ipynb`](notebooks/09_data_calibration_pricing.ipynb).
It calls the actual C# CLI via `qmbs_nb`, covers the equations and plots historical speeds,
training/holdout diagnostics, projected cash flows, dynamic WAC and the price/rate profile.
Default mode generates an isolated synthetic dataset for offline reproducibility; switch to real data
and select authorized input files, dates and version ID as appropriate. No real agency data is committed.

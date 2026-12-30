# qmbs — agency MBS pricer

Monte Carlo pricing and risk for agency mortgage-backed securities: pass-throughs, IO/PO strips and CMOs
(sequential, PAC/support). Everything is .NET 10: the domain model, the orchestration and a parallel
Monte Carlo kernel for the hot loops. A Blazor web front end puts it on a trading desk's screen; Jupyter notebooks
drive it from Python for research. The methodology follows `docs/MBS_Theory.pdf`; see
[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) for a short design overview and
[`docs/qmbs_code_guide.pdf`](docs/qmbs_code_guide.pdf) for the full code guide (LaTeX source in `docs/latex/`,
rebuild with `scripts/docs.sh`).

## Frontend guide

Start with [the current builder workflow](run.md#build-once-and-run-several-analyses). The builder starts without a pool or curve. The [older illustrated pricing example](docs/QMBS_Frontend_Guide.pdf) goes from a 100-16 offer to implied OAS and dollar edge. Page 8 covers DTCC lookback and pages 9–10 compare static and dynamic WAC and show how to set up borrower groups in Pool manager. Open the PDF from the sidebar or use the link in each step’s Methodology panel. Rebuild with `scripts/frontend-guide.sh` after updating the screenshots in `docs/latex/frontend/`.

## Learn the methodology

Follow the [eight-stage learning plan](docs/METHODOLOGY.md) from a single mortgage payment to a reconciled UMBS stress. It connects the theory PDF, tutorial tests and implementation. Read the [production review](docs/PRODUCTION_REVIEW.md) before using scenario prices for portfolio P&L.

## Compare the rate models

Open **Short rates → Calibrate a new model**, load a yield curve and choose **Synthetic · model test**. Generate G2++ quotes, click **Next · Model**, select G2++ and fit all five parameters. Check the fitted surface and errors. Switch to Hull–White 1F and use **Swaption quote source → Synthetic · model test → Generate and use 20 test quotes** for a separate one-factor recovery test. To compare models on the same observations, keep the grid fixed and apply the same curve and valuation date.

Under **Loan data → USD swaption calibration**, select **CME Swap Data Repository · CSV or ZIP**. The report defaults to the valuation date capped at today (UTC). Click **Download rates report**, then **Choose CSV or ZIP to preview**. Save eligible paired-trade estimates or import a dated JSON snapshot. For newer quotes set `Qmbs__SwaptionFeed` to your direct HTTPS JSON endpoint before starting the server. **Update from feed** saves a snapshot. **Use in Pricer** applies it to the current request. Align the curve and valuation date and reprice.

For free historical trade reports, open **Swaption quote source → DTCC · historical trade estimates**, choose a UTC date and preview the matched pairs. **Save estimated snapshot** stores a research estimate based on equal premiums and a flat annuity assumption. Some dates yield no eligible pairs. See [theory §§14.8–14.10](docs/MBS_Theory.pdf) and [code guide §16.13](docs/qmbs_code_guide.pdf) for the worked example and limitations.

See [theory §§14–15](docs/MBS_Theory.pdf) for the two-factor proofs and agency data definitions, and [code guide §§16.9–16.12](docs/qmbs_code_guide.pdf) for the feed format, calibration checks and cohort filters.

## Quick start

For the full operational workflow, see [run.md](run.md): authorized downloads, SQLite, S-curve calibration, saved-version selection, pricing, Rider integration-test debugging and the Python notebook.

```bash
scripts/build.sh                                   # build + all tests
Q="dotnet src/Qmbs.Cli/bin/Release/net10.0/qmbs.dll"
$Q price     examples/umbs30_hullwhite.json        # OAS, Z-spread, option cost, eff./key-rate durations
$Q profile   examples/toy_vasicek.json --shifts -200:400:50   # reproduces the Sec. 12 table
$Q cashflows examples/umbs30_hullwhite.json --psa 150 --price 100.5
$Q calibrate examples/umbs30_hullwhite.json        # Hull–White fit to swaption vols
$Q bench     examples/toy_vasicek.json --paths 20000           # kernel speed; checks thread-count determinism
$Q data help                                       # loan database: import agency files, FRED, cohorts, speeds
scripts/web.sh                                     # desk front end on http://localhost:5285
scripts/notebooks.sh                               # JupyterLab on notebooks/
scripts/docs.sh                                    # rebuild docs/qmbs_code_guide.pdf (needs LuaLaTeX)
```

Add `--json` to any command for machine-readable output (that is how the notebooks drive the pricer).

Requirements: .NET SDK 10; Python ≥ 3.12 for the notebooks.

## Web front end (Blazor)

`scripts/web.sh` starts an ASP.NET Core Blazor Server app on http://localhost:5285. It runs the same pricing code as
the CLI in process. Each session has one working ticket. Successful guided and Pricer valuations are archived in SQLite. See the [illustrated frontend guide](docs/QMBS_Frontend_Guide.pdf) for screenshots and [database test instructions](run.md#run-the-dynamic-wac-and-hullwhite-2f-pricing-test) for the integration fixture.

| Page | What a trader gets |
|---|---|
| Build configuration | Select a pool and curve. For rates and prepayment, load an existing calibration or create one with **Save and use calibration**. Save the resulting pricing configuration with simulation, trade and risk inputs in SQLite. |
| Run analysis | Select a saved configuration. Run fair value, relative value with implied OAS, rate risk, prepayment risk or hedging. Open detailed reports from the result. |
| Calibrations | Prepare named yield curves, swaption quotes, short-rate models and prepayment curves independently. [Load them by step or remove selected versions](run.md#named-calibrations-and-configuration-flow). |
| Pool manager | Inspect loan and PMMS coverage, build automatic or manual borrower groups, and save pool revisions. |
| Valuation details | Last completed valuation including price and 32nds, OAS, Z-spread, option cost, effective duration and convexity, WAL, incentive; per-security table for CMOs and strips; key-rate durations; expected cash flows; the curve; the vol-calibration fit; desk notes that flag in/out of the money, negative convexity, option-cost share and Monte Carlo noise |
| Saved inputs & results | Save configurations, replay archived valuations, compare results and export standalone requests or full JSON. See [run history](run.md#save-repeat-and-compare-pricing-runs). |
| Risk & scenarios | Parallel shocks at constant OAS: price/rate profile against the duration-only line, P&L on a position, local duration and convexity, projected 1y CPR; volatility scan (price at constant OAS and OAS at the market price); prepayment-speed scan |
| Simulation paths | 5–95% and 25–75% fans of the short rate, mortgage rate, CPR and pool factor; sample paths; distribution of per-path prices |
| Price / yield table | Bond-equivalent yields by price (in 32nds) and PSA speed, with WAL, modified duration, I-spread and 1y CPR per speed, and the static cash-flow schedule |
| Coupon stack | Pass-throughs across coupons at one OAS: price compression, duration, convexity, Z-spread and option cost against the at-the-money coupon |
| Hedging | DV01 and KR01 for a position, pay-fixed par-swap notionals per key rate, and the convexity P&L left after a duration hedge |
| Loan data & speeds | Create the database and get data into it (import downloaded Freddie Mac / Fannie Mae files from a folder or by upload, download Ginnie Mae months with your profile, fetch FRED), with a live job log; database summary; cohort pool (use it as collateral); speed history against the refinancing incentive; empirical S-curve against the model, with a least-squares fit you can apply; Treasury curve and PMMS spread for a date (use it as the market) |
| Request JSON | The deal as a `qmbs` request: edit tranches and anything else, apply, download |

Set `QMBS_DB` (or `Qmbs:Database` in `src/Qmbs.Web/appsettings.json`) to point it at a loan database. The analytics
behind the pages live in `src/Qmbs.Desk` and are unit-tested (`DeskTests`).

## Learning the code: tutorial tests

The tutorial tests walk through the methodology in the order of the theory notes. Each test class is named
after the concept it teaches, and its steps are small true statements you can run, step through in
a debugger, break and fix.

There are 18 concepts in [`tests/Qmbs.Tests/Tutorial/`](tests/Qmbs.Tests/Tutorial/README.md). They run from
`DiscountingAndPresentValue` and `LevelPaymentMortgage` through `RefinancingSCurve`, `ShortRateModels`,
`MonteCarloPricing`, `OptionAdjustedSpread`, `NegativeConvexityAndEffectiveRisk` and `CmoWaterfall`, then on to
`WorkedExampleSection12`, `LoanDataToPricing` and `DeterministicParallelKernel`.

```bash
dotnet test Qmbs.slnx --filter "FullyQualifiedName~Tutorial"                      # all concepts
dotnet test Qmbs.slnx --filter "FullyQualifiedName~Tutorial.RefinancingSCurve"    # one concept
```

## Layout

| Path | What |
|---|---|
| `Qmbs.slnx` | .NET solution (XML `slnx` format) |
| `src/Qmbs.Core` | Guards, normal distribution (Cody erfc, AS241 inverse), xoshiro256** RNG, day counts, tenors |
| `src/Qmbs.Solvers` | Brent, safeguarded Newton, bisection, bracketing, Brent minimizer, Nelder–Mead |
| `src/Qmbs.MarketData` | Discount curves, interpolation, parallel/key-rate shifts, deposit/swap bootstrapper, swaption quotes |
| `src/Qmbs.Models` | Hull–White 1F (exact discrete curve fit, Jamshidian swaptions, calibration), G2++ (correlated factors and conditional swaption pricing), Vasicek toy, mortgage-rate map |
| `src/Qmbs.Prepayment` | PSA, constant CPR, refinance S-curve with seasoning, seasonality and burnout |
| `src/Qmbs.Kernels` | `IMbsKernel` contract and `ManagedKernel`: parallel path simulation fused with the pool recursion, path-wise discounting |
| `src/Qmbs.Instruments` | Pools, static projector, pass-through, IO/PO, CMO waterfall (sequential, PAC, support, residual) |
| `src/Qmbs.Pricing` | Monte Carlo engine, OAS / Z-spread / option cost, effective and key-rate risk, static yield analytics |
| `src/Qmbs.Data` | Loan data collection: Freddie Mac / Fannie Mae loan-level parsers, FRED collector, SQLite store, cohort pools, historical speeds, Treasury curve |
| `src/Qmbs.Requests` | JSON request schema (`RequestDto`) and its mapping to domain objects (`RequestMapper`), shared by the CLI and the web app |
| `src/Qmbs.Desk` | Desk analytics: scenario scans, path fans, coupon stack, price/yield table, hedging, deal notes, empirical S-curve and its fit |
| `src/Qmbs.Web` | Blazor Server front end (`scripts/web.sh`) |
| `src/Qmbs.Cli` | `qmbs` command-line tool and `qmbs data` commands |
| `tests/Qmbs.Tests` | xUnit: theorems of the notes as tests, solvers, curves, models, kernel determinism, pricing invariants; `Tutorial/` is a step-by-step learning path |
| `notebooks/` | Research notebooks and `qmbs_nb.py` (CLI driver + in-process kernel binding via pythonnet) |
| `examples/` | Request files (all market data is illustrative) |
| `docs/` | `MBS_Theory.pdf` (theory notes), `qmbs_code_guide.pdf` (code guide) + `latex/` source, `ARCHITECTURE.md` |

## Loan data (SQLite)

Use the [operational pipeline and download configuration](docs/METHODOLOGY.md#operational-data-pipeline-and-reproducible-pricing-inputs) to acquire authorized files, prepare and calibrate a cohort, save immutable versions and select them in the Pricer.

`Qmbs.Data` collects public US agency mortgage data into a local SQLite database (default `data/qmbs.db`,
git-ignored; override with `--db` or `QMBS_DB`) and turns it into pricing inputs.

| Source | How it gets in | Used for |
|---|---|---|
| Freddie Mac Single-Family Loan-Level Dataset (origination + monthly performance; standard, non-standard or 50k-loan sample) | Download after free registration with Freddie Mac Clarity, then `qmbs data import` or the web Data page | Loans, monthly balances, payoffs |
| Fannie Mae Single-Family Loan Performance Data (quarterly `YYYYQn.csv`) | Download after free registration (Data Dynamics), then `qmbs data import` or the web Data page | Same |
| Ginnie Mae MBS loan-level monthly portfolio, layout 2.0 (`llmon_YYYYMM.zip`, from July 2026) | `qmbs data download ginnie --from 2026-07 --import` or the web Data page, with your free Disclosure Data Download profile (`GINNIE_PROFILE=email:id`, the `GMProfileInfo` cookie) | Same, built month by month from the snapshots |
| FRED: Treasury CMT curve `DGS1MO`…`DGS30`, PMMS `MORTGAGE30US`/`MORTGAGE15US` | `qmbs data fetch-market` (public CSV, or the JSON API with `--api-key`/`FRED_API_KEY`), or import a FRED CSV downloaded by hand | Discount curve, mortgage-rate spread, refinance incentive |

```bash
$Q data init
$Q data sources                                                       # where each agency publishes its files
$Q data scan   ~/Downloads                                            # what import would pick up, new or already imported
$Q data import ~/Downloads/sample_2021.zip ~/Downloads/fannie/        # files, folders or the agencies' zips
$Q data download ginnie --from 2026-07 --to 2026-10 --import          # GINNIE_PROFILE=email:id, or --profile
$Q data fetch-market --from 2020-01-01
$Q data summary
$Q data pool   --agency FRE --vintage 2021 --rate 0.0275:0.03125 --as-of 2024-05   # → "collateral" JSON block
$Q data speeds --agency FRE --vintage 2021 --rate 0.0275:0.03125 --from 2021-06      # CPR, WAC, PMMS, incentive
$Q data curve  --date 2024-06-28                                                     # bootstrapped CMT curve
$Q data calibrate --agency FRE --vintage 2021 --fit turnover,scurve,ramp --holdout 12      # prepayment model fitted to history
$Q price examples/db_cohort.json        # curve, mortgage spread and collateral all read from the database
```

- **Idempotent imports.** Each file is logged by name and SHA-256, so re-running `import` on a downloads
  folder only loads new files. Loans and loan-months are upserted.
- **Prepayment calibration.** `qmbs data calibrate` and the Data page's calibration panel fit the pricer's refinance
  model (turnover, S-curve, ramp, burnout, seasonality, exactly as the kernel evaluates it) to the cohort's loan-months
  by binomial quasi-likelihood on cells of similar note rate and age, with standard errors, dispersion, actual-versus-model
  views and an out-of-time hold-out. The method, with proofs and worked examples, is in `docs/MBS_Theory.pdf`
  ("Calibrating the prepayment model to history"; source in `docs/latex/`).
- **Import order.** Freddie origination files are imported before performance files; Ginnie Mae months in order.
- **File names.** Files are recognized by the names the agencies give them (`sample_orig_YYYY.txt`, `orig_YYYYQn.txt`,
  `perf_YYYYQn.txt`, `historical_data_*`, `YYYYQn.csv`, `llmon_YYYYMM.txt`); Ginnie Mae and FRED files are also
  recognized by their header.
- **Authorized downloads.** Freddie Mac and Fannie Mae support operator-configured exact authorized HTTPS archive links when available; interactive portal downloads can still be imported manually. Ginnie Mae uses its documented profile cookie. No GSE endpoints or credentials are bundled.
- **Ginnie Mae.** Each monthly file is a snapshot of the loans in Ginnie Mae pools; a removed loan is reported once
  with a removal reason. Mortgagor payoffs are stored as zero-balance code 01 (voluntary), other removals as `G`+reason.
  Loan ids are `GNM:<pool>-<disclosure sequence>`. Files before July 2026 use the retired fixed-width layout and are
  skipped. Ginnie cohorts default to the Ginnie Mae II payment delay.
- **Masked balances.** Both agencies hide the balance for the first six months; it is replaced by the scheduled
  amortized balance (`upb_reported = 0`).
- **Speeds.** Payoffs (zero-balance code 01) plus curtailments over the amortization schedule. Defaults,
  REO and repurchases are excluded.
- **Pools.** A cohort becomes a pool of the balance-weighted WAC/WAM/WALA of its active loans, excluding
  loans 4+ months delinquent (agencies buy those out of pools).
- **Licensing.** The agencies' terms do not allow redistribution, so keep the database out of git.

Imports run at about 270k rows/s on a laptop (a 50k-loan Freddie sample year in about 10 s). The full datasets
are hundreds of millions of rows; import only the vintages you need.

## Notebooks

1. **Build once.** Run `scripts/build.sh`.
2. **Launch.** Run `scripts/notebooks.sh`. It creates `.venv/`, installs the requirements, builds the CLI and opens
   JupyterLab. In VS Code, pick `.venv/bin/python` as the kernel instead.
3. **Import the helper** in the first cell: `import qmbs_nb as q`. It gives you three routes:
   - `q.run("price", req)`: the full pricer through the CLI.
   - `q.data("speeds", ...)`: queries against the loan database.
   - `q.Kernel()`: the pricer's Monte Carlo kernel loaded into Python with pythonnet, on numpy arrays. It runs the
     same code and random streams as the CLI, so its prices match `q.run` exactly.
4. **After code changes.** `q.run` rebuilds the CLI when C# sources change. `q.Kernel` loads the assemblies once per
   Python process, so restart the Jupyter kernel to pick up kernel edits.

Section 2 of the [code guide](docs/qmbs_code_guide.pdf) walks through compiling, using the notebooks and how the
pieces connect, including a file-by-file trace of one valuation.


| Notebook | Content |
|---|---|
| `01_cashflows_prepayment` | PSA, S-curve, static cash flows vs speed, WAL/interest checks, yield & duration |
| `02_negative_convexity` | Section 12 reproduced vs the paper's table; effective duration/convexity vs rates; MC error and antithetics |
| `03_oas_and_risk` | Calibration fit, OAS/Z/option cost, KRDs, OAS vs price, vol sensitivity, constant-OAS price profile |
| `04_kernel_from_python` | The kernel from Python via pythonnet: CLI parity, path fans, throughput, S-curve parameter sweep, burnout |
| `05_cmo_structures` | Sequential paydown, PAC band stability, where the negative convexity ends up |

## Status and limitations

What is covered and tested is listed in `docs/ARCHITECTURE.md`. Not yet implemented: settlement-date accrued
interest / clean–dirty conversion, TBA/dollar-roll analytics, Z-accrual and floater/inverse-floater tranches,
multi-cohort pools, credit/default modelling for non-agency deals, and full point-in-time tracking of agency releases and revisions.
Ginnie Mae is collected from the July 2026 layout onwards (the insuring agency, FHA/VA/RD, is not stored yet);
PoolTalk pool-level and HMDA data are not collected yet. Market data in `examples/` is illustrative only.


### Optional dynamic WAC pricing

The default price request uses the original representative pool (constant WAC).
Set `collateral.dynamicWac: true` and specify the underlying groups of surviving
fixed-rate loans, or use the existing `collateral.fromDatabase` filter. Each
cohort has an independent balance, contractual note rate, remaining term,
age and initial burnout; all cohorts share the same simulated interest-rate
path. The pass-through coupon is fixed across cohorts.

```json
"collateral": {
  "id": "EXAMPLE",
  "dynamicWac": true,
  "netCoupon": 0.055,
  "paymentDelayDays": 24,
  "cohorts": [
    {"balance": 500000, "noteRate": 0.06, "remainingTerm": 360, "age": 0, "initialBurnout": 0},
    {"balance": 500000, "noteRate": 0.07, "remainingTerm": 300, "age": 60, "initialBurnout": 0}
  ]
}
```

In explicit mode the cohort list is authoritative for balance, WAC, WAM and
WALA; the horizon is the **longest** remaining term, not the WAM. With the
database filter, QMBS groups active loans at the selected as-of by 25 bp
coupon buckets, exact remaining term and 12-month age buckets, preserving
balance-weighted actual note rates and prior burnout. Explicit cohort
burnout must be supplied for seasoned groups when the refinance burnout
model is enabled; database mode can replay available PMMS history (or use
an explicit pool-level burnout override for all groups). Do not use zero
for historical burnout except as an intentional reset.

```bash
Q=src/Qmbs.Cli/bin/Release/net10.0/qmbs.dll
dotnet "$Q" price examples/umbs30_dynamic_wac.json --json --cashflows
```

The JSON returns `dynamicWac`, `projectionMonths` and, with `--cashflows`,
`meanWac` (opening WAC conditional on positive balance, averaged across
live paths, decimals). The Pricer has a dynamic WAC checkbox and the Pricer
and Paths pages display the projected WAC. Edit explicit cohorts in Request
JSON. To compare fixed WAC with the dynamic example, set `dynamicWac: false`
(the example also supplies the original representative inputs). Both Hull–White
and G2++ use the new mode; OAS, risk and deterministic cash-flow projections
use the same selected collateral mode. Coupon stack remains a representative
pool analysis; disable dynamic mode for it. Old saved collateral versions
contain only aggregate values, so supply explicit cohorts or use a database
request rather than inventing coupon dispersion. See the methodology and PDFs
for limitations, equations and validation.

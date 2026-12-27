# Run QMBS: download, calibrate, select a model, and price

This is the practical companion to [MBS theory](docs/MBS_Theory.pdf), the [code guide](docs/qmbs_code_guide.pdf)
and the [methodology walkthrough](docs/METHODOLOGY.md). All commands below are from the repository root.
Rates in JSON/SQL loan tables are decimals (6% = 0.06); FRED values are stored in percent (6% = 6.0).

## What you are building

The worked example prices a **30-year Freddie Mac pass-through**. Borrowers pay interest and return principal.
The investor receives the net coupon and both scheduled and unscheduled principal. Falling rates can accelerate
refinancing, so the same simulated rates affect both the timing of the payments and their present value.

| Step | Question answered | Input → output |
|---|---|---|
| 1–2. Collect | What was observable on each date? | Agency files and FRED observations → local SQLite database |
| 3. Select | Which borrowers and how much principal? | Origination filters + one performance month → representative pool |
| 4. Fit behaviour | How quickly did similar borrowers return principal? | Consecutive monthly records + mortgage rates → fitted prepayment model and saved version ID |
| 5. Set the market | How might financing rates evolve? | Treasury curve + assumed parameters or swaption quotes → Hull–White 1F or G2++ |
| 5. Value | What are the cash flows worth? | Saved version + market + spread or price → simulated cash flows, price, OAS and risk |

**Two commands fit different models.** `data calibrate` estimates borrower behaviour from history.
`calibrate` estimates interest-rate parameters from swaption quotes. A saved collateral version contains
the first fit. The pricing request controls the second. You can change one while holding the other fixed.

For a first run without files or credentials, use the synthetic check in section 1. For a complete offline
loan import and fit, use the [notebook in section 8](#8-python-notebook). For the browser workflow, see
[section 6](#6-same-workflow-in-the-web-app).

## 1. Build and prepare a database

Install the .NET 10 SDK (check `dotnet --version`). The terminal examples use Bash or macOS zsh.
Python 3 reads the saved ID and generates comparison requests. SQLite CLI is optional.
If you already have the repository open, skip the clone and `cd` commands.

```bash
git clone https://github.com/frannuca/qmbs.git
cd qmbs
dotnet build Qmbs.slnx -c Debug
dotnet test Qmbs.slnx -c Debug
qmbs_cli() { dotnet src/Qmbs.Cli/bin/Debug/net10.0/qmbs.dll "$@"; }
export QMBS_DB="$PWD/data/qmbs.db"
mkdir -p data/downloads data/runs
qmbs_cli data init
qmbs_cli data sources
qmbs_cli data help
```

Windows PowerShell: use `$env:QMBS_DB = "$PWD/data/qmbs.db"` and replace `qmbs_cli` with
`dotnet src/Qmbs.Cli/bin/Debug/net10.0/qmbs.dll`. Keep the database and licensed files outside git.

Keep this shell open. The function and `QMBS_DB` belong to this session. Run the function definition and
`export` again in a new terminal. The commands below overwrite the named files in `data/runs/` on rerun.

### Offline check with known answers

```bash
qmbs_cli calibrate examples/umbs30_g2_synthetic.json
qmbs_cli price examples/umbs30_g2_synthetic.json --paths 4096 --json --cashflows > data/runs/demo.json
python3 -c 'import json; s=json.load(open("data/runs/demo.json"))["securities"][0]; print(s["price"], s["oasBp"], s["weightedAverageLife"])'
```

The [synthetic request](examples/umbs30_g2_synthetic.json) includes its own curve and 20 ATM quotes.
Expect κ ≈ 0.045, σ ≈ 0.012, b ≈ 0.40, η ≈ 0.008, ρ ≈ −0.55 and nearly zero volatility RMSE.
With the supplied seed and 4,096 paths, the price is **100.50**, OAS about **132.84 bp** and weighted
average life about **6.20 years**. Here 100.50 is an input quote. The price matches because the engine
solves for the spread. On $10 million face this corresponds to $10.05 million present value.
Section 5 reverses the exercise and takes the spread as input.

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
qmbs_cli data scan data/downloads/freddie
qmbs_cli data import data/downloads/freddie
# OR for Ginnie, using a privately set GINNIE_PROFILE=email:id
qmbs_cli data download ginnie --from 2026-07 --to 2026-10 --import
# Market history should cover the earliest loan first-payment month, not only the pricing date.
qmbs_cli data fetch-market --from 2020-01-01
qmbs_cli data summary
```

### Read the downloaded data

| Source | What one row represents | How QMBS uses it |
|---|---|---|
| Freddie `orig_YYYYQn.txt` | One mortgage at entry | `loan` holds original rate, term, first payment, FICO, location and purpose. Release 47 field 30 is interest-only, field 31 is VantageScore. The importer keeps Classic FICO from field 1. |
| Freddie `perf_YYYYQn.txt` | One mortgage in one reporting month | `loan_month` supplies current unpaid principal balance (UPB), age, remaining term, delinquency and exit code. Match by agency-prefixed loan ID. |
| FRED `MORTGAGE30US` | Weekly 30-year primary mortgage survey rate (PMMS) | The fit uses monthly averages. Pricing uses the latest eligible observation on or before valuation. |
| FRED `DGS…` | Treasury constant-maturity yields at different maturities | The market builder converts percent to decimals and bootstraps discount factors. |
| USD ATM swaptions | One normal volatility for an expiry and swap tenor | Optional interest-rate fit in section 5. These quotes come from a separate source. |

For example, `F26Q20000001` with first payment `202606` belongs to vintage 2026. A note rate of `6`
in the source becomes `0.06` in `loan`, while LTV `35` means 35% and stays `35`. Preserve empty fields
between pipes. Load both files to measure changes. A lone origination row has no observed prepayment speed.
If you are using that 2026 file, change the example vintage, observation window and valuation date together.
A few months of data can support a pool snapshot while leaving the refinancing curve poorly identified.

FRED supports public CSV without a key. For JSON, [request a FRED key](https://fredaccount.stlouisfed.org/apikeys)
and set `FRED_API_KEY` privately in the environment of the CLI or web server. For a local web checkout, save just the key on one line in `data/fred.key` at the repository root.
This file is Git-ignored. Restrict it to your account (`chmod 600 data/fred.key` on macOS/Linux)
and restart the web server after changing it. Under **Market data (FRED)**, leave **API key** blank
when the server reports a configured key. A typed override takes priority over `FRED_API_KEY`,
then the local file. Without any key the desk uses public CSV. The CLI still uses its environment
or explicit option. Never include a key in a saved request or commit.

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
qmbs_cli data pool --agency FRE --vintage 2021 --term 360 --as-of 2024-05 --json
qmbs_cli data speeds --agency FRE --vintage 2021 --term 360 --from 2021-02 --to 2024-05 --json > data/runs/speeds.json
qmbs_cli data curve --date 2024-06-28 --json
```

### Read the filters and separate the two populations

The example selects **FRE**, first payments in **2021**, and an original term of **360 months**.
The May 2024 snapshot and June 28 valuation serve different purposes. The pricer starts with the supplied
balances and ages. It does not reconstruct intervening servicing activity. Choose a closer snapshot when available.

| Optional CLI filter | Interpretation |
|---|---|
| `--vintage 2020:2021` | Inclusive first-payment years, regardless of file name or closing date |
| `--rate 0.055:0.0625` | Original note rate from 5.5% through 6.25%. The UI takes 5.5 and 6.25. |
| `--state CA,TX --purpose P` | Property in either state and a purchase. C means cash-out and N means no cash-out refinancing. |
| `--min-fico 720` | Classic FICO ≥ 720. Missing scores fail this filter. |

Apply the same filters to `pool`, `speeds`, `data calibrate` and `data prepare` when comparing them.

**Snapshot.** [CohortPoolBuilder](src/Qmbs.Data/Analytics/CohortPoolBuilder.cs) retains positive balances
and remaining terms with no exit code. By default it accepts unknown delinquency and up to three months past due.
Current UPB weights the borrower coupon (WAC), remaining months (WAM) and age in months (WALA).
WAM and WALA are rounded. For $100,000 at 5% and $300,000 at 6%, WAC is 5.75%. Subtract the default
75 bp fee strip to obtain a 5.00% investor coupon. Borrower interest determines amortization.
Investor interest is paid at the lower coupon. Check the reported balance share because some early UPBs are estimated.

**History.** Use every eligible pair of adjacent months, including borrowers who subsequently leave.
Starting from today's survivors alone would omit past payoffs. For a starting balance B, calculate scheduled principal
`SP = B * (r/(1-(1+r)^(-n)) - r)` where r = note rate/12, n = remaining months at the start.
Exposure `E=B-SP`; voluntary unscheduled principal U = exposure for a full payoff or positive
exposure minus reported closing balance for a curtailment. Exclude involuntary exits and don't infer
curtailments from masked balances. Pool monthly SMM = sum(U)/sum(E), CPR = 1-(1-SMM)^12.
Refinancing incentive = previous note rate minus monthly-average PMMS.

For example, $1,000 of extra principal on $400,000 of post-scheduled exposure gives SMM 0.25% and
annualized CPR 2.96%. Voluntary payoff code `01` contributes the remaining exposure. A missing next row
cannot establish a payoff. A gap in monthly data breaks the pair.

The actual fit groups loans by performance month, coupon (12.5 bp default) and age (3 months default);
see `PrepaymentCells.Compute`. The balance-weighted SMM and exposure, not the count of payoffs alone, drive the fit.

## 4. Calibrate the refinance S-curve and save a version

First inspect a standalone calibration. This command writes diagnostics without saving a version.

```bash
qmbs_cli data calibrate --agency FRE --vintage 2021 --term 360 --from 2021-02 --to 2024-05 \
    --fit turnover,scurve --holdout 6 --rate-bucket 12.5 --age-bucket 3 --json > data/runs/fit.json
```

### How rates become principal payments

[RefinanceModel](src/Qmbs.Prepayment/Models.cs) supplies the parameters. The
[monthly kernel](src/Qmbs.Kernels/ManagedKernel.cs) evaluates these equations along each path.
Historical calibration uses observed mortgage rates in place of simulated ones. Rates are decimals.

```text
incentive = borrower note rate − available mortgage rate
ramp      = min(age in months / rampMonths, 1)     (1 if ramp disabled)
response  = 1 / (1 + exp(−refiSlope × (incentive − refiMidpoint)))
refi      = refiMaxCpr × response × exp(−burnoutBeta × burnout)
CPR       = ramp × (turnoverCpr × seasonality[month] + refi)
SMM       = 1 − (1 − CPR)^(1/12)
nextBurnout = burnout + max(incentive, 0) / 12
```

CPR is the annualized conditional prepayment rate, capped at 0.9999 in the kernel. Single monthly mortality
(SMM) is the monthly fraction that prepays after scheduled principal. The conversion preserves the survival
fraction over twelve identical months.

| Parameter group | CLI starting value | Economic effect |
|---|---|---|
| `turnover` | 6% CPR | Background repayment even when refinancing is unattractive |
| `scurve` | 35% additional CPR, midpoint 75 bp, slope 200 | Maximum refinancing, incentive at half that maximum and steepness per decimal rate unit |
| `ramp` | 30 months | Reduces both contributions for young loans |
| `burnout` | β = 0 | Positive β reduces future refinancing after earlier opportunities |
| `seasonality` | Twelve multipliers of 1 | Adjusts turnover by calendar month |

At a 6% note rate and a 5.25% mortgage rate the incentive is 75 bp. With these starting values and full
seasoning, the response is one half. CPR is 6% + 35% / 2 = **23.5%** and SMM is about **2.21%**.
A 15-month-old loan has half that CPR. Convert to SMM after applying the ramp.

### Decide which fit to keep

[PrepaymentCells](src/Qmbs.Data/Analytics/PrepaymentCells.cs) computes observed SMM for each cell.
[PrepaymentCalibrator](src/Qmbs.Desk/PrepaymentCalibrator.cs) compares this fraction with model SMM.
It minimizes binomial deviance plus a penalty for moving away from the starting parameters. Exposure divided
by average training exposure per loan-month gives each cell's weight. `--prior 1` is the default.
`--prior 0` removes the penalty. The example estimates four parameters and holds the other groups fixed.

1. Inspect `converged`, `parameters`, `stdError` and `atBound` in `fit.json`. If few borrowers had a
   positive incentive, the plateau and slope may depend heavily on the starting assumptions.
2. Check `holdoutFrom`. If the last usable month is May 2024, six held-out months run from December 2023
   through May 2024. Training stops in November. An earlier last observation moves this split earlier.
3. Compare `inSample` and `holdout`. `rmseCpr` measures error size. `biasCpr` is model minus observed.
   A bias of −0.02 means underprediction by two CPR percentage points. High dispersion indicates extra
   variation relative to the binomial model.
4. Repeat with `--fit turnover,scurve,burnout` and a separate output filename. Keep the cells and holdout
   fixed. Prefer stable estimates with lower holdout error and small bias. Test ramp and seasonality when
   age and calendar coverage support them.
5. Repeat the chosen options in `data prepare`. It **refits** from the database with zero incentive lag.
   The rounded prepayment block from `fit.json` is for inspection. The saved version contains full precision.

Now persist the exact selected collateral/model pair (no rounded JSON parameters):

```bash
qmbs_cli data prepare --agency FRE --vintage 2021 --term 360 --as-of 2024-05 --from 2021-02 \
    --fit turnover,scurve --holdout 6 --json > data/runs/version.json
qmbs_cli data versions --json
VERSION=$(python3 -c 'import json; print(json.load(open("data/runs/version.json"))["id"])')
qmbs_cli data version "$VERSION" --json > data/runs/selected-version.json
```

The version ID points to `pipeline_snapshot`. The version’s weighted average life (WAL) uses a constant
mortgage rate equal to the collateral month’s average PMMS. Pricing averages principal across simulated
paths, so these two WAL estimates can differ.

The cutoff is the as-of month; held-out cells are excluded
from the parameter fit. The snapshot contains collateral, cells, fitted parameters and diagnostics,
market rate history and an import manifest. Re-run to create another candidate; choose the intended ID,
never implicitly choose the latest. The version excludes the pricing curve and swaption fit.

```sql
SELECT id, created_utc, json_extract(payload, '$.collateral.asOf') AS as_of,
       json_extract(payload, '$.calibration.model.refiMidpoint') AS midpoint
FROM pipeline_snapshot ORDER BY created_utc DESC;
```

## 5. Apply the selected model and price

### 5.1 Price at an assumed spread

The [database template](examples/db_cohort.json) assumes Hull–White 1F with κ = 0.03 per year and
σ = 0.009 per square-root year. No swaption file is required. The saved cohort replaces the template's
narrower coupon selection. The example removes the template quote and defaults to **zero OAS**.

```bash
qmbs_cli data apply-version "$VERSION" examples/db_cohort.json --json > data/runs/selected-request.json
qmbs_cli price data/runs/selected-request.json --paths 4096 --json --cashflows > data/runs/price.json
qmbs_cli cashflows data/runs/selected-request.json --json > data/runs/static-cashflows.json
qmbs_cli profile data/runs/selected-request.json --shifts -100:100:25 --paths 4096 --json > data/runs/profile.json
```

`apply-version` uses the same `CollateralPipeline.Apply` as the web app. It replaces collateral and
prepayment with exact snapshot values, sets pass-through structure, clears any market price and records
`sourceCollateralVersion`. It keeps valuation date, market, simulation and OAS settings of the template,
and writes the database path as an absolute path. Make sure the template valuation date is on/after
the balance month end and its curve/PMMS date and rate-model parameters are appropriate. Set `oas` (decimal) for model price; set the
matching security's `marketPrices` quote (per 100) to solve for OAS. Do not confuse mortgage spread
(PMMS less model 10Y zero yield at t=0) with discounting OAS.

### 5.2 Connect the curve, mortgage spread and volatility

[DatabaseMarket](src/Qmbs.Data/Analytics/DatabaseMarket.cs) looks back at most ten days from valuation
for each series. Inspect the dates in `data curve`. The bootstrap requires at least four Treasury tenors.
It treats maturities up to one year as deposits and longer maturities as semiannual par instruments.
The default interpolation is linear in log discount factors.

The mortgage spread is `PMMS₀ − y₁₀(0)`. Each month the borrower sees
`mortgageRate(t) = y₁₀(t) + mortgageSpread`, where the simulated ten-year zero yield is
`−log(P(t,t+10))/10`. If PMMS is 6.75% and the zero yield is 4.25%, the spread is 250 bp.
A future zero yield of 3.50% implies a 6.00% mortgage rate. A 6.25% borrower now has 25 bp of incentive.
The **fee strip** reduces investor interest. The **option-adjusted spread (OAS)** adjusts discounting.

### 5.3 Select the rate model independently of the borrower model

| Pricer choice | Dynamics and inputs | When to use it |
|---|---|---|
| Hull–White 1F (`hullWhite`) | `r(t) = φ(t) + x(t)` with `dx = −κx dt + σ dW₁` | Baseline. One shock drives discounting and the refinancing yield. |
| Hull–White 2F (`g2pp`) | Adds `y(t)` with `dy = −b y dt + η dW₂` and shock correlation ρ | Test different short- and long-rate movements with a multi-tenor volatility panel. |
| `vasicekToy` | Single mean-reverting short rate with `shortRateProxy` | Reproduce the introductory teaching example. Omit swaption calibration. |

In Hull–White and G2++ the deterministic shift φ fits the initial curve under continuous discounting.
κ and b set how quickly shocks decay. σ and η are absolute volatilities, so 90 bp/√year is `0.009` in JSON.
See [theory section 14](docs/MBS_Theory.pdf) and the [one-factor](src/Qmbs.Models/HullWhiteCalibrator.cs)
and [two-factor](src/Qmbs.Models/G2Calibration.cs) solvers.

**Optional comparison.** Generate one panel on the selected request's curve and copy those same quotes
into the other request. This generates the observations from Hull–White 1F, so the exercise tests the
workflow and cannot establish which model fits real markets better.

```bash
qmbs_cli synthetic data/runs/selected-request.json > data/runs/hw-test.json
python3 - <<'PY'
import json
from pathlib import Path
out = Path("data/runs")
request = json.loads((out / "hw-test.json").read_text())
rate = request["market"]["rateModel"]
rate.update(type="g2pp", b=0.35, eta=0.007, rho=-0.5)
rate["calibrate"]["mode"] = "kappaSigma"
(out / "g2-test.json").write_text(json.dumps(request, indent=2))
PY
for model in hw-test g2-test; do
  qmbs_cli calibrate "data/runs/$model.json" --json > "data/runs/$model-vol.json"
  qmbs_cli price "data/runs/$model.json" --paths 4096 --json > "data/runs/$model-price.json"
done
```

This comparison fixes b, η and ρ and fits κ and σ in both models. Compare `rmseBp` and individual
residuals. Compare prices at the same OAS, or assign both requests the same security quote and compare
solved spreads. `calibrate` prints diagnostics. `price` runs the requested fit again.

**For observed quotes**, use the dated snapshots in section 6. An ATM 2Y × 10Y swaption expires in two
years and references a ten-year swap at its forward par strike. `normalVolBp: 91` means an annual absolute
normal volatility of 0.0091. Both solvers minimize squared normal-volatility errors in bp. Select `sigma`
for one unknown, `kappaSigma` for two, or G2++ `all` for five. A full fit requires at least five distinct
nodes across multiple expiries and tenors, b > κ, positive volatilities and |ρ| < 0.99. Test several
starting points and withheld quotes before relying on the extra factors.

### 5.4 Follow one path and reconcile the results

Each month the engine computes rates, incentive, CPR and SMM. It pays interest on opening principal
at the investor coupon, computes scheduled principal at the borrower rate, then applies SMM to remaining
exposure. The closing balance and burnout carry into next month. For example, $100,000 opening UPB,
$200 scheduled principal and 1% SMM give $998 prepaid and $98,802 closing UPB. At a 5% net coupon
the investor also receives $416.67 of interest.

The engine discounts each path's payments including payment delay, averages present values and divides
by face to quote per 100. For a quoted security it uses Brent's method on the same paths to find the OAS
that matches the price. For a price of 99.25, set `marketPrices` to an object with the exact name from
`securities[0].name` as key and `99.25` as value. Remove that quote to price at `oas: 0.005` (50 bp).

| Inspect in `price.json` | Practical check |
|---|---|
| `calibration` and `prepaymentModel` | A null calibration is expected for fixed rate parameters. The prepayment model can still be fitted. |
| `securities[0].price` and `presentValue` | For a pass-through, PV = face × price / 100. |
| `oasBp`, `zSpreadBp`, `optionCostBp` | Z-spread matches the same price on the zero-volatility path. Option cost = Z-spread − OAS. |
| `stdError` | Monte Carlo uncertainty in price points, using pair averages for antithetic sampling. Increase paths and check another seed before interpreting small differences. |
| `meanPrincipal`, `meanInterest`, `weightedAverageLife` | Principal should sum to face within rounding. WAL weights payment times by principal. Faster repayments usually shorten WAL. |
| `effectiveDuration`, `effectiveConvexity`, `keyRateDurations` | Reprice with shifted curves at fixed OAS. Duration measures first-order price response, convexity curvature, and key rates isolate maturity exposures. |

`cashflows` projects one zero-volatility forward path. `price --cashflows` returns simulated means.
Nonlinear prepayment makes these different. Try `--cpr 0.06` for 6% annual CPR or `--psa 100`
for a benchmark ramp to 6% at month 30 on the `cashflows` command. `profile` varies the curve
from −100 to +100 bp in 25 bp steps at fixed OAS.

### 5.5 Optional dynamic WAC

A representative pool uses one borrower coupon. Dynamic WAC projects subgroups separately, so faster
payoff of high-coupon loans changes the surviving weighted coupon and future refinancing incentives.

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

Open [Loan data](http://localhost:5285/data). Keep the same browser tab so the workspace retains the
current deal. Choose a starting template in **Pricer** before applying a saved version. Loading another
template later can replace your edits.

| Order | Screen and action | Check before continuing |
|---|---|---|
| 1 | **Database → Open** or **Create database** | Confirm the path matches `QMBS_DB`. |
| 2 | **Get data into the database → Freddie Mac / Fannie Mae files**. Enter the download location, **Scan**, select origination and performance files, then **Import**. | Review counts and rejected rows. A pending import blocks version creation. Re-import the interrupted file. |
| 3 | **Market data (FRED)**. Set **From** to 2020-01-01, leave **Series** blank for all defaults and click **Fetch from FRED**. | PMMS history must cover fitting and the collateral month. Treasury and PMMS observations must also cover valuation. |
| 4 | **Cohort**. Select FRE, **Vintage from** 2021 and **Pool as of** 2024-05. Click **Analyze cohort**. | Compare active count, WAC, WAM, WALA and historical speeds. The UI has no original-term filter. Use the CLI for exactly `--term 360` when the files contain mixed terms. |
| 5 | **Prepare, calibrate and save pricing version**. Set **Training from** 2021-02, **Hold-out months** 6, leave extra fit groups unchecked and click **Prepare & calibrate**. | Record the saved ID. Review fit diagnostics before selecting it. The web fit starts from the active refinance settings. CLI `data prepare` starts from the defaults in section 4. |
| 6 | **Treasury curve and mortgage spread**. Select 2024-06-28, **Load**, then **Use this market in the pricer**. | Check the 10Y zero and PMMS. This sets valuation and the database curve. Valuation must be on or after the saved pool month end. |
| 7 | **Saved collateral and prepayment versions → Refresh versions**. Match the cohort, month and ID prefix. Click **Use version in pricer**. | Confirm the pass-through, balance, coupon, fitted parameters and cleared quote. **Use as collateral in the pricer** alone only copies pool terms. |
| 8 | **Pricer**. Select **Hull–White 1F**, set κ to 0.03 and σ to 90 bp/√year, and clear **use calibration** if present. Set **OAS for unquoted securities** to 0 bp and click **Price**. | Compare with section 5.1 after matching inputs, path count and seed. For a spread solve enter the matching market price per 100 and reprice. |
| 9 | **Request JSON → Revert to current → Download** to export the live deal. | Reverting discards unapplied text edits. If you edited the JSON, click **Apply** first. Save the request, version ID, database snapshot and results together. |

### Which calibration button should I use?

- **Fit S-curve to history** is an exploratory fit to aggregate monthly CPR. Use it to inspect incentive coverage.
- **Calibrate the prepayment model to history** exposes grouped loan-month diagnostics and parameter choices.
  A converged zero-lag model can be transferred to the pricer.
- **Prepare & calibrate** saves the collateral and fitted prepayment model together. Use this route for the
  reproducible workflow above. A saved version leaves the valuation curve and rate model under your control.
- **Calibrate to swaptions** in Pricer controls the market volatility fit performed when you price.

### Optional volatility refresh

1. In **Pricer**, select the rate model first. For an isolated recovery exercise choose **Replace with synthetic grid**.
   This replaces the quotes using the current curve and selected model. Save any manual panel first.
2. For observed data, open **Loan data → USD swaption calibration**. **Download CME** retrieves a fixed
   35-node archive for 10 April 2018. Use a separate date-matched test request for that archive.
   For more recent observations, **Import dated JSON** or configure `Qmbs__SwaptionFeed` with a direct
   HTTPS JSON endpoint, restart the server and choose **Update from feed**. The
   [code guide, section 16.10](docs/qmbs_code_guide.pdf) shows the payload.
3. Under **Saved snapshots**, check the date and source, then **Inspect quotes → Use in Pricer**.
   Downloading alone leaves the deal unchanged. Application sets the calibration panel and mode, keeping
   the existing curve and valuation date. Future quotes are rejected. Older quotes can still be stale.
4. Return to **Pricer**, verify **Calibrate to swaptions**, click **Price** and read **Vol calibration**.
   Look for systematic errors by expiry or tenor. For a comparison use the same snapshot in both models.
   Replacing the grid separately in each model gives two different recovery exercises.

### How to obtain historical quotes for free

The [DTCC public dashboard](https://pddata.dtcc.com/ppd/index.html) provides transaction reports.
A report date is not a guarantee of usable quotes. There is no complete free closing surface built into QMBS.

1. Open **Loan data → USD swaption calibration → Free historical USD trades · DTCC**.
   Select a UTC business date. **Daily rates ZIP** links to the original public file. For example,
   [24 December 2026](https://pddata.dtcc.com/ppd/api/report/cumulative/cftc/CFTC_CUMULATIVE_RATES_2026_12_24.zip).
2. Click **Download and preview estimates**. Review the two trade IDs, strike, expiry, swap tenor,
   notional, premium per leg and estimated normal volatility. No database write occurs during preview.
3. Click **Save estimated snapshot** only if these approximations suit the analysis. This stores derived
   nodes in `swaption_surface` under a separate DTCC estimate source. Re-saving replaces that date and
   source. Keep the original ZIP separately for audit. No trade history is stored in the snapshot.
4. Align the valuation date and curve, select the saved snapshot and **Use in Pricer**. One node selects
   σ only. Two or more select κ and σ unless a G2++ panel has at least five nodes spanning multiple
   expiries and tenors, which selects all five parameters. Check the mode and press **Price**.
   If coverage is poor, use a dated vendor JSON file rather than combining different dates.

[DtccSwaptions](src/Qmbs.Data/Sources/DtccSwaptions.cs) screens same-day new standard European USD OIS
reports. It excludes packages, capped notionals, nonpositive premiums and trades referenced by amendments
in the same daily file. It requires one call and one put sharing a timestamp, venue, strike, dates, notional
and premium. Only annual fixed payments and approximately whole-year tenors are supported. Older file
layouts, unavailable dates and days with no qualifying pairs may yield no snapshot.

**Why an estimate?** For matched payer and receiver options with identical terms, put–call parity gives
`payer − receiver = N A (F − K)`. Equal premiums suggest a forward F equal to the strike K. Allocations
between legs can also create equal premiums. The report does not confirm ATM status. For a research
approximation use T = actual days to expiry / 365, whole swap years n and a flat annual yield K.
The annuity proxy is the sum of `(1+K)^(-T-j)` for j from 1 to n. At the money, Bachelier gives

$$
\widehat\nu_{bp}=10^4\frac{\text{premium per leg}}{N A}\sqrt{\frac{2\pi}{T}}.
$$

On 24 December 2026 the screen found a pair at 4.668%, 32 days to expiry and 10 years underlying.
With $20 million per leg, $151,500 premium per leg and A ≈ 7.81643, the estimate is **82.042 bp**.
For multiple pairs at the same expiry and tenor the importer takes the arithmetic mean. It does not
interpolate missing nodes or reconstruct intraday curves, bid/ask spreads or later corrections.

### How Hull–White 2F uses each quote

[RequestMapper](src/Qmbs.Requests/RequestMapper.cs) converts each normal-vol quote from bp to decimal.
[G2Calibration.ModelAtmVol](src/Qmbs.Models/G2Calibration.cs) reprices an ATM payer at every trial
parameter vector. With discount factors P, expiry T and annual swap dates Tⱼ, define

$$
A=\sum_j \tau_j P(0,T_j),\qquad
K=\frac{P(0,T)-P(0,T_n)}{A},\qquad H_k(t)=\frac{1-e^{-kt}}{k}.
$$

The two Gaussian states have expiry variances and covariance

$$
V_x=\sigma^2 H_{2a}(T),\quad V_y=\eta^2 H_{2b}(T),\quad
C_{xy}=\rho\sigma\eta H_{a+b}(T).
$$

Each bond loads on these states through H evaluated at its remaining maturity. After expressing the
correlated shocks through two independent normals, the solver conditions on one normal and finds the
exercise boundary in the other by Newton iteration. It integrates that dimension analytically and
the remaining one by 16-point Gauss–Hermite quadrature. For unit notional the model price and implied
normal volatility satisfy

$$
V=P(0,T)\,\mathbb E^T\!\left[\left(1-P(T,T_n)-K\sum_j\tau_j P(T,T_j)\right)^+\right],
\qquad \nu^{model}=\frac{V}{A}\sqrt{\frac{2\pi}{T}}.
$$

The ATM inversion follows from the positive part of a standard normal having mean 1/√(2π).
The code uses a common parameter vector for every node. Nelder–Mead minimizes

$$
\sum_i \left(10^4\nu_i^{model}-q_i^{bp}\right)^2.
$$

For a full fit the coordinates are log σ, log a, log(b−a), log η and atanh(ρ/0.99), with a = κ.
For the historical CME exercise using a flat 2.8% continuous curve, the 2Y × 10Y node has A ≈ 8.13208
and K ≈ 2.83957%. The input is 69.24294 bp and the fitted value is 65.63440 bp. Its squared error is
13.0216 bp². Across the 35 nodes the root mean squared error is 2.55044 bp. The subsequent MBS
simulation uses the fitted factors to generate discount rates and refinancing yields.

### When two runs disagree

Compare `sourceCollateralVersion`, valuation date, curve observation dates, mortgage spread, rate-model
parameters, quote date, seed and path count. The saved version fixes the pool and borrower parameters.
A database-linked pricing request still reads market observations from the selected database. Verify
the request's absolute database path before moving it to a different machine. When comparing CLI and
browser output, apply the **same saved ID** in both to avoid fitting twice with different starting values.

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

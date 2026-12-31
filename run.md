# Run QMBS: download, calibrate, select a model, and price

This is the practical companion to [MBS theory](docs/MBS_Theory.pdf), the [code guide](docs/qmbs_code_guide.pdf)
and the [methodology walkthrough](docs/METHODOLOGY.md). All commands below are from the repository root.
Rates in JSON/SQL loan tables are decimals (6% = 0.06); FRED values are stored in percent (6% = 6.0).

## Build once and run several analyses

1. [Build configuration](http://localhost:5285/) opens a blank draft dated today. Select **Saved pool**, choose **Pool revision**, and click **Load saved pool**. Create the pool in Pool Manager first if needed. **New configuration → Start blank** discards the current draft. Use **Next** to check Security and Curve. In steps 3 and 4, choose a saved calibration or create a new one. **Save and use calibration** stores the version in SQLite and applies it to this draft. Check **Current inputs** before continuing.
2. In **Simulation & save**, set the quote, OAS, position, scenario sizes, simulation and risk settings. Name the configuration and click **Save configuration**. Only this final save writes the reusable snapshot to SQLite.
3. Click **Choose analysis** or open [Run analysis](http://localhost:5285/analysis) and select the saved name. Tick the calculations you need or click **Select all available**, then **Run selected**. The batch runs sequentially and saves each successful calculation separately. Each result links back to the configuration ID.
4. **Edit a copy in builder** replaces the open draft. Saving creates another configuration. **Saved inputs & results** contains both configurations and completed runs. Only configurations appear in the run selector.

### Named calibrations and configuration flow

Open **Configuration flow · step by step** above the builder inputs for the same sequence on screen. Each calibration page starts from a separate copy of the builder. Set the date before preparing inputs. Enter a **Calibration name** and click **Save calibration** before changing pages. Each save creates a new SQLite `named_calibration` ID, including when a name is reused.

| Preparation page | What to do | Example name | Builder step |
|---|---|---|---|
| [Pool manager](http://localhost:5285/pools) | Save the pool once. In Security, select the pool ID, month and revision and click **Load saved pool**. Check the valuation date, balance, WAC, WAM, WALA and borrower groups. | FRE 2025 dynamic | 1 · Security |
| [Yield curve](http://localhost:5285/calibrate/curve) | Load FRED or use manual quotes. Preview the zero rates. Saving freezes the curve inputs and mortgage spread. | USD Treasury June | 2 · Curve |
| [Swaption quotes](http://localhost:5285/calibrate/swaptions) | Choose the source and apply the quotes. Inspect expiry, swap tenor and normal volatility. Synthetic quotes are for testing. | USD ATM June | 3 · Rate model, if fitting |
| [Short rates](http://localhost:5285/calibrate/rates) | Choose **Calibrate a new model**, load a curve, choose quotes, select Hull–White or G2++, fit and inspect residuals. Saving copies fixed parameters. | G2 June fit | 3 · Rate model, if using fixed values |
| [Prepayment S-curve](http://localhost:5285/calibrate/speeds) | Choose **Calibrate a new model**, select the method, review inputs or fit history, then save. | FRE 2025 refinance | 4 · Prepayment |

In the builder select each name and click **Load**. Loading a saved pool clears the old quote and position. The S-curve changes prepayment parameters only. A saved short-rate model keeps the builder’s yield curve and disables refitting. Loading quotes instead enables calibration. For a rolling panel, valuation must equal the panel date. Earlier fixed inputs can be reused with a date warning. Future inputs are rejected.

At **5 · Simulation & save**, try a hypothetical offer of 100-16, comparable OAS of 120 bp, $10 million face, ±50 bp rate scenarios, 1.25× faster speed and 8,192 paths. Keep effective risk enabled and review the default DV01 ladder. Save as **FRE 2025 June base**, click **Choose analysis**, check **Implied OAS and relative value** and any other calculations, then click **Run selected**.

For a term-specific database pool, the original term must match and the current remaining months must be positive and no greater than the selected term. Some loan modifications extend maturity. The pool query excludes over-term balances before computing WAC, WAM, WALA and borrower groups. It leaves their reported maturities unchanged in loan history. For an older saved pool, use **Edit → Generate borrower groups → Save new revision** to rebuild the same month.

In **Saved inputs & results**, tick configurations and completed results individually or use **Select all on this page**. Changing pages or refreshing the search clears the checkboxes. Click **Delete selected**, review the IDs and click **Confirm deletion**. Unchecked results remain available even if their parent configuration was removed.

To remove saved pools, open [Pool manager](http://localhost:5285/pools). Select a pool and click **Remove pool** for a single ID. For bulk removal, filter the list, tick individual IDs or **Select all**, then choose **Remove selected**. Check the IDs and revision counts before **Confirm removal**. This permanently removes all revisions of each checked ID from the pool catalogue. Loan history, open drafts, saved configurations and results retain their data. If a selected pool has changed since the list loaded, the entire removal is cancelled. Reload and review the selection again. Recreating a removed ID continues its previous revision numbering.

Each calibration page lists its saved versions from SQLite. **Load** copies one row into the draft. Use **Refresh from database** to pick up external changes. Filter by name, date or ID, then check individual rows or **Select all** matching rows. **Delete selected** shows the exact records for confirmation. Swaption quotes and Prepayment S-curve also offer their source snapshots and combined versions under **Collection**. Loading a combined version here copies only prepayment parameters.

[Manage calibrations](http://localhost:5285/calibrations) reads the active SQLite database. Choose named inputs, swaption source snapshots or combined collateral and prepayment versions. Filter by name or date, tick individual rows or **Select all** visible rows, then **Delete selected**. Review the exact list before **Confirm deletion**. Deleting a source snapshot may change future rolling estimates. Saved pricing configurations keep their inputs. Pool revisions and loan history are separate.

For a static versus dynamic WAC test, load a saved dynamic pool in **Security**. Expand **Review or override pool inputs** and keep Dynamic WAC checked. Run once, then open **Simulation paths → Simulate → Surviving pool WAC**. Return to Security, uncheck Dynamic WAC and repeat with the same terms. Use a revision containing both aggregate and group inputs. A ticket containing only a pool average requires additional borrower data for dynamic projection.

### Run the Dynamic WAC and Hull–White 2F pricing test

```sh
dotnet test tests/Qmbs.Tests -c Release --filter FullyQualifiedName~PricingConfigurationTests --logger "console;verbosity=detailed"
```

Each JSON file in [TestData/Pricing](tests/Qmbs.Tests/TestData/Pricing) supplies one database-backed G2++ pass-through request. Add another file there to run the same test on a new configuration. The database path resolves relative to the source JSON file. Set `QMBS_DB` to override it. The test reads the database without saving a run or changing any observations.

The example selects Freddie Mac 2025 first-payment loans with a 360-month original term and 5–7% note rates at June 2026 month-end. It needs agency origination and performance, Treasury yields, PMMS history and the June 30 DTCC snapshot in SQLite. The test loader resolves an empty swaption panel by exact `quoteDate` and `source`. This lookup is specific to the test. The three quotes support fitting κ and σ with b, η and ρ fixed. The assumed OAS is 50 bp. The test checks pricing consistency, not a market price. To run only tests independent of this integration fixture, use `--filter Category!=Database`.

### Set up your own Dynamic WAC pool

1. Select **Pool manager → Dynamic WAC pool** or **Set up Dynamic WAC pool** in Collateral. New dynamic pools open with **Automatic · loan database**.
2. Select the agency, first-payment vintage, original term and optional note-rate range. Enter a pool month or leave it blank for the latest active month. Check that month against your valuation date.
3. Keep the defaults of **25 bp** for note rates, **12 months** for age and **1 month** for remaining term, or edit each interval. Leave the burnout override blank to estimate prior refinancing exposure using PMMS. Leave investor coupon blank to derive it from WAC less the fee strip.
4. Click **Generate borrower groups**. Check loan count, face, WAC, maturity and the balance distribution by note rate. Expand **Dynamic WAC** for individual groups. A 25 bp band starting at 6% includes rates up to but excluding 6.25%. Ages start at zero. Remaining terms start at one month. Wider term bands can change the last projected payment date.
5. **Save to database** stores the grouping settings and generated groups in a new revision. **Refresh from DB** rebuilds groups using the saved intervals. Choose a valuation date on or after the snapshot month end, then **Open in builder**. After pricing, open **Simulation paths → Simulate**.

**Data availability** automatically checks matching originations, the latest performance and active months, eligible balances and monthly PMMS coverage. Use **Manage data** in a new tab for imports. Return to the pool and select **Refresh data status**. Missing PMMS months affect historical burnout estimation, even when the first and last observations are available.

**Read the cohort chart.** Each bubble represents a borrower group. Left to right is its balance-weighted note rate. The dashed line marks the opening pool WAC. Blue groups are below WAC and orange groups are at or above it. Larger bubbles represent more outstanding principal. Switch the vertical axis between remaining term, loan age and share of face. Select a bubble or use **Inspect group** to see exact values, including overlapping groups. The group number matches the table for that revision.

For explicit data, select **Grouping method → Manual groups · advanced**, supply the investor coupon and choose **Add group** or **Load two-group example**. Enter balances, note rates in percent, remaining months, age and prior refinancing exposure. Zero burnout deliberately resets exposure. Click **Preview pool** and save.

For a live database request with `collateral.dynamicWac` enabled, set
`collateral.fromDatabase.grouping` to `{"rateBp":25,"ageMonths":12,"termMonths":1}`.
Omitting the object or an individual field retains its default. A blank interval in Pool Manager corresponds to an explicit JSON `null`. For example, `{"rateBp":25,"ageMonths":null,"termMonths":null}` groups only by rate. Disabled dimensions still contribute to weighted averages. Clearing all three produces one group with no borrower selection effect. Zero and negative intervals are invalid. **Reset intervals** restores the defaults. A request loaded from a saved pool contains the frozen cohorts.

## Mark-to-market P&L and VaR

In **Run analysis**, select **Mark-to-market P&L and VaR**, choose a whole number of months from 1 to the final projected month and select 95%, 97.5% or 99%. Click **Run selected**. The saved result includes the horizon, confidence, histogram and tail statistics. This calculation runs independently of the optional lifetime cash-flow charts. Use at least 128 paths. Check tail stability by increasing paths and varying the seed. At 99%, 128 paths give only 1.28 observations of tail mass.

For original pool face B, long position face F and initial price P per 100, each simulated dollar outcome is

    P&L(h) = F / B × (cash paid through h + pending remittances valued at h + remaining MBS mark at h) − F × P / 100.

P is the market quote when available, otherwise the model price. OAS remains at the solved or assumed level. Cash received earns no reinvestment return. Pending payments use the original period's rate plus spread for the remaining delay. After collateral maturity only delayed payments can remain.

The remaining mark is an approximation to conditional value. Discount future payments back to h along each pricing path, divide by surviving face, and regress on horizon short and mortgage rates, their squares and product, balance factor, surviving WAC and average past short rate. The two folds keep antithetic pairs together. Each fold predicts the other using standardized features and a ridge penalty of 0.00001 times the training count. Multiply the nonnegative prediction by surviving face. Borrower composition and burnout are summarized approximately, so compare estimates across seeds and horizons.

VaR at confidence c is minus the interpolated (1 − c) quantile of P&L. Expected shortfall averages losses in the worst (1 − c) fraction with fractional weighting at the cutoff. Positive values mean losses. These pricing-measure scenarios exclude changes in OAS, hedges and funding. They are unsuitable as a standalone estimate of real-world daily trading VaR.

## Review and refit short-rate parameters

After fitting swaptions, review the **Fitted** column and edit **Next value** if needed. Volatilities σ and η are in basis points. Mean reversions are annual and ρ is a correlation. Tick **Lock** for parameters to freeze, then **Refit free parameters**. Compare previous and current weighted RMSE and inspect quote residuals before saving. **Discard edits** returns to the last completed fit. For a named model with its quote panel available, **Review and refit saved parameters** opens the original fit as a starting point on the current curve. Save under a new name to keep the original easy to locate.

For example, lock G2++ b and ρ and leave κ, σ and η free. The optimizer minimizes the weighted squared differences between model and quoted normal volatilities using only the free coordinates. A locked b stays fixed even if κ moves. When b is free, its positive gap above κ is optimized. Hull–White 1F supports either parameter alone or both together. At least one parameter must remain free, with at least as many distinct quotes as free parameters. Saving applies fixed parameters to pricing.

## DV01 ladder

New builder configurations use ten key rates when effective risk is enabled. A 30-year pool uses 1M, 3M, 6M, 1Y, 2Y, 5Y, 7Y, 10Y, 20Y and 30Y. The final point uses remaining WAM for static pools or the longest remaining cohort term for dynamic WAC. Shorter pools drop points beyond maturity and split the widest gaps until ten distinct whole months are selected, or all remaining months if fewer than ten.

In **Simulation & save**, enter custom tenors in months (M) or years (Y). Bare numbers are years. Clear the field to omit key rates. **Use default DV01 ladder** restores automatic selection and enables effective risk. Existing saved configurations retain their keys. Each tenor adds two repricings. Subannual swap hedge DV01 uses a single fixed payment at maturity.

## Monte Carlo paths

In **Run analysis**, leave **Monte Carlo paths and 5th–95th percentile bands** checked and run at least one calculation. The charts below the results use an additional simulation with the last successful calculation’s settings and OAS. They remain in the session. Open **Simulation paths** to change the display horizon or rerun with another path count.

The boundaries are pointwise percentiles across simulated paths at each month. A single path may move outside them. The interval describes simulated outcomes and does not measure estimation error in the fair price.

### Discounted P&L distribution

For a long position, each simulated lifetime P&L is (discounted path value per 100 − entry price) × current face / 100. Run Analysis defaults to the configured quote if available, otherwise the model price. Change entry price or face to recompute the histogram without changing OAS. Loss frequency counts negative paths. The worst 5% average weights the boundary observation fractionally. These pricing-model outcomes exclude financing and hedges and do not represent a one-day trading loss forecast.

## Inspect loaded models in Build configuration

- **Security** plots explicit dynamic WAC cohorts by note rate. Switch the vertical axis between balance share, remaining term and age.
- **Curve** plots continuously compounded zero rates through 30 years. Use **Preview zero rates** after editing quotes.
- **Rate model** shows model-implied ATM normal volatility by expiry for 2Y, 5Y and 10Y swaps on the current curve. Newly saved named calibrations also display the original quoted and fitted nodes and RMSE when loaded by name. This comparison stays fixed. Older entries and standalone pricing configurations retain the pricing parameters without the original chart data.
- **Prepayment** compares fully seasoned CPR with the first projected month's response. Each point varies the mortgage rate relative to pool WAC. For dynamic WAC, each cohort uses its own note rate, age and burnout. The chart averages CPR by current balance. PSA and constant CPR show speeds by age instead.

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
dotnet test Qmbs.slnx -c Debug --filter "Category!=Database"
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

### Pool manager

Open [Pool manager](http://localhost:5285/pools) to define the collateral separately from the
market, deal price and simulation settings. **Copy current ticket** is the fastest way to try
the illustrative UMBS30-5.5 example. Check the agency, program, original term and month.
The copy uses the current balance with factor one and infers term from WAM plus WALA.
The program assumes the standard 24, 14 or 19 day payment delay. Save only after previewing.

For a new pool use **Create pool**. The ID updates automatically from the program, term,
coupon and applicable loan filters. Clear a custom ID to resume automatic naming.
Duplicates receive a numeric suffix. Saved IDs stay fixed across revisions. The optional CUSIP is a label.

- **Manual disclosure** uses the original face times the current factor. Enter the actual
  investor coupon, WAC, WAM, WALA and any initial burnout from your own source.
- **Loan database proxy** uses the selected agency, first-payment vintage, original term,
  note-rate bounds and performance month. Set a coupon or leave it empty to subtract the
  fee strip from WAC. Leave **Pool month** blank to preview the latest month with
  eligible loans for your exact filters. The preview fixes that month before saving.
  An explicit month is never replaced automatically. Click **Use latest active month**
  and preview again to reset it. Check completeness before pricing, since a partial
  import can still contain active loans. Paid-off loans and loans
  over three months delinquent are excluded. A Ginnie program selection controls the
  payment delay only. The cohort does not establish actual security membership.

Click **Save to database** to validate and persist the pool in the displayed SQLite file.
**Preview pool** is optional and does not save. The confirmation shows the ID, revision and
month read back from the catalogue. To recover a revision after restarting, use **Saved pool**
and **Load saved pool** in the builder’s Security step with the same SQLite file.
Use **Save ticket as pool** to open an editable manual copy of current ticket collateral. Select a saved pool to **Edit**, **Duplicate**,
or **Refresh from DB** for a new loan performance month. Every save appends a revision
to SQLite in `pool_revision`. Select any entry in **Snapshot history** to reuse its frozen
balance and characteristics. **Export definition** and **Import pool definition** transfer
the input assumptions only. Imported filters are evaluated against the destination database.

Under **Price this snapshot**, select a valuation date on or after month end. Changing this
date alone leaves the collateral fixed. Pass-throughs and strips open the same builder. Review the retained market and model settings.
The prior quote and position are cleared. For a loan proxy, **Prepayment → Calibrate a new model → Historical S-curve · monthly CPR → Load pool history**
reads current performance rows through the snapshot month for an optional S-curve fit.
To preserve the fitted parameters as well, export the resulting request.

### Pricing example for a trader

1. **Security**. Select a saved pool and its revision. Click **Load saved pool** and confirm the valuation date.
2. **Curve**. Load a saved curve or enter a flat rate for an illustrative run. Preview zero rates.
   For historical work, load FRED from the database and check the observation dates.
   Copy the quotes and mortgage spread for editing to remove the live market link.
3. **Rate model**. Choose **Use a saved calibration** and load the model by name, or **Calibrate a new model**.
   - **Quotes**. Choose named quotes, a dated source snapshot, a rolling estimate, an import or synthetic test data. Apply the selection, check coverage and click **Next · Model**.
   - **Model**. Choose Hull–White 1F or Hull–White 2F (G2++), select the parameters to estimate and review starting values. Click **Next · Fit**.
   - **Fit**. Click the fit button and compare quoted and fitted normal volatilities. Review RMSE and quote errors in basis points. Return to Quotes or Model to change assumptions and fit again.
   - **Save**. Name the fit and click **Save and use calibration**. The builder uses the saved fixed parameters. **Advanced · enter fixed parameters** also permits manual values. The separate Short rates workspace saves a version without changing the builder.
4. **Prepayment**. **Load from database** lets you load a named model or import the model alone from a combined version. For **Calibrate a new model**, choose a method first.
   - **User-defined S-curve**. Enter turnover, refi maximum, midpoint, slope, ramp, burnout and seasonality. Click **Review model**.
   - **Historical S-curve · monthly CPR**. Select a loan-backed reference pool, load history, fit and inspect the response and history charts. Click **Review fitted S-curve**.
   - **Historical S-curve · loan-level fit**. Select fitted parameters, buckets and holdout months. Run **Calibrate**. Pricing requires convergence and zero incentive lag.
   - **PSA benchmark** and **Constant CPR** take a single speed assumption.

   Review the parameters and click **Save and use calibration**. The reference pool is only used for estimation. The pricing pool remains unchanged.
   For seasoned loans, check **Prior refinancing exposure**. The cohort preview replays
   monthly PMMS against active loans when history is complete. For a disclosed pool,
   **Estimate from WAC and PMMS** uses current WAC and WALA as proxies, summing
   positive monthly rate differences divided by 12 over the prior WALA months.
   Enter a manual estimate in rate-years to override this. Zero resets burnout.
   For a version with hold-out diagnostics use the data workflow below.
5. **Simulation & save**. Enter an offer of `100-16` (100 + 16/32 = 100.50), comparable OAS of 120 bp and position face of $10 million. A blank position uses the whole pool. Enable effective risk and enter key rates for hedging. Save the configuration.
6. **Run analysis**. Select the saved name, check **Implied OAS and relative value** and click **Run selected**. The implied OAS and fair price depend on the selected pool, market and prepayment assumptions.
   Scenario and hedge sizes use position face. Open **Saved inputs & results** to inspect the stored inputs and results.

For a **specified pool**, use its agency disclosure. Start a new pool with its number or CUSIP,
program, original balance and current factor. Enter disclosed WAC, pass-through coupon, WAM
and WALA after replacing the collateral. The identifier is a local label. For a **representative
pool**, use agency, first-payment vintage, original term and performance month. Preview and
apply the cohort to populate current balance and weighted characteristics. The investor coupon
defaults to WAC less the assumed fee strip unless supplied. WAL is projected from principal
cash flows. These valuations exclude TBA allocation, delivery economics and settlement invoices.

### Locate implied OAS

In builder step 5, set **Market price**. Enter the dealer offer, for example 100-16 (100.50). Supply an independent comparable spread. Save the configuration and open **Choose analysis**. Check **Implied OAS and relative value**, click **Run selected** and read the implied OAS under **Offer**. In **Pricer → Quote**, add the security and enter a decimal price, then click **Price**. The OAS tile says **solved from price** when the model inferred the spread. Without a price the spread is an assumption.

### Choose the S-curve components

In **Prepayment**, load a saved S-curve or choose a new S-curve method. **Use** switches each effect on for pricing. **Fit** chooses which enabled groups history estimates. Leave Fit unchecked to keep a value fixed. Edits to a loaded model affect the draft only. Save a new named calibration to reuse the changes.

- Turnover sets the base CPR. Seasonality scales turnover using typical or fitted January–December factors.
- Refinancing adds the incentive response. Its maximum, midpoint and slope fit together. Burnout reduces this response after prior refinancing opportunities. Enabling burnout from zero starts β at 15, an editable assumption.
- Seasoning ramps both speeds with loan age. Turning it off applies the full response immediately.
- Monthly CPR can fit turnover and refinancing. It uses fixed seasoning and seasonality and omits burnout from the historical fit. Pricing still uses enabled burnout. Loan-level calibration can estimate all five groups.

Pool Manager and the pool history loader show an animated progress bar while reading data. The database does not provide a completion percentage.

### Check the S-curve before applying it

The Current inputs label **refinance** identifies the model family. The volatility quote count belongs to rate calibration. To fit borrower behaviour open **Prepayment → Calibrate a new model → Historical S-curve · monthly CPR → Load pool history → Fit S-curve to history** for a saved database pool. At least four completed months with positive opening balance and known incentive are required. For a June 30 valuation the last eligible month is May.

- **Refinancing response** shows the starting and fitted curves for fully seasoned loans with neutral seasonality. Vertical lines bracket the observed incentives. The fit is less informative outside that range.
- **Monthly prepayments** compares realized annualized CPR with predictions using historical incentives, ages and seasonal factors. The historical approximation omits burnout. Dynamic WAC pricing applies the same fitted function separately to each group using its own exposure.
- **Review fitted S-curve** previews turnover, refinancing maximum, midpoint and slope. Verify these fields before saving. See pages 14–15 of the [frontend guide](docs/QMBS_Frontend_Guide.pdf).

### Reproduce the scenario comparison

**Simulation & save → Prepayment risk speed** takes a multiplier m greater than one. The three guided runs use u = 1/m, 1 and m. For 1.25 these are 0.80, 1.00 and 1.25. At each speed the engine holds base OAS fixed and recomputes the cash flows.

```text
turnover(u) = min(0.99, u × turnover)
refiMax(u)  = min(0.99, u × refiMax)
1Y CPR(u)   = 1 − (1 − sum(prepayments) / sum(exposed principal))^12
P&L(u)      = position face × [price(u) − price(1)] / 100
```

The sums pool paths and up to 12 months. Exposure is opening principal less scheduled principal. For instance, 6.50% turnover and 40% refi maximum become 8.125% and 50% at 1.25×. A hypothetical change from 101.20 to 100.90 on $10 million face produces −$30,000. For a wider scan, enter `0.5:2:0.25` in **Risk & scenarios → Speed multipliers**.

**Interest rate risk** uses shifts of −h, 0 and +h bp. Rebuild the market at each shifted zero curve, reproject cash flows and subtract the zero-shift price. The simulation risk shift controls duration and convexity independently.

### Save, repeat and compare pricing runs

**Simulation & save → Save configuration** stores a named copy without
running Monte Carlo. The earlier step check marks record progress in the current session.
Successful analyses automatically append a completed record to the active SQLite
database. If the write fails, the valuation stays on screen with a warning.

1. Open **Saved inputs & results**, search by name, pool ID, model or date, then click **View**.
2. **Choose analysis** opens the saved configuration. For a completed record, **Run again** repeats the original valuation and compares results. Calibration runs again if enabled. To keep fitted parameters fixed,
   edit a copy, fit and click **Save and use calibration** in Rate model.
3. **Duplicate run** creates a configuration without results. **Edit a copy** replaces
   the builder draft. Edit one assumption, save, then run again. Other stored records remain unchanged.
4. To compare existing records, click **View** on the first and **Compare** on the second.
   The difference is first minus second. Relative value reports fair price at the input OAS
   and base risk at the offer-implied OAS. For multi-security structures, the summary shows the
   first quoted security. See **All securities** or the full JSON for the other securities.
5. **Export request JSON** downloads standalone pricing inputs for Request JSON or the CLI.
   **Export full JSON** also includes the guided question, position, source observations,
   calibration results and valuation outputs when present. This archive has a different schema.
6. **Delete run** requires confirmation. It removes one record, leaving its copies and source data intact.

The archive stores resolved Treasury quotes, mortgage spread and collateral groups so refreshing
the market database does not silently change a replay. Use **Load FRED from database** and select
new swaption quotes explicitly to reprice at another date. Future model or numerical changes
can affect recalculated results. The original report remains available.

```sql
SELECT id, created_utc, name, as_of, pool, model, dynamic_wac, mode, completed,
       price, 10000 * oas AS base_oas_bp,
       json_extract(payload, '$.inputs.sources.pool.definition.program') AS source_program
FROM pricing_run ORDER BY id DESC LIMIT 25;
```

### Compare a price with a public market benchmark

For a generic UMBS 30-year 5.5% pass-through, use the corresponding row on the
[Mortgage News Daily MBS dashboard](https://www.mortgagenewsdaily.com/mbs).
Record the delayed quote and timestamp together. For example, 96-24 means 96 + 24/32 = 96.75 per 100.
In the configuration builder, set the same valuation date, enter the quote under **Trade terms → Market price**
and use an independently estimated **Comparable OAS**. Align the curve, swaption panel and collateral
with that date. Save the configuration, run **Implied OAS and relative value** and calculate (fair price − market price) × 32 for the difference in ticks.
Solving for OAS from that same price and feeding it back into the valuation only checks the spread solver.

A generic TBA is a rough check. For a specific pool, match the CUSIP, current factor, coupon, payment delay,
settlement and accrued interest convention. A public fund holding such as an
[iShares MBB portfolio row](https://www.ishares.com/us/products/239465/ishares-mb)
can provide a dated reference valuation. Use the individual holding, separate from the ETF share price.


### Database workflow

Open [Loan data](http://localhost:5285/data). Keep the same browser tab so the workspace retains the
current draft. Choose the pool and valuation date in **Security** before loading market inputs.

| Order | Screen and action | Check before continuing |
|---|---|---|
| 1 | **Database → Open** or **Create database** | Confirm the path matches `QMBS_DB`. |
| 2 | **Get data into the database → Freddie Mac / Fannie Mae files**. Enter the download location, **Scan**, select origination and performance files, then **Import**. | Review counts and rejected rows. A pending import blocks version creation. Re-import the interrupted file. |
| 3 | **Market data (FRED)**. Set **From** to 2020-01-01, leave **Series** blank for all defaults and click **Fetch from FRED**. | PMMS history must cover fitting and the collateral month. Treasury and PMMS observations must also cover valuation. |
| 4 | **Cohort**. Select FRE, **Vintage from** 2021 and **Pool as of** 2024-05. Click **Analyze cohort**. | Compare active count, WAC, WAM, WALA and historical speeds. Set **Original term** to 360 months to match the CLI example. |
| 5 | **Prepare, calibrate and save pricing version**. Set **Training from** 2021-02, **Hold-out months** 6, leave extra fit groups unchecked and click **Prepare & calibrate**. | Record the saved ID. Review fit diagnostics before selecting it. The web fit starts from the active refinance settings. CLI `data prepare` starts from the defaults in section 4. |
| 6 | **Treasury curve and mortgage spread**. Select 2024-06-28, **Load**, then **Use this market in the pricer**. | Check the 10Y zero and PMMS. This sets valuation and the database curve. Valuation must be on or after the saved pool month end. |
| 7 | **Saved collateral and prepayment versions → Refresh versions**. Match the cohort, month and ID prefix. Click **Use version in pricer**. | Confirm the pass-through, balance, coupon, fitted parameters and cleared quote. **Use as collateral in the pricer** alone only copies pool terms. |
| 8 | **Pricer**. Select **Hull–White 1F**, set κ to 0.03 and σ to 90 bp/√year, and choose **Fixed parameters · no fit** under **Swaption quote source**. Set **OAS for unquoted securities** to 0 bp and click **Price**. | Compare with section 5.1 after matching inputs, path count and seed. For a spread solve enter the matching market price per 100 and reprice. |
| 9 | **Request JSON → Revert to current → Download** to export the live deal. | Reverting discards unapplied text edits. If you edited the JSON, click **Apply** first. Save the request, version ID, database snapshot and results together. |

### Which calibration button should I use?

- **Fit S-curve to history** is an exploratory fit to aggregate monthly CPR. Use it to inspect incentive coverage.
- **Calibrate the prepayment model to history** exposes grouped loan-month diagnostics and parameter choices.
  A converged zero-lag model can be transferred to the pricer.
- **Prepare & calibrate** saves the collateral and fitted prepayment model together. Use this route for the
  reproducible workflow above. A saved version leaves the valuation curve and rate model under your control.
- **Calibrate to swaptions** in Pricer controls the market volatility fit performed when you price.

### Optional volatility refresh

1. In **Pricer**, select the rate model first. For an isolated recovery exercise choose **Swaption quote source → Synthetic · model test → Generate and use 20 test quotes**.
   This replaces the quotes using the current curve and selected model. Save any manual panel first.
2. Set the valuation date first. The FRED curve and PMMS lookup use observations through that date.
   In **Swaption quote source**, select **CME Swap Data Repository · CSV or ZIP** or **DTCC**.
   The report defaults to the earlier of valuation and today UTC. Choose an earlier business day if needed.
   Click **Download rates report**, then **Choose CSV or ZIP to preview** and select the CSV or the original ZIP. The report date must match the trades’ UTC execution date.
   For CME, the [rates directory](https://www.cmegroup.com/ftp/sdr/rates/) lists files by year and month.
   Inspect the matched pairs, then click **Save estimated snapshot**. Both sources use the paired-premium
   estimate described below. A missing report, unsupported layout or no matching pairs produces no surface.
   For the CLI, use `qmbs cme-sdr input.json RT.IRS.20260630.csv.zip > fitted-input.json` with a
   2026-06-30 valuation date. The command attaches estimated quotes. Run calibration separately.
   For more recent observations, **Import dated JSON** or configure `Qmbs__SwaptionFeed` with a direct
   HTTPS JSON endpoint, restart the server and choose **Update from feed**. The
   [code guide, section 16.10](docs/qmbs_code_guide.pdf) shows the payload.
3. Under **Saved snapshots**, check the date and source, then **Inspect quotes → Use in Pricer** (Loan data) or **Use … quotes for calibration** (Rate model).
   Downloading alone leaves the deal unchanged. Application sets the calibration panel and mode, keeping
   the existing curve and valuation date. Future quotes are rejected. Older quotes can still be stale.
4. Return to **Pricer**, verify **Calibrate to swaptions**, click **Price** and read **Vol calibration**.
   Look for systematic errors by expiry or tenor. For a comparison use the same snapshot in both models.
   Replacing the grid separately in each model gives two different recovery exercises.

### Rolling DTCC lookback

1. Set the valuation date and curve. In **Rate model → Swaption quote source** select **DTCC · rolling lookback**.
2. Start with **20 weekdays**, a **5-weekday half-life** and **15 minimum distinct nodes**.
   The most recent weekday on or before valuation has age zero. Weekends are skipped. Weekday holidays
   and missing reports count toward age. A five-weekday-old quote has half the weight of today's quote.
3. Choose **Download missing days and preview** to cache available daily estimates or **Preview saved days only**
   for an offline run. **Daily reports** explains missing dates and shows retained versus available nodes.
4. Review the weighted quotes. For each expiry duration and tenor the most recent observation wins.
   Historical durations stay fixed. There is no interpolation. When coverage is sufficient, click
   **Save rolling snapshot → Use … quotes for calibration**. On the Data page use **Use in Pricer**.
5. Choose the fit parameters and click **Fit**. Both models use weighted squared errors. Review weighted
   RMSE and parameter bounds. Rebuild after a valuation date change. A rolling surface mixes market dates.
   For the 18 December 2026 example, compare the 35-node rolling snapshot against the four same-day nodes.

### Reading the CME report

Read **fisn** first. In RT.IRS.20261218.csv the first trade is a EUR fixed-floating swap.
**effectiveDate** and **expirationDate** are its start and end dates. **leg1NotionalAmount** is
600 million EUR, **leg1FixedRate** is 0.02918 (2.918%) and **upiUnderlierName** identifies EURIBOR.
For a European swaption, **expirationDate** is the option expiry and **underlierExpirationDate**
is the underlying swap maturity. The difference approximates swap tenor. **optionStrikePrice** and
**optionPremiumAmount** supply strike and premium. All 20 rows in this file lack a premium.

### How to obtain historical quotes for free

The [DTCC public dashboard](https://pddata.dtcc.com/ppd/index.html) provides transaction reports.
A report date is not a guarantee of usable quotes. There is no complete free closing surface built into QMBS.

1. Open **Loan data → USD swaption calibration → Swaption quote source → DTCC · historical trade estimates**.
   Select a UTC business date. **Download rates report** links to the original public file. For example,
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

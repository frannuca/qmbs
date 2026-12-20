# qmbs — agency MBS pricer

Monte Carlo pricing and risk for agency mortgage-backed securities: pass-throughs, IO/PO strips and CMOs
(sequential, PAC/support). .NET 10 for the domain model and orchestration; a C++ kernel (CMake, C ABI) for the
hot loops; Jupyter notebooks for research. The methodology follows `docs/MBS_Theory.pdf`; see
[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) for a short design overview and
[`docs/qmbs_code_guide.pdf`](docs/qmbs_code_guide.pdf) for the full code guide (LaTeX source in `docs/latex/`,
rebuild with `scripts/docs.sh`).

## Quick start

```bash
scripts/build.sh                                   # native kernel + .NET + all tests
Q="dotnet src/Qmbs.Cli/bin/Release/net10.0/qmbs.dll"
$Q price     examples/umbs30_hullwhite.json        # OAS, Z-spread, option cost, eff./key-rate durations
$Q profile   examples/toy_vasicek.json --shifts -200:400:50   # reproduces the Sec. 12 table
$Q cashflows examples/umbs30_hullwhite.json --psa 150 --price 100.5
$Q calibrate examples/umbs30_hullwhite.json        # Hull–White fit to swaption vols
$Q bench     examples/toy_vasicek.json --paths 20000           # native vs managed speed and parity
$Q data help                                       # loan database: import agency files, FRED, cohorts, speeds
scripts/notebooks.sh                               # JupyterLab on notebooks/
scripts/docs.sh                                    # rebuild docs/qmbs_code_guide.pdf (needs LuaLaTeX)
```

Add `--json` to any command for machine-readable output (that is how the notebooks drive the pricer).

Requirements: .NET SDK 10, CMake ≥ 3.20, a C++20 compiler, Python ≥ 3.12 for the notebooks.
On macOS, if Xcode is installed but its license is not accepted, `scripts/build.sh` falls back to the
Command Line Tools automatically.

## Learning the code: tutorial tests

The tutorial tests walk through the methodology in the order of the theory notes. Each test class (or C++
executable) is named after the concept it teaches, and its steps are small true statements you can run, step through in
a debugger, break and fix.

- **.NET:** 18 concepts in [`tests/Qmbs.Tests/Tutorial/`](tests/Qmbs.Tests/Tutorial/README.md). They run from
  `DiscountingAndPresentValue` and `LevelPaymentMortgage` through `RefinancingSCurve`, `ShortRateModels`,
  `MonteCarloPricing`, `OptionAdjustedSpread`, `NegativeConvexityAndEffectiveRisk` and `CmoWaterfall`, then on to
  `WorkedExampleSection12`, `LoanDataToPricing` and `ManagedAndNativeKernels`.
- **C++:** 9 concepts in [`native/tests/tutorial/`](native/tests/tutorial/README.md): random numbers, inverse-normal
  sampling, the OU short rate, amortization, the S-curve, the cash-flow recursion, discounting, Monte Carlo error and
  the C ABI.

```bash
dotnet test Qmbs.slnx --filter "FullyQualifiedName~Tutorial"                      # all .NET concepts
dotnet test Qmbs.slnx --filter "FullyQualifiedName~Tutorial.RefinancingSCurve"    # one concept
ctest --test-dir native/build -R tutorial --output-on-failure                     # all C++ concepts
native/build/tutorial_05_prepayment_s_curve                                       # one, with its step list
```

## Layout

| Path | What |
|---|---|
| `Qmbs.slnx` | .NET solution (XML `slnx` format) |
| `src/Qmbs.Core` | Guards, normal distribution (Cody erfc, AS241 inverse), xoshiro256** RNG, day counts, tenors |
| `src/Qmbs.Solvers` | Brent, safeguarded Newton, bisection, bracketing, Brent minimizer, Nelder–Mead |
| `src/Qmbs.MarketData` | Discount curves, interpolation, parallel/key-rate shifts, deposit/swap bootstrapper, swaption quotes |
| `src/Qmbs.Models` | Hull–White 1F (exact discrete curve fit, Jamshidian swaptions, calibration), Vasicek toy, mortgage-rate map |
| `src/Qmbs.Prepayment` | PSA, constant CPR, refinance S-curve with seasoning, seasonality and burnout |
| `src/Qmbs.Kernels` | `IMbsKernel` contract, managed reference kernel, P/Invoke binding to the native kernel, factory |
| `src/Qmbs.Instruments` | Pools, static projector, pass-through, IO/PO, CMO waterfall (sequential, PAC, support, residual) |
| `src/Qmbs.Pricing` | Monte Carlo engine, OAS / Z-spread / option cost, effective and key-rate risk, static yield analytics |
| `src/Qmbs.Data` | Loan data collection: Freddie Mac / Fannie Mae loan-level parsers, FRED collector, SQLite store, cohort pools, historical speeds, Treasury curve |
| `src/Qmbs.Cli` | `qmbs` command-line tool, JSON request schema, `qmbs data` commands |
| `tests/Qmbs.Tests` | xUnit: theorems of the notes as tests, solvers, curves, models, kernel parity, pricing invariants; `Tutorial/` is a step-by-step learning path |
| `native/` | C++ kernel: `include/qmbs/kernel.h` (C ABI), `src/`, `tests/` (ctest + bench, `tutorial/`), `CMakeLists.txt` |
| `notebooks/` | Research notebooks and `qmbs_nb.py` (CLI driver + ctypes kernel binding) |
| `examples/` | Request files (all market data is illustrative) |
| `docs/` | `MBS_Theory.pdf` (theory notes), `qmbs_code_guide.pdf` (code guide) + `latex/` source, `ARCHITECTURE.md` |

## Loan data (SQLite)

`Qmbs.Data` collects public US agency mortgage data into a local SQLite database (default `data/qmbs.db`,
git-ignored; override with `--db` or `QMBS_DB`) and turns it into pricing inputs.

| Source | How it gets in | Used for |
|---|---|---|
| Freddie Mac Single-Family Loan-Level Dataset (origination + monthly servicing; full or 50k-loan sample) | Download after free registration at freddiemac.com, then `qmbs data import` | Loans, monthly balances, payoffs |
| Fannie Mae Single-Family Loan Performance Data (quarterly `YYYYQn.csv`) | Download after free registration (Data Dynamics), then `qmbs data import` | Same |
| FRED: Treasury CMT curve `DGS1MO`…`DGS30`, PMMS `MORTGAGE30US`/`MORTGAGE15US` | `qmbs data fetch-market` (public CSV, or the JSON API with `--api-key`/`FRED_API_KEY`), or import a FRED CSV downloaded by hand | Discount curve, mortgage-rate spread, refinance incentive |

```bash
$Q data init
$Q data import ~/Downloads/sample_2021.zip ~/Downloads/fannie/        # files, folders or the agencies' zips
$Q data fetch-market --from 2020-01-01
$Q data summary
$Q data pool   --agency FRE --vintage 2021 --rate 0.0275:0.03125 --as-of 2024-05   # → "collateral" JSON block
$Q data speeds --agency FRE --vintage 2021 --rate 0.0275:0.03125 --from 2021-06      # CPR, WAC, PMMS, incentive
$Q data curve  --date 2024-06-28                                                     # bootstrapped CMT curve
$Q price examples/db_cohort.json        # curve, mortgage spread and collateral all read from the database
```

- **Idempotent imports.** Each file is logged by name and SHA-256, so re-running `import` on a downloads
  folder only loads new files. Loans and loan-months are upserted.
- **Import order.** Freddie origination files are imported before servicing files.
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
   - `q.NativeKernel()`: the C++ kernel directly, on numpy arrays.
4. **After code changes.**
   - C# edits are picked up automatically: `q.run` rebuilds the CLI when sources change.
   - C++ edits need a rebuild (`scripts/build.sh`), and then a Jupyter kernel restart before using
     `q.NativeKernel`.

Section 2 of the [code guide](docs/qmbs_code_guide.pdf) walks through compiling, using the notebooks and how the
pieces connect, including a file-by-file trace of one valuation.


| Notebook | Content |
|---|---|
| `01_cashflows_prepayment` | PSA, S-curve, static cash flows vs speed, WAL/interest checks, yield & duration |
| `02_negative_convexity` | Section 12 reproduced vs the paper's table; effective duration/convexity vs rates; MC error and antithetics |
| `03_oas_and_risk` | Calibration fit, OAS/Z/option cost, KRDs, OAS vs price, vol sensitivity, constant-OAS price profile |
| `04_native_kernel` | ctypes access to the C++ kernel: parity, path fans, throughput, S-curve parameter sweep, burnout |
| `05_cmo_structures` | Sequential paydown, PAC band stability, where the negative convexity ends up |

## Status and limitations

What is covered and tested is listed in `docs/ARCHITECTURE.md`. Not yet implemented: settlement-date accrued
interest / clean–dirty conversion, TBA/dollar-roll analytics, Z-accrual and floater/inverse-floater tranches,
multi-cohort pools, credit/default modelling for non-agency deals, and automatic fitting of the S-curve to the
historical speeds in the loan database (`qmbs data speeds` provides the data; the parameters are still inputs).
Ginnie Mae, PoolTalk pool-level and HMDA data are not collected yet. Market data in `examples/` is illustrative only.

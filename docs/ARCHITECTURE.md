# Architecture and methodology

Start with the [methodology learning plan](METHODOLOGY.md) for worked examples and the [production review](PRODUCTION_REVIEW.md) for migration and validation. Use this map to locate the implementation at each stage.

## Reading the model alongside the UI

Both PDFs open with the [eight-stage learning path](latex/learning_path.tex) on pages 2–8. Use the [code guide](qmbs_code_guide.pdf), Section 16 for screen inputs and the [theory guide](MBS_Theory.pdf), Section 13 for structural prepayment calibration. The five numerical supplements follow the glossary.

| Question | Theory | Code guide | Implementation |
|---|---|---|---|
| Where does the first payment come from? | A | 16.1, 16.3 | [Monthly recursion](../src/Qmbs.Kernels/ManagedKernel.cs) |
| How do quotes determine rates? | B | 16.2 | [Hull–White](../src/Qmbs.Models/HullWhiteModel.cs) |
| What does the historical fit measure? | C | 16.7 | [Fit and aggregation](../src/Qmbs.Desk/PrepaymentHistory.cs) |
| How do I reconcile price and sensitivity? | D | 16.4–16.6 | [Valuation](../src/Qmbs.Pricing/Valuation.cs) |
| How do I calibrate several expiries and tenors? | E, 14 | 8.7, 16.9 | [ATM normal volatility fit](../src/Qmbs.Models/HullWhiteCalibrator.cs) |
| How do I refresh USD quotes? | 14 | 16.10 | [Download and store](../src/Qmbs.Data/Sources/SwaptionSurface.cs) · [Apply in Pricer](../src/Qmbs.Web/Components/Shared/SwaptionData.razor) |
| How do paired trades become normal vol estimates? | 14.8–14.10 | 16.13–16.15 | [DTCC report filters and inversion](../src/Qmbs.Data/Sources/DtccSwaptions.cs) · [Mode selection](../src/Qmbs.Requests/CalibrationPanels.cs) |
| Which loans enter each calculation? | 13, 15 | 16.11–16.12 | [Records](../src/Qmbs.Data/Records.cs) · [Filter](../src/Qmbs.Data/Analytics/CohortFilter.cs) · [Pool](../src/Qmbs.Data/Analytics/CohortPoolBuilder.cs) |

The default UMBS request supplies a 10-year tenor slice. Section 8.7 gives a multi-tenor JSON example. Each observed ATM node contributes one squared normal-volatility error. The fitted parameters are common across nodes. A direct volatility scan scales Hull–White σ or both G2++ volatilities without refitting market quotes. The G2++ all-parameter calibration requires multiple tenors and expiries.

### Rebuilding the guides

Run `bash scripts/docs.sh` from the repository root for the code guide. The [desk reference](latex/desk_reference.tex) and [surface example](latex/vol_surface.tex) are included at build time.
For the theory guide, install pypdf and run the following from the repository root. The assembler recompiles the five modelling notes with continuous page numbers and adds bookmarks. Rebuild both PDFs after changing the shared learning path.

```bash
cd docs/latex
mkdir -p build
latexmk -pdf -interaction=nonstopmode -halt-on-error -outdir=build mbs_theory.tex
python3 assemble_theory.py
```

## Dependency graph

```
Qmbs.Core ◄── Qmbs.Solvers ◄── Qmbs.MarketData ◄── Qmbs.Models ──┐
    ▲                                                ▲            │
    ├──────────── Qmbs.Kernels ◄─────────────────────┘            │
    │                 ▲   ▲                                       │
    │   Qmbs.Prepayment   Qmbs.Instruments ◄── Qmbs.Pricing ◄─────┘ ◄── Qmbs.Cli
    │                                                 (all)
Qmbs.Requests (JSON schema + mapping) ◄── Qmbs.Cli, Qmbs.Desk ◄── Qmbs.Web (Blazor Server)
notebooks/qmbs_nb.py ── CLI (--json) ──► Qmbs.Cli;  ── pythonnet (in-process) ──► Qmbs.Kernels.ManagedKernel

Qmbs.Data (SQLite: loans, loan-months, market series) ──► Qmbs.MarketData, Qmbs.Instruments; used by Requests, Desk, Web and CLI
```

`Qmbs.Kernels` is the boundary between modelling and computation: models compile themselves into plain specs
(`PoolSpec`, `RatePathSpec`, `PrepaymentSpec`, `SimulationSpec`), and a kernel turns specs into path matrices.
The kernel knows nothing about curves, calibration or securities.

## Loan data

`Qmbs.Data` is an input adapter and sits beside the pricing stack, not inside it. Requests, Desk, Web and CLI use the adapter. The numerical pricer receives domain objects.
- `LoanDataCollector` imports agency files, with Freddie, Fannie and Ginnie v2.0 layouts in `Sources/`.
- `FredCollector` downloads market series.
- `LoanDatabase` and `LoanWriter` wrap SQLite with batched upserts.
- `Analytics/` turns stored data into domain objects: `CohortPoolBuilder` produces a `MortgagePool`,
  `DatabaseMarket` produces a `ZeroCurve` and the mortgage spread, and `PrepaymentSpeeds` computes historical
  SMM/CPR versus refinance incentive.

Requests opt in with `"database"` and the `fromDatabase` fields (`examples/db_cohort.json`).

## Front ends

The CLI, the web app and the notebooks all go through `RequestMapper.Build` (`Qmbs.Requests`), so a request file
means the same thing everywhere. `Qmbs.Desk` adds what a desk asks of a valued deal (`PricedDeal`): scenario scans
that re-simulate with the deal's seed and hold each security at its base OAS, path statistics, the coupon stack, the
price/yield table, hedge notionals, rule-based notes, and the empirical S-curve with a regularized least-squares fit
to cohort history. `Qmbs.Web` is a thin Blazor Server UI over it: one `Workspace` per browser circuit holds the
editable request, the last valuation and the analyses run on it; work runs on the thread pool; charts are inline SVG.

## Valuation pipeline

1. **Curve** — `ZeroCurve` from zero rates or `CurveBootstrapper` (deposits + par swaps, Brent per pillar).
2. **Rate model** — `HullWhiteModel` (κ, σ) optionally calibrated to ATM swaption normal vols
   (Jamshidian + Bachelier, Brent or Nelder–Mead). Discretized on a monthly grid with
   r_i = α_i + x_i, x an exact OU process, and α chosen so that E[exp(−Σ r_j Δt)] = P(0,t_i) *exactly* in
   discrete time (`BuildPathSpec`). The mortgage rate is affine in x: the model's 10-year zero yield + spread.
   The [G2++ alternative](../src/Qmbs.Models/G2Model.cs) adds a correlated OU factor with its own reversion and volatility. Both factors enter discounting and the mortgage proxy. See [G2 calibration](../src/Qmbs.Models/G2Calibration.cs) for ATM normal pricing and the parameter constraints.
3. **Simulation** — kernel fuses rate paths with the pool recursion of Sec. 4.5 (payment recomputed on the
   current balance; SMM from the CPR model; burnout state accumulated per path).
4. **Allocation** — `ICashflowStructure` splits collateral cash flows into securities (pass-through, IO/PO, CMO).
5. **Discounting** — kernel discounts each path at short rate + spread, with the investor payment delay.
6. **Analytics** — OAS (Brent on fixed paths), Z-spread on the σ = 0 path, option cost, effective
   duration/convexity and key-rate durations by re-simulating shifted curves with common random numbers.

**Scenario convention.** CLI profile, desk rate shocks and effective risk all hold each quoted security at its own unshifted OAS. The request spread applies to unquoted securities. Follow the [zero-shock check](METHODOLOGY.md) before comparing prices.

## Theory-to-code map

| Notes | Code | Test |
|---|---|---|
| Thm 2.2, Cor 2.3, Prop 2.4, Lemma 2.5 | `ManagedKernel.AnnuityFactor`, `StaticCashflowProjector` | `TheoryTests` |
| Prop 4.3, Sec 4.3 (SMM/CPR, PSA) | `PrepaymentMath`, `PsaModel` | `TheoryTests.Smm_cpr_conversion`, `Psa_ramp` |
| Sec 4.4 (S-curve, burnout, seasonality) | `RefinanceModel`, `ManagedKernel.Cpr` | kernel + notebook 04 |
| Sec 4.5 cash-flow recursion | `ManagedKernel.SimulatePath` | `KernelTests` |
| Thm 4.4 survival factor | — | `TheoryTests.Survival_factor_representation` |
| Prop 4.6, 4.8 (principal, WAL) | `StaticCashflowProjector.WeightedAverageLife`, `MonteCarloEngine.WeightedAverageLife` | `TheoryTests` |
| Prop 5.3 negative convexity | `ValuationService` risk | `PricingTests.Mbs_is_negatively_convex…`, notebook 02 |
| Eq. 2 risk-neutral MC price | `MonteCarloEngine` | `PricingTests.Reproduces_worked_example` |
| Prop 7.2 Vasicek/HW moments | `HullWhiteModel`, `VasicekToyModel` | `ModelTests` |
| Prop 8.1, 8.2 MC error, antithetics | `MonteCarloEngine.Estimate` | `PricingTests.Antithetic…`, notebook 02 |
| Sec 8.3 effective duration/convexity | `ValuationService.AddRisk` | `Key_rate_durations_sum_to_effective_duration` |
| Def 9.2–9.4, Thm 9.6 (Z, OAS, option cost) | `MonteCarloEngine.SolveSpread`, `ValuationService` | `Oas_round_trip`, `Option_cost_is_positive` |
| Prop 10.1 IO/PO | `StrippedMbs` | `TheoryTests.Po_gains…`, `Strips_sum_to_pass_through` |
| Sec 11, Remark 11.1 CMOs | `CmoDeal` | `Cmo_conserves_cash_flows`, `Pac_schedule_holds_inside_band` |
| Sec 12 worked example | `examples/toy_vasicek.json` | `Reproduces_worked_example`, notebook 02 |

Every row also has a tutorial version, written as a learning path rather than a regression check:
`tests/Qmbs.Tests/Tutorial/` (18 concepts, `--filter FullyQualifiedName~Tutorial`).

## Kernel

* `ManagedKernel` runs both hot loops with `Parallel.For` over paths: simulation (rate path fused with the pool
  recursion) and discounting (called many times per OAS solve on the same paths).
* Every path owns its random stream (xoshiro256** SplitMix64-seeded from (seed, path), antithetic pairs share a
  stream with Z negated) and writes only its own output slots, so results are identical for any thread count
  (`KernelTests`, tutorial `DeterministicParallelKernel`; `qmbs bench` prints the max difference).
* The notebooks load the same assemblies into Python with pythonnet (`qmbs_nb.Kernel`); the array overload of
  `PresentValues` exists for that caller, since spans cannot cross the bridge.
* A C++ kernel behind a C ABI existed until December 2026. It was bit-identical and 1.4–1.9× faster on simulation;
  once the managed discounting loop was parallelized, the remaining gain did not justify a second implementation
  and toolchain, so it was removed.

## Conventions

* Time in years from the valuation date; monthly grid Δt = 1/12; period i pays at t_{i+1}.
* Rates are decimals; continuously compounded on curves. Discounting per period is `Continuous` (exp(−rΔt),
  consistent with the exact curve fit) or `Simple` (1/(1+rΔt), as in the notes).
* Prices per 100 of current face (IO: per 100 of notional); valuation date = settlement date, so no accrued interest.
* First cash-flow period is the calendar month after the valuation date (for seasonality).

### Dynamic WAC mode

`CollateralDto.DynamicWac` opts in; `RequestMapper` maps explicit
`LoanCohortDto` entries or database-built groups into
`MortgagePool.FromCohorts`. The optional immutable cohort list flows
through `PoolSpec`; null preserves the original simulation branch. WAM
remains a descriptive statistic and `ProjectionMonths` is the maximum
cohort maturity. `ManagedKernel` precomputes cohort annuity factors,
simulates one rate path per path index, holds independent balance and
burnout arrays, and writes the summed principal/interest and opening WAC
into the existing row-major path matrices. The OAS solver and allocation
continue to consume aggregate cash flows. Static projections use the same
cohort kernel on a deterministic one-path grid, including PAC schedule
construction. `ValuationReport.MeanWac` and `PathAnalysis.MeanWac` expose
conditional mean opening WAC; the original aggregate mode does not
allocate a WAC path matrix. No changes are needed to the rate model or
discount integration. The synthetic coupon stack explicitly rejects
dynamic collateral rather than silently changing the model.

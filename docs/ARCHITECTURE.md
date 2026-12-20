# Architecture and methodology

## Dependency graph

```
Qmbs.Core ◄── Qmbs.Solvers ◄── Qmbs.MarketData ◄── Qmbs.Models ──┐
    ▲                                                ▲            │
    ├──────────── Qmbs.Kernels ◄─────────────────────┘            │
    │                 ▲   ▲                                       │
    │   Qmbs.Prepayment   Qmbs.Instruments ◄── Qmbs.Pricing ◄─────┘ ◄── Qmbs.Cli
    │                                                 (all)
native/ (C++) ── C ABI ──► Qmbs.Kernels.NativeKernel (P/Invoke)

Qmbs.Data (SQLite: loans, loan-months, market series) ──► Qmbs.MarketData, Qmbs.Instruments; used by Qmbs.Cli
```

`Qmbs.Kernels` is the boundary between modelling and computation: models compile themselves into plain specs
(`PoolSpec`, `RatePathSpec`, `PrepaymentSpec`, `SimulationSpec`), and a kernel turns specs into path matrices.
The kernel knows nothing about curves, calibration or securities.

## Loan data

`Qmbs.Data` is an input adapter and sits beside the pricing stack, not inside it. Only the CLI (and tests)
reference it, so the pricer has no database dependency.
- `LoanDataCollector` imports agency files, with Freddie and Fannie layouts in `Sources/`.
- `FredCollector` downloads market series.
- `LoanDatabase` and `LoanWriter` wrap SQLite with batched upserts.
- `Analytics/` turns stored data into domain objects: `CohortPoolBuilder` produces a `MortgagePool`,
  `DatabaseMarket` produces a `ZeroCurve` and the mortgage spread, and `PrepaymentSpeeds` computes historical
  SMM/CPR versus refinance incentive.

Requests opt in with `"database"` and the `fromDatabase` fields (`examples/db_cohort.json`).

## Valuation pipeline

1. **Curve** — `ZeroCurve` from zero rates or `CurveBootstrapper` (deposits + par swaps, Brent per pillar).
2. **Rate model** — `HullWhiteModel` (κ, σ) optionally calibrated to ATM swaption normal vols
   (Jamshidian + Bachelier, Brent or Nelder–Mead). Discretized on a monthly grid with
   r_i = α_i + x_i, x an exact OU process, and α chosen so that E[exp(−Σ r_j Δt)] = P(0,t_i) *exactly* in
   discrete time (`BuildPathSpec`). The mortgage rate is affine in x: the model's 10-year zero yield + spread.
3. **Simulation** — kernel fuses rate paths with the pool recursion of Sec. 4.5 (payment recomputed on the
   current balance; SMM from the CPR model; burnout state accumulated per path).
4. **Allocation** — `ICashflowStructure` splits collateral cash flows into securities (pass-through, IO/PO, CMO).
5. **Discounting** — kernel discounts each path at short rate + spread, with the investor payment delay.
6. **Analytics** — OAS (Brent on fixed paths), Z-spread on the σ = 0 path, option cost, effective
   duration/convexity and key-rate durations by re-simulating shifted curves with common random numbers.

## Theory-to-code map

| Notes | Code | Test |
|---|---|---|
| Thm 2.2, Cor 2.3, Prop 2.4, Lemma 2.5 | `ManagedKernel.AnnuityFactor`, `StaticCashflowProjector` | `TheoryTests` |
| Prop 4.3, Sec 4.3 (SMM/CPR, PSA) | `PrepaymentMath`, `PsaModel` | `TheoryTests.Smm_cpr_conversion`, `Psa_ramp` |
| Sec 4.4 (S-curve, burnout, seasonality) | `RefinanceModel`, `ManagedKernel.Cpr`, `kernel.cpp: cpr` | kernel + notebook 04 |
| Sec 4.5 cash-flow recursion | `ManagedKernel.SimulatePath`, `kernel.cpp: simulate_path` | `KernelTests`, native ctest |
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
`tests/Qmbs.Tests/Tutorial/` (18 concepts, `--filter FullyQualifiedName~Tutorial`) and `native/tests/tutorial/`
(9 concepts, `ctest -R tutorial`).

## Native kernel

* C ABI in `native/include/qmbs/kernel.h`, versioned by `QMBS_ABI_VERSION`; the managed binding checks it on load.
* `ManagedKernel` is the reference implementation; `kernel.cpp` mirrors it statement by statement. Both use the
  same RNG construction (xoshiro256** per path, SplitMix64-seeded from (seed, stream)) and the same AS241 inverse
  normal, and the C++ build disables FMA contraction, so results agree **bit for bit**
  (`KernelTests.Native_and_managed_kernels_agree_bit_for_bit`; `qmbs bench` prints the max difference).
* Results are independent of thread count: every path owns its random stream.
* Loading: `QMBS_NATIVE_LIB` env var → app directory → `artifacts/native` up the directory tree. If none loads,
  `KernelFactory.Create(Auto)` uses the managed kernel. CI sets `QMBS_REQUIRE_NATIVE=1` so parity tests cannot be
  skipped silently.

## Conventions

* Time in years from the valuation date; monthly grid Δt = 1/12; period i pays at t_{i+1}.
* Rates are decimals; continuously compounded on curves. Discounting per period is `Continuous` (exp(−rΔt),
  consistent with the exact curve fit) or `Simple` (1/(1+rΔt), as in the notes).
* Prices per 100 of current face (IO: per 100 of notional); valuation date = settlement date, so no accrued interest.
* First cash-flow period is the calendar month after the valuation date (for seasonality).

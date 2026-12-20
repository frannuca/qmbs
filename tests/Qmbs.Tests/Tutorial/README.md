# Tutorial tests

These tests are a learning path through the methodology (`docs/MBS_Theory.pdf`) and the code that implements it.
Each class teaches one concept, named after it. Its steps run in reading order (`Step1_…`, `Step2_…`) and each one is a
true statement that you can execute, break and fix.

Read them in this order. Each file says which theory section it follows and which source files to open next to it.

| # | Concept (class) | Theory | Code you will read |
|---|---|---|---|
| 01 | `DiscountingAndPresentValue` | Sec. 1 | `MarketData/ZeroCurve.cs`, `Kernels/ManagedKernel.cs` (`PathPresentValue`) |
| 02 | `LevelPaymentMortgage` | Sec. 2 | `ManagedKernel.AnnuityFactor`, `Instruments/StaticCashflowProjector.cs` |
| 03 | `MortgagePoolAndPassThrough` | Sec. 3 | `Instruments/MortgagePool.cs`, `Instruments/PassThrough.cs` |
| 04 | `PrepaymentSpeedConventions` | Sec. 4.2–4.3 | `Prepayment/PrepaymentMath.cs`, `Prepayment/Models.cs` |
| 05 | `RefinancingSCurve` | Sec. 4.4 | `RefinanceModel`, `ManagedKernel.Cpr` |
| 06 | `PoolCashflowRecursion` | Sec. 4.5–4.8 | `StaticCashflowProjector`, `ManagedKernel.SimulatePath` |
| 07 | `StaticYieldAnalytics` | Sec. 4.8, 9.1 | `Pricing/StaticAnalytics.cs` |
| 08 | `YieldCurveConstruction` | Sec. 7.3 (inputs) | `MarketData/CurveBootstrapper.cs`, `ShiftedCurve.cs` |
| 09 | `ShortRateModels` | Sec. 7 | `Models/VasicekToyModel.cs`, `Models/HullWhiteModel.cs` |
| 10 | `HullWhiteCalibration` | Sec. 7, Remark 7.3 | `Models/Bachelier.cs`, `Models/HullWhiteCalibrator.cs` |
| 11 | `MonteCarloPricing` | Sec. 6, 8 | `Pricing/MonteCarloEngine.cs` |
| 12 | `OptionAdjustedSpread` | Sec. 9 | `MonteCarloEngine.SolveSpread`, `Pricing/Valuation.cs` |
| 13 | `NegativeConvexityAndEffectiveRisk` | Sec. 5, 8.3 | `ValuationService.AddRisk`, `Profile` |
| 14 | `InterestOnlyAndPrincipalOnlyStrips` | Sec. 10 | `StrippedMbs` |
| 15 | `CmoWaterfall` | Sec. 11 | `Instruments/Cmo.cs` |
| 16 | `WorkedExampleSection12` | Sec. 12 | everything above, end to end |
| 17 | `LoanDataToPricing` | Sec. 3.2, 4.3 with data | `src/Qmbs.Data` |
| 18 | `ManagedAndNativeKernels` | Sec. 4.5, 8 | `Kernels/NativeKernel.cs`, `native/src/kernel.cpp` |

The C++ kernel has its own tutorial in `native/tests/tutorial/`, one executable per concept.

## Running

```bash
dotnet test Qmbs.slnx --filter "FullyQualifiedName~Tutorial"                      # the whole path
dotnet test Qmbs.slnx --filter "FullyQualifiedName~Tutorial.LevelPaymentMortgage" # one concept
ctest --test-dir native/build -R tutorial --output-on-failure                     # C++ tutorial
```

Ways to learn from them:
- Change a number in a step and predict whether it still passes before you run it.
- Set a breakpoint in the production code a step calls and step through it.
- Copy a step into a notebook cell (via `qmbs_nb.run`) to plot what the assertion only checks.

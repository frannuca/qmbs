# Production review of agency MBS pricing and stress

## Implementation and migration

The six code findings below have regression coverage in [ProductionRiskTests](../tests/Qmbs.Tests/ProductionRiskTests.cs) and [DataTests](../tests/Qmbs.Tests/DataTests.cs). The original review is preserved below to explain the failure modes. Use the [current worked example](METHODOLOGY.md) for expected outputs.

| Area | Current behaviour | Migration |
|---|---|---|
| Scenario spreads | Profile solves once per quoted security at the base curve and keeps those spreads across shocks. | For a flat spread scan, remove marketPrices and specify oas as a decimal. |
| Input validation | Unknown, zero-face or invalid quotes fail. Duplicate JSON properties and unsupported curve, discounting and proxy conventions fail. | Match security names exactly. For partial quoting, omit unquoted IDs. |
| Seasoned collateral | Both static and simulated projections start from the same positive incentive exposure in rate-years. | See below for explicit and database inputs. |
| Calibration | Nonconvergence, penalized optima, duplicate nodes and underspecified joint fits fail. The Jamshidian solve checks its status. | Treat failures as unavailable prices. Investigate inputs before rerunning. |
| Key-rate labels | Invariant round-trip tenor values preserve separate buckets. | Accept more than two fractional digits before Y. |
| Sampling error | PriceEstimate.StdError and SecurityValuation.StdError are nullable. | With fewer than two independent observations, display unavailable. An antithetic pair is one observation. |

### Initial exposure and history

For a seasoned explicit pool with positive burnout coefficient and active refinancing, supply `collateral.initialBurnout` as the sum of prior monthly positive incentives divided by 12. A value of zero deliberately resets history. The kernel Python helper accepts `initial_burnout`. Lagged calibration exports retain the lag so pricing can reject incompatible fits. Use a zero-lag fit for the current projection model.

For a database cohort with active burnout and no explicit override, the mapper reconstructs exposure from first payment through the collateral as-of month. It uses MORTGAGE30US monthly observations dated no later than valuation, grouped fixed note rates and current UPB weights. Missing required months fail. This is a representative-pool approximation. Applying exponential decay to average exposure differs from averaging loan-level decays. Check dispersion and stratify pools where material. Supply a separately reconstructed exposure for changing note rates. Confirm snapshot freshness, publication times and data revisions separately.

### Remaining release work

Run independent cash-flow and market benchmarks, approve calibration tolerances and fallback policy, verify dated data provenance, and compare scenario P&L against desk systems. These controls require production inputs. The regression cases establish internal consistency.

## Historical findings at b802abf

Reviewed revision `b802abf11f8b38ecf81e4a731e14bbe6db7a553a`. This is an engineering review of selected pricing, calibration, data and risk paths. The findings below describe that revision. This section describes the original behaviour and proposed controls at that commit.

**Recommendation:** keep the reviewed workflows in parallel valuation until the applicable controls below pass. The illustrative UMBS example tests internal consistency. Approval for independent pricing requires separate cash-flow, market and risk benchmarks.

## Release blockers

### 1. Bind each scenario to its base valuation

**Reproduced.** [ValuationService.Profile](../src/Qmbs.Pricing/Valuation.cs) prices every security at request.Oas. Value and AddRisk use each security's solved spread when a quote matches. [DeskEngine.RateShocks](../src/Qmbs.Desk/DeskEngine.cs) carries deal.Spreads. The [worked example](METHODOLOGY.md) gives 106.839735 versus 100.500000 at zero shift. Both are legitimate prices under different assumptions. The risk is silently mixing them.

**Change.** Extract base simulation and spread resolution into a shared result keyed by security ID. Reuse it across Value, Profile and desk scenarios. Preserve an explicit flat-spread mode for intentional comparisons. Return spread basis, spread used per security, base ID, seed and path count. Avoid invoking the full risk calculation recursively from Profile.

**Acceptance.** Test unquoted, quoted, mixed and two-tranche cases with distinct OAS. With identical settings, zero-shock prices reproduce base values within solver tolerance. The ±25 bp profile reproduces AddRisk. A path-count change requires a matched baseline or separately reported sampling difference.

### 2. Reject unused quotes and ambiguous input conventions

**Reproduced.** In a copy of the UMBS example, change only the marketPrices key to `UMBS30-5.50`. The CLI reports marketPrice null, OAS 0 and price 106.839735. The supplied 100.50 quote goes unused. Value looks up each allocated name without checking leftover keys.

**Change.** Validate all quote keys against positive-face securities before solving. Reject unknown names and unpriceable targets. Preserve intentionally partial quote maps and identify which rows used a supplied spread. In [RequestMapper](../src/Qmbs.Requests/RequestMapper.cs), replace fallback branches for unknown quote types, interpolation, mortgage proxy and discounting with explicit allowed values. For example, a misspelled deposit currently enters the swap branch.

**Acceptance.** Assert a field-specific failure for typos, duplicate identifiers and invalid prices. Test intentional omissions and valid defaults separately. Log the normalized request and quote coverage.

### 3. Align historical and projected refinancing state for seasoned pools

**Code finding.** [PrepaymentCells](../src/Qmbs.Data/Analytics/PrepaymentCells.cs) accumulates positive incentive before the observation month. [ManagedKernel.SimulatePath](../src/Qmbs.Kernels/ManagedKernel.cs) starts burn at zero regardless of WALA. Age controls the ramp, but age alone cannot reconstruct refinancing history. With 24 months at +100 bp, initial exposure is 0.02 rate-years. At β = 15 the initial refinancing multiplier is exp(−0.30) ≈ 0.741 instead of 1. This affects the refinancing component before any cap. It is not a 26% price adjustment.

**Change.** Carry initial burnout by cohort through request, pool spec and simulation. Reconstruct from as-of history, distinguish missing history from zero exposure and disclose any proxy. Preserve a calibrated incentive lag or restrict production fits to the lag reproduced in projection. The CLI calibration export in [DataCommands](../src/Qmbs.Cli/DataCommands.cs) emits coefficients without a lagged-rate state.

**Acceptance.** Split a deterministic loan history at month 24 and resume with saved balance, age, calendar month and burnout. Future cash flows must agree with uninterrupted projection. Compare projected first-month CPR with [PrepaymentCalibrator.ModelCpr](../src/Qmbs.Desk/PrepaymentCalibrator.cs) at identical inputs. Include new loans and β = 0 controls.

### 4. Gate calibration before publishing prices

**Code finding.** Both fits in [HullWhiteCalibrator](../src/Qmbs.Models/HullWhiteCalibrator.cs) use optimizer arguments without checking Converged. The two-parameter fit accepts a single positive node. [HullWhiteModel.SwaptionPrice](../src/Qmbs.Models/HullWhiteModel.cs) also consumes the root without checking solver status. These are unchecked failure paths. The sample fit itself had RMSE 0.39486 bp.

**Change.** Reject failed or nonfinite solves, penalized optima and underdetermined panels. Report iterations, parameter bounds, node errors, quote age, source and fit status. Apply independent limits on fit error and parameter stability across starting points for both models. Ensure any approved fallback is dated and visible to downstream consumers.

**Acceptance.** Force iteration exhaustion, supply repeated nodes and an underidentified panel, and verify no normal price is published. Recover known synthetic parameters and reprice withheld instruments. Test dated and inline quotes against the same validation rules.

## Additional controls before risk sign-off

| Exposure | Proposed change and test |
|---|---|
| Key-rate aggregation | AddRisk formats tenors to two decimals as dictionary keys. 1.001 and 1.002 both become 1Y. Keep numeric IDs or validated unique labels. Assert input and output bucket counts agree. |
| Sampling error | [Estimate](../src/Qmbs.Pricing/MonteCarloEngine.cs) treats a single antithetic pair as two independent paths. Return unavailable sampling error for fewer than two independent observations. For stress use paired path differences and seed replication. |
| Discounting and dates | Benchmark monthly projection, final-period rate held over delay, actual payment dates, settlement, accrued interest and curve conventions against independent deal cash flows. The discrete exact-fit argument applies to continuous discounting on the model grid. |
| Waterfalls | Reconcile pro-rata interest shortfalls, PAC schedule and residuals to deal documents. [CmoDeal](../src/Qmbs.Instruments/Cmo.cs) gives R zero face. Keep dollar PV separate from normalized prices in CLI exports and aggregation. |
| Stress scope | Record curve, mortgage basis, volatility, OAS and prepayment assumptions independently. Include combined scenarios, hedge revaluation and time horizon. Reconcile portfolio P&L to signed position-level changes. |

## Evidence and limits

Built the CLI and ran 250 passing tests in a .NET 10 Release test project reconstructed from the pinned GitHub files. Reproduced the quote-key and profile cases through the CLI. Compared the fitted profile with a separate call to the pricing API. Both routes share the same numerical kernel. The checkout was reconstructed file by file, so the complete solution, Web UI and all possible repository tests were not verified. No independent dealer marks, production collateral, contractual waterfall files or desk tolerances were available for this review.

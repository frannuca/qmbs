# Native kernel tutorial

One executable per concept, named after it, built and registered with ctest by `native/CMakeLists.txt`. Each one
prints its steps as it runs:

```
== Prepayment S-curve
  [ok] CPR converts to a monthly SMM applied after scheduled principal
  [ok] lower market rates mean faster prepayment
  ...
```

| # | Concept | Theory | Kernel code |
|---|---|---|---|
| 01 | Uniform random numbers | Sec. 8.1 | `src/numerics.hpp` (`splitmix64`, `Xoshiro256`) |
| 02 | Inverse-normal sampling | Sec. 7.2, 8.1 | `src/numerics.hpp` (`inverse_normal`) |
| 03 | Ornstein–Uhlenbeck short rate | Def. 7.1, Prop. 7.2 | `src/kernel.cpp` (`ou_stddev`, `simulate_path`) |
| 04 | Level-payment amortization | Sec. 2 | `annuity_factor`, top of `simulate_path` |
| 05 | Prepayment S-curve | Sec. 4.2–4.4 | `cpr()`, SMM step of `simulate_path` |
| 06 | Pool cash-flow recursion | Sec. 4.5–4.6 | `simulate_path`, `parallel_for` |
| 07 | Path-wise discounting | Def. 1.2, Eq. 2, Def. 9.3 | `qmbs_present_values` |
| 08 | Monte Carlo price and error | Sec. 8, 12 | the whole C ABI |
| 09 | C ABI contract | engineering | `include/qmbs/kernel.h` |

```bash
cmake -S native -B native/build && cmake --build native/build -j
ctest --test-dir native/build -R tutorial --output-on-failure   # all of them
./native/build/tutorial_05_prepayment_s_curve                    # one concept, with its step list
```

`scripts/build.sh` runs them with the rest of ctest. The same concepts at the .NET level, plus pricing, OAS, risk,
CMOs and loan data, are in `tests/Qmbs.Tests/Tutorial/`. To add a concept, drop a new `NN_concept_name.cpp` here
that includes `tutorial.hpp`, then re-run CMake.

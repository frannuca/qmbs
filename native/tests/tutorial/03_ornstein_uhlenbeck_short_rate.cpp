// Tutorial 03 — Ornstein–Uhlenbeck short rate (theory Def. 7.1, Prop. 7.2; code: kernel.cpp simulate_path).
// The kernel writes r_i = alpha[i] + x_i, with x_0 = 0 and the exact transition
//   x_{i+1} = e^{−κΔt} x_i + σ √((1 − e^{−2κΔt}) / 2κ) · Z_i.
// alpha (the curve fit) comes from the caller; the kernel is model agnostic. Here the pool never prepays, so only the
// rate paths matter.
#include "tutorial.hpp"

using qmbs::test::ToyCase;
using qmbs::tutorial::Simulation;

namespace {

ToyCase rates_only(int paths, double sigma = 0.012) {
    ToyCase c(0.04, sigma);
    c.prepay.turnover_cpr = 0;
    c.prepay.refi_max_cpr = 0;
    c.sim.paths = paths;
    return c;
}

void step1_with_zero_volatility_the_short_rate_is_alpha() {
    ToyCase c = rates_only(2, 0.0);
    c.alpha[100] = 0.05; // any deterministic shape passes straight through
    Simulation s(c);
    QMBS_CHECK(s.status == QMBS_OK);
    for (int i = 0; i < s.steps; ++i) QMBS_CHECK(s.at(s.short_rate, 0, i) == c.alpha[i]);
}

void step2_the_first_rate_is_todays_rate_on_every_path() {
    // x_0 = 0: the first period is discounted at today's rate; randomness starts after it.
    Simulation s(rates_only(100));
    for (int p = 0; p < s.paths; ++p) QMBS_CHECK(s.at(s.short_rate, p, 0) == 0.04);
}

void step3_the_state_has_mean_zero_and_the_OU_variance() {
    // Prop. 7.2: Var x_t = σ²(1 − e^{−2κt}) / 2κ. After i steps, t = i·Δt.
    ToyCase c = rates_only(20000);
    Simulation s(c);
    const int i = 120;
    double mean = 0, var = 0;
    for (int p = 0; p < s.paths; ++p) mean += s.at(s.short_rate, p, i) - 0.04;
    mean /= s.paths;
    for (int p = 0; p < s.paths; ++p) var += std::pow(s.at(s.short_rate, p, i) - 0.04 - mean, 2);
    var /= s.paths - 1;
    const double t = i / 12.0, k = c.rates.kappa, sg = c.rates.sigma;
    const double expected = sg * sg * (1 - std::exp(-2 * k * t)) / (2 * k);
    QMBS_CHECK_NEAR(mean, 0.0, 1e-12);            // antithetic pairs cancel exactly
    QMBS_CHECK_NEAR(var, expected, 0.05 * expected);
}

void step4_mean_reversion_caps_the_long_run_variance() {
    // As t → ∞ the variance tends to σ²/2κ instead of growing like σ²t (Brownian motion).
    ToyCase c = rates_only(20000);
    Simulation s(c);
    double var = 0;
    for (int p = 0; p < s.paths; ++p) var += std::pow(s.at(s.short_rate, p, 359) - 0.04, 2);
    var /= s.paths;
    const double stationary = c.rates.sigma * c.rates.sigma / (2 * c.rates.kappa);
    QMBS_CHECK(var < 1.05 * stationary);
    QMBS_CHECK(var < 0.5 * c.rates.sigma * c.rates.sigma * 30.0);
}

void step5_antithetic_paths_are_mirror_images() {
    // Path 2k+1 uses −Z where path 2k uses Z, so their deviations from alpha are opposite.
    Simulation s(rates_only(4));
    for (int i = 0; i < s.steps; ++i)
        QMBS_CHECK_NEAR(s.at(s.short_rate, 2, i) - 0.04, -(s.at(s.short_rate, 3, i) - 0.04), 1e-15);
}

} // namespace

int main() {
    return qmbs::tutorial::run("Ornstein-Uhlenbeck short rate", {
        {"with zero volatility the short rate is alpha", step1_with_zero_volatility_the_short_rate_is_alpha},
        {"the first rate is today's rate on every path", step2_the_first_rate_is_todays_rate_on_every_path},
        {"the state has mean zero and the OU variance", step3_the_state_has_mean_zero_and_the_OU_variance},
        {"mean reversion caps the long-run variance", step4_mean_reversion_caps_the_long_run_variance},
        {"antithetic paths are mirror images", step5_antithetic_paths_are_mirror_images},
    });
}

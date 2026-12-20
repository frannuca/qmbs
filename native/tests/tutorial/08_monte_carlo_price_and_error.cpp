// Tutorial 08 — Monte Carlo price and its error (theory Sec. 8, Prop. 8.1–8.2, Sec. 12).
// Price per 100 = mean path present value / balance · 100. Its standard error is s/√n, computed on antithetic pair
// averages when antithetics are on (the two halves of a pair are not independent). The managed engine does the same
// in MonteCarloEngine.Estimate; here everything is done directly on the C ABI.
#include "tutorial.hpp"

using qmbs::test::ToyCase;
using qmbs::tutorial::Simulation;

namespace {

struct Estimate {
    double price, std_error;
};

Estimate price(const ToyCase& c) {
    Simulation s(c);
    QMBS_CHECK(s.status == QMBS_OK);
    std::vector<double> cf(s.short_rate.size()), pv(s.paths);
    for (std::size_t k = 0; k < cf.size(); ++k) cf[k] = s.interest[k] + s.scheduled[k] + s.prepayment[k];
    qmbs_present_values(s.short_rate.data(), s.paths, s.steps, c.rates.dt, c.rates.discounting, 0, 0, cf.data(), 0, pv.data());

    // One independent sample per path, or per antithetic pair.
    std::vector<double> samples;
    if (c.sim.antithetic)
        for (int k = 0; k < s.paths / 2; ++k) samples.push_back(0.5 * (pv[2 * k] + pv[2 * k + 1]));
    else
        samples = pv;
    double mean = 0, var = 0;
    for (double v : samples) mean += v;
    mean /= samples.size();
    for (double v : samples) var += (v - mean) * (v - mean);
    var /= samples.size() - 1;
    const double scale = 100.0 / c.pool.balance;
    return {mean * scale, std::sqrt(var / samples.size()) * scale};
}

ToyCase toy(int paths, bool antithetic = true, double r0 = 0.04) {
    ToyCase c(r0);
    c.sim = {paths, 7, antithetic ? 1 : 0, 0};
    return c;
}

void step1_the_kernel_reproduces_the_worked_example_of_section_12() {
    // 6.5% WAC / 6% net pool, Vasicek κ = 0.15, σ = 1.2%, mortgage rate = r + 1.7%, default S-curve.
    const Estimate at4 = price(toy(8000));
    QMBS_CHECK_NEAR(at4.price, 107.01, 0.25);
    QMBS_CHECK_NEAR(price(toy(8000, true, 0.065)).price, 96.02, 0.25);
}

void step2_the_error_halves_when_the_paths_quadruple() {
    const double se1 = price(toy(4000)).std_error, se4 = price(toy(16000)).std_error;
    QMBS_CHECK_NEAR(se1 / se4, 2.0, 0.3);
}

void step3_antithetic_pairs_cut_the_error() {
    const double plain = price(toy(8000, false)).std_error, anti = price(toy(8000, true)).std_error;
    QMBS_CHECK(anti < 0.6 * plain);
}

void step4_the_same_seed_reproduces_the_price_exactly() {
    QMBS_CHECK(price(toy(2000)).price == price(toy(2000)).price);
    ToyCase other = toy(2000);
    other.sim.seed = 8;
    QMBS_CHECK(price(other).price != price(toy(2000)).price);
}

} // namespace

int main() {
    return qmbs::tutorial::run("Monte Carlo price and error", {
        {"the kernel reproduces the worked example of Section 12", step1_the_kernel_reproduces_the_worked_example_of_section_12},
        {"the error halves when the paths quadruple", step2_the_error_halves_when_the_paths_quadruple},
        {"antithetic pairs cut the error", step3_antithetic_pairs_cut_the_error},
        {"the same seed reproduces the price exactly", step4_the_same_seed_reproduces_the_price_exactly},
    });
}

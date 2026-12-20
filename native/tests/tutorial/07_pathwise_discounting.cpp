// Tutorial 07 — Path-wise discounting (theory Def. 1.2, Eq. 2, Def. 9.3; code: kernel.cpp qmbs_present_values).
//   pv[p] = Σ_i cf[p,i] · Π_{j≤i} d(r[p,j] + spread, Δt) · d(r[p,i] + spread, delay)
// with d(r, t) = 1/(1 + r t) (simple) or e^{−r t} (continuous). Discounting is separate from simulation so that the
// OAS search can re-discount the same paths at many spreads without re-simulating.
#include "tutorial.hpp"

#include <algorithm>

using qmbs::test::ToyCase;
using qmbs::tutorial::Simulation;

namespace {

constexpr double kDt = 1.0 / 12.0;

double pv_of(const std::vector<double>& rates, const std::vector<double>& cf, int discounting, double spread, double delay) {
    double pv = 0;
    QMBS_CHECK(qmbs_present_values(rates.data(), 1, static_cast<int32_t>(rates.size()), kDt, discounting, spread, delay,
                                   cf.data(), 1, &pv) == QMBS_OK);
    return pv;
}

void step1_one_unit_in_twelve_months_at_a_constant_rate() {
    std::vector<double> r(12, 0.05), cf(12, 0.0);
    cf[11] = 1;
    QMBS_CHECK_NEAR(pv_of(r, cf, QMBS_DISCOUNT_SIMPLE, 0, 0), std::pow(1 + 0.05 / 12, -12), 1e-15);
    QMBS_CHECK_NEAR(pv_of(r, cf, QMBS_DISCOUNT_CONTINUOUS, 0, 0), std::exp(-0.05), 1e-15);
}

void step2_the_first_period_is_discounted_at_the_first_rate() {
    // Period i pays at its end, discounted by every one-period factor up to and including i.
    std::vector<double> r{0.03, 0.04, 0.05}, cf{10, 10, 110};
    const double d1 = 1 / (1 + 0.03 * kDt), d2 = d1 / (1 + 0.04 * kDt), d3 = d2 / (1 + 0.05 * kDt);
    QMBS_CHECK_NEAR(pv_of(r, cf, QMBS_DISCOUNT_SIMPLE, 0, 0), 10 * d1 + 10 * d2 + 110 * d3, 1e-12);
}

void step3_a_spread_shifts_every_rate_on_the_path() {
    std::vector<double> r(12, 0.05), cf(12, 0.0);
    cf[11] = 1;
    QMBS_CHECK_NEAR(pv_of(r, cf, QMBS_DISCOUNT_CONTINUOUS, 0.01, 0), std::exp(-0.06), 1e-15);
    // Higher spread, lower value: the property that makes the OAS unique (Thm. 9.6).
    QMBS_CHECK(pv_of(r, cf, QMBS_DISCOUNT_SIMPLE, 0.02, 0) < pv_of(r, cf, QMBS_DISCOUNT_SIMPLE, 0.01, 0));
}

void step4_a_payment_delay_adds_a_little_more_discounting() {
    std::vector<double> r(12, 0.05), cf(12, 0.0);
    cf[11] = 1;
    const double delay = 24 / 365.0; // UMBS
    QMBS_CHECK_NEAR(pv_of(r, cf, QMBS_DISCOUNT_CONTINUOUS, 0, delay), std::exp(-0.05) * std::exp(-0.05 * delay), 1e-15);
}

void step5_simulate_then_discount_gives_one_value_per_path() {
    ToyCase c;
    Simulation s(c);
    std::vector<double> cf(s.short_rate.size()), pv(s.paths), pv1(s.paths);
    for (std::size_t k = 0; k < cf.size(); ++k) cf[k] = s.interest[k] + s.scheduled[k] + s.prepayment[k];
    QMBS_CHECK(qmbs_present_values(s.short_rate.data(), s.paths, s.steps, kDt, QMBS_DISCOUNT_SIMPLE, 0, 0, cf.data(), 0, pv.data()) == QMBS_OK);
    QMBS_CHECK(qmbs_present_values(s.short_rate.data(), s.paths, s.steps, kDt, QMBS_DISCOUNT_SIMPLE, 0, 0, cf.data(), 1, pv1.data()) == QMBS_OK);
    QMBS_CHECK(pv == pv1); // thread count never changes a result
    const auto [lo, hi] = std::minmax_element(pv.begin(), pv.end());
    QMBS_CHECK(*hi - *lo > 10); // the paths disagree a lot: that dispersion is what the option is about
}

} // namespace

int main() {
    return qmbs::tutorial::run("Path-wise discounting", {
        {"one unit in twelve months at a constant rate", step1_one_unit_in_twelve_months_at_a_constant_rate},
        {"the first period is discounted at the first rate", step2_the_first_period_is_discounted_at_the_first_rate},
        {"a spread shifts every rate on the path", step3_a_spread_shifts_every_rate_on_the_path},
        {"a payment delay adds a little more discounting", step4_a_payment_delay_adds_a_little_more_discounting},
        {"simulate then discount gives one value per path", step5_simulate_then_discount_gives_one_value_per_path},
    });
}

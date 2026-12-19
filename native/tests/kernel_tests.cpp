// Native kernel unit tests (no framework dependency; run via ctest).
#include "numerics.hpp"
#include "test_support.hpp"

#include <numeric>

using namespace qmbs::test;

namespace {

struct Run {
    std::vector<double> sr, interest, sched, prepay;
    int status;
};

Run simulate(const ToyCase& c) {
    const std::size_t n = static_cast<std::size_t>(c.sim.paths) * c.pool.remaining_term;
    Run r{std::vector<double>(n), std::vector<double>(n), std::vector<double>(n), std::vector<double>(n), 0};
    r.status = qmbs_simulate(&c.pool, &c.rates, &c.prepay, &c.sim, r.sr.data(), r.interest.data(), r.sched.data(), r.prepay.data());
    return r;
}

void test_inverse_normal() {
    using qmbs::detail::inverse_normal;
    QMBS_CHECK_NEAR(inverse_normal(0.5), 0.0, 1e-16);
    QMBS_CHECK_NEAR(inverse_normal(0.975), 1.959963984540054, 1e-14);
    QMBS_CHECK_NEAR(inverse_normal(1e-10), -6.361340902404056, 1e-12);
    QMBS_CHECK_NEAR(inverse_normal(0.025), -inverse_normal(0.975), 1e-15);
}

void test_principal_conservation() {
    // Proposition 4.6: total principal returned equals B0 on every path.
    ToyCase c;
    Run r = simulate(c);
    QMBS_CHECK(r.status == QMBS_OK);
    for (int p = 0; p < c.sim.paths; ++p) {
        double total = 0;
        for (int i = 0; i < c.pool.remaining_term; ++i) total += r.sched[p * 360 + i] + r.prepay[p * 360 + i];
        QMBS_CHECK_NEAR(total, c.pool.balance, 1e-9);
    }
}

void test_determinism_and_thread_independence() {
    ToyCase a, b;
    a.sim.threads = 1;
    b.sim.threads = 7;
    Run ra = simulate(a), rb = simulate(b);
    QMBS_CHECK(ra.sr == rb.sr);
    QMBS_CHECK(ra.prepay == rb.prepay);
}

void test_antithetic_mirror() {
    // With antithetics, path 2k+1 is driven by -Z: its state deviation mirrors path 2k.
    ToyCase c;
    Run r = simulate(c);
    for (int i = 0; i < 360; ++i) QMBS_CHECK_NEAR(r.sr[i] - 0.04, -(r.sr[360 + i] - 0.04), 1e-15);
}

void test_zero_vol_level_payment() {
    // No prepayment, no volatility: scheduled cash flow equals the level payment of Theorem 2.2.
    ToyCase c(0.04, 0.0);
    c.prepay.turnover_cpr = 0;
    c.prepay.refi_max_cpr = 0;
    c.sim = {2, 1, 1, 1};
    c.pool.net_coupon = c.pool.gross_rate;
    Run r = simulate(c);
    const double rm = 0.065 / 12.0;
    const double level = 100.0 * rm / (1.0 - std::pow(1.0 + rm, -360));
    for (int i = 0; i < 360; ++i) QMBS_CHECK_NEAR(r.interest[i] + r.sched[i], level, 1e-10);
}

void test_present_value_constant_rate() {
    // A single unit cash flow at step k discounts to prod (1 + r dt)^-1.
    const int paths = 3, steps = 12;
    std::vector<double> sr(paths * steps, 0.05), cf(paths * steps, 0.0), pv(paths);
    for (int p = 0; p < paths; ++p) cf[p * steps + 11] = 1.0;
    QMBS_CHECK(qmbs_present_values(sr.data(), paths, steps, 1.0 / 12, QMBS_DISCOUNT_SIMPLE, 0.0, 0.0, cf.data(), 2, pv.data()) == QMBS_OK);
    for (double v : pv) QMBS_CHECK_NEAR(v, std::pow(1.0 + 0.05 / 12, -12), 1e-15);
    QMBS_CHECK(qmbs_present_values(sr.data(), paths, steps, 1.0 / 12, QMBS_DISCOUNT_CONTINUOUS, 0.01, 0.0, cf.data(), 2, pv.data()) == QMBS_OK);
    for (double v : pv) QMBS_CHECK_NEAR(v, std::exp(-0.06), 1e-15);
}

void test_invalid_arguments() {
    ToyCase c;
    c.sim.paths = 3; // odd with antithetics
    Run r = simulate(c);
    QMBS_CHECK(r.status == QMBS_INVALID_ARGUMENT);
    QMBS_CHECK(qmbs_simulate(nullptr, &c.rates, &c.prepay, &c.sim, nullptr, nullptr, nullptr, nullptr) == QMBS_NULL_ARGUMENT);
}

} // namespace

int main() {
    test_inverse_normal();
    test_principal_conservation();
    test_determinism_and_thread_independence();
    test_antithetic_mirror();
    test_zero_vol_level_payment();
    test_present_value_constant_rate();
    test_invalid_arguments();
    if (failures) {
        std::fprintf(stderr, "%d check(s) failed\n", failures);
        return 1;
    }
    std::printf("all native kernel tests passed (abi %d, version %s)\n", qmbs_abi_version(), qmbs_version());
    return 0;
}

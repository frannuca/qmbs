// Tutorial 06 — Pool cash-flow recursion along rate paths (theory Sec. 4.5–4.6, Prop. 4.6; code: kernel.cpp
// simulate_path). Rates and cash flows are simulated in one fused loop: each month reads the path's mortgage rate,
// sets the prepayment speed, pays interest, scheduled principal and prepayment, then advances the rate state.
// The same loop in C# is ManagedKernel.SimulatePath.
#include "tutorial.hpp"

using qmbs::test::ToyCase;
using qmbs::tutorial::Simulation;

namespace {

void step1_every_path_returns_exactly_the_starting_balance_as_principal() {
    // Prop. 4.6: prepayment changes when principal arrives, never how much.
    ToyCase c;
    Simulation s(c);
    QMBS_CHECK(s.status == QMBS_OK);
    for (int p = 0; p < s.paths; ++p) {
        double total = 0;
        for (int i = 0; i < s.steps; ++i) total += s.at(s.scheduled, p, i) + s.at(s.prepayment, p, i);
        QMBS_CHECK_NEAR(total, c.pool.balance, 1e-9);
    }
}

void step2_interest_is_the_net_coupon_on_the_balance_outstanding_that_month() {
    ToyCase c;
    Simulation s(c);
    for (int p = 0; p < 10; ++p) {
        double balance = c.pool.balance;
        for (int i = 0; i < s.steps; ++i) {
            QMBS_CHECK_NEAR(s.at(s.interest, p, i), balance * c.pool.net_coupon / 12, 1e-12);
            balance -= s.at(s.scheduled, p, i) + s.at(s.prepayment, p, i);
            QMBS_CHECK(balance >= -1e-12);
        }
    }
}

void step3_paths_where_rates_fall_pay_down_faster() {
    // Path-dependence of the option: compare the five-year balance on the lowest-rate and highest-rate paths.
    ToyCase c;
    Simulation s(c);
    int lowest = 0, highest = 0;
    auto avg_rate = [&](int p) {
        double sum = 0;
        for (int i = 0; i < 60; ++i) sum += s.at(s.short_rate, p, i);
        return sum / 60;
    };
    for (int p = 1; p < s.paths; ++p) {
        if (avg_rate(p) < avg_rate(lowest)) lowest = p;
        if (avg_rate(p) > avg_rate(highest)) highest = p;
    }
    auto balance_after = [&](int p, int months) {
        double b = c.pool.balance;
        for (int i = 0; i < months; ++i) b -= s.at(s.scheduled, p, i) + s.at(s.prepayment, p, i);
        return b;
    };
    QMBS_CHECK(balance_after(lowest, 60) < 0.5 * balance_after(highest, 60));
}

void step4_results_do_not_depend_on_the_number_of_threads() {
    // Path p always uses stream p (or p/2 with antithetics); threads only split the path range.
    ToyCase one, many;
    one.sim.threads = 1;
    many.sim.threads = 7;
    Simulation a(one), b(many);
    QMBS_CHECK(a.short_rate == b.short_rate);
    QMBS_CHECK(a.prepayment == b.prepayment);
    QMBS_CHECK(a.interest == b.interest);
}

} // namespace

int main() {
    return qmbs::tutorial::run("Pool cash-flow recursion", {
        {"every path returns exactly the starting balance as principal", step1_every_path_returns_exactly_the_starting_balance_as_principal},
        {"interest is the net coupon on the balance outstanding that month", step2_interest_is_the_net_coupon_on_the_balance_outstanding_that_month},
        {"paths where rates fall pay down faster", step3_paths_where_rates_fall_pay_down_faster},
        {"results do not depend on the number of threads", step4_results_do_not_depend_on_the_number_of_threads},
    });
}

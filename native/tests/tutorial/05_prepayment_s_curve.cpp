// Tutorial 05 — Prepayment S-curve (theory Sec. 4.2–4.4, Prop. 4.3; code: kernel.cpp cpr() and simulate_path).
//   CPR = clamp( ramp(age) · ( turnover · seasonality[month] + refiMax / (1 + e^{−slope·(incentive − mid)}) · e^{−β·burn} ) )
//   SMM = 1 − (1 − CPR)^{1/12},   prepayment = SMM · (balance − scheduled principal)
// incentive = WAC − market mortgage rate. One zero-volatility path with a flat mortgage rate lets each month be
// recomputed by hand.
#include "tutorial.hpp"

#include <algorithm>

using qmbs::test::ToyCase;
using qmbs::tutorial::Simulation;

namespace {

// One deterministic path: σ = 0, mortgage rate fixed at `mortgage_rate`, a seasoned pool unless `age` says otherwise.
ToyCase single_path(double mortgage_rate, int age = 60) {
    ToyCase c(0.04, 0.0);
    for (double& v : c.intercept) v = mortgage_rate;
    c.pool.age = age;
    c.sim = {1, 1, 0, 1};
    return c;
}

double expected_cpr(const qmbs_prepay_spec& pp, int age, int month, double incentive, double burn) {
    const double ramp = std::min(age / pp.ramp_months, 1.0);
    const double refi = pp.refi_max_cpr / (1 + std::exp(-pp.refi_slope * (incentive - pp.refi_midpoint))) * std::exp(-pp.burnout_beta * burn);
    return ramp * (pp.turnover_cpr * pp.seasonality[month] + refi);
}

double first_scheduled(const qmbs_pool& pool) {
    const double r = pool.gross_rate / 12;
    return pool.balance * r / (1 - std::pow(1 + r, -pool.remaining_term)) - pool.balance * r;
}

void step1_cpr_converts_to_a_monthly_smm_applied_after_scheduled_principal() {
    ToyCase c = single_path(0.055); // incentive 1%
    Simulation s(c);
    const double cpr = expected_cpr(c.prepay, 61, 0, 0.01, 0);
    const double smm = 1 - std::pow(1 - cpr, 1.0 / 12);
    QMBS_CHECK_NEAR(s.at(s.prepayment, 0, 0), smm * (100 - first_scheduled(c.pool)), 1e-12);
}

void step2_lower_market_rates_mean_faster_prepayment() {
    double previous = 0;
    for (double rate : {0.09, 0.075, 0.065, 0.0575, 0.05, 0.04}) { // incentive from −2.5% to +2.5%
        Simulation s(single_path(rate));
        QMBS_CHECK(s.at(s.prepayment, 0, 0) > previous);
        previous = s.at(s.prepayment, 0, 0);
    }
    // At the midpoint (incentive = 0.75%) refinancing runs at half its maximum.
    ToyCase mid = single_path(0.065 - 0.0075);
    QMBS_CHECK_NEAR(expected_cpr(mid.prepay, 61, 0, 0.0075, 0), 0.06 + 0.35 / 2, 1e-15);
}

void step3_new_loans_ramp_up_over_thirty_months() {
    ToyCase young = single_path(0.055, 0), seasoned = single_path(0.055, 60);
    Simulation a(young), b(seasoned);
    // Month 1 of a new loan has age 1: ramp = 1/30 of the seasoned CPR.
    const double cpr_young = expected_cpr(young.prepay, 1, 0, 0.01, 0);
    QMBS_CHECK_NEAR(cpr_young, expected_cpr(seasoned.prepay, 61, 0, 0.01, 0) / 30, 1e-15);
    QMBS_CHECK(a.at(a.prepayment, 0, 0) < b.at(b.prepayment, 0, 0) / 20);
}

void step4_seasonality_scales_turnover_by_calendar_month() {
    ToyCase c = single_path(0.10); // far out of the money: almost pure turnover
    c.prepay.refi_max_cpr = 0;
    const double table[12] = {0.80, 0.80, 0.92, 1.00, 1.08, 1.18, 1.20, 1.18, 1.06, 0.98, 0.92, 0.88};
    for (int m = 0; m < 12; ++m) c.prepay.seasonality[m] = table[m];
    c.prepay.start_calendar_month = 6; // the first cash-flow month is July
    Simulation s(c);
    const double smm = 1 - std::pow(1 - 0.06 * 1.20, 1.0 / 12);
    QMBS_CHECK_NEAR(s.at(s.prepayment, 0, 0), smm * (100 - first_scheduled(c.pool)), 1e-12);
}

void step5_burnout_remembers_how_long_the_pool_has_been_in_the_money() {
    // burn accumulates max(incentive, 0)·Δt after each month, so month 2 already sees burn = 1%·(1/12).
    ToyCase c = single_path(0.055);
    c.prepay.burnout_beta = 50;
    Simulation s(c);
    const double balance1 = 100 - s.at(s.scheduled, 0, 0) - s.at(s.prepayment, 0, 0);
    const double r = c.pool.gross_rate / 12;
    const double scheduled2 = balance1 * r / (1 - std::pow(1 + r, -(c.pool.remaining_term - 1))) - balance1 * r;
    const double cpr2 = expected_cpr(c.prepay, 62, 1, 0.01, 0.01 / 12);
    QMBS_CHECK_NEAR(s.at(s.prepayment, 0, 1), (1 - std::pow(1 - cpr2, 1.0 / 12)) * (balance1 - scheduled2), 1e-12);
    QMBS_CHECK(cpr2 < expected_cpr(c.prepay, 62, 1, 0.01, 0)); // without burnout it would be faster
}

} // namespace

int main() {
    return qmbs::tutorial::run("Prepayment S-curve", {
        {"CPR converts to a monthly SMM applied after scheduled principal", step1_cpr_converts_to_a_monthly_smm_applied_after_scheduled_principal},
        {"lower market rates mean faster prepayment", step2_lower_market_rates_mean_faster_prepayment},
        {"new loans ramp up over thirty months", step3_new_loans_ramp_up_over_thirty_months},
        {"seasonality scales turnover by calendar month", step4_seasonality_scales_turnover_by_calendar_month},
        {"burnout remembers how long the pool has been in the money", step5_burnout_remembers_how_long_the_pool_has_been_in_the_money},
    });
}

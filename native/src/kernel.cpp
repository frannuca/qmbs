// Native MBS kernel. Line-by-line mirror of src/Qmbs.Kernels/ManagedKernel.cs — keep the two in sync.
// Build with -ffp-contract=off (see CMakeLists.txt): fused multiply-adds would change the last bits and break
// parity with the managed implementation.

#include "qmbs/kernel.h"
#include "numerics.hpp"

#include <algorithm>
#include <cmath>
#include <exception>
#include <thread>
#include <vector>

#ifndef QMBS_VERSION_STRING
#define QMBS_VERSION_STRING "0.0.0"
#endif

namespace {

using qmbs::detail::inverse_normal;
using qmbs::detail::Xoshiro256;

double ou_stddev(double kappa, double sigma, double dt) {
    return kappa > 1e-10 ? sigma * std::sqrt((1.0 - std::exp(-2.0 * kappa * dt)) / (2.0 * kappa)) : sigma * std::sqrt(dt);
}

inline double annuity_factor(double monthly_rate, int remaining) {
    return monthly_rate > 0 ? monthly_rate / (1.0 - std::pow(1.0 + monthly_rate, -remaining)) : 1.0 / remaining;
}

inline double cpr(const qmbs_prepay_spec& pp, int age, int month, double incentive, double burn) {
    const double ramp = pp.ramp_months > 0 ? std::min(age / pp.ramp_months, 1.0) : 1.0;
    double refi = 0.0;
    if (pp.refi_max_cpr > 0)
        refi = pp.refi_max_cpr / (1.0 + std::exp(-pp.refi_slope * (incentive - pp.refi_midpoint))) * std::exp(-pp.burnout_beta * burn);
    const double c = ramp * (pp.turnover_cpr * pp.seasonality[month] + refi);
    return std::clamp(c, 0.0, 0.9999);
}

inline double discount(int convention, double r, double t) {
    return convention == QMBS_DISCOUNT_CONTINUOUS ? std::exp(-r * t) : 1.0 / (1.0 + r * t);
}

void simulate_path(int path, const qmbs_pool& pool, const qmbs_rate_spec& rates, const qmbs_prepay_spec& pp,
                   const qmbs_sim_spec& sim, double* short_rate, double* interest_out, double* sched_out, double* prepay_out) {
    const int steps = pool.remaining_term;
    const uint64_t stream = sim.antithetic ? static_cast<uint64_t>(path / 2) : static_cast<uint64_t>(path);
    const double sign = (sim.antithetic && (path & 1) == 1) ? -1.0 : 1.0;
    Xoshiro256 rng(sim.seed, stream);

    const double phi = std::exp(-rates.kappa * rates.dt);
    const double stdev = ou_stddev(rates.kappa, rates.sigma, rates.dt);
    const double gross_monthly = pool.gross_rate / 12.0;
    const double net_monthly = pool.net_coupon / 12.0;

    const std::size_t offset = static_cast<std::size_t>(path) * steps;
    double x = 0.0, balance = pool.balance, burn = 0.0;
    for (int i = 0; i < steps; ++i) {
        const double r = rates.alpha[i] + x;
        const double mortgage_rate = rates.mortgage_intercept[i] + rates.mortgage_slope * x;
        short_rate[offset + i] = r;

        double interest = 0.0, scheduled = 0.0, prepaid = 0.0;
        if (balance > 0) {
            const int remaining = pool.remaining_term - i;
            const double payment = balance * annuity_factor(gross_monthly, remaining);
            scheduled = std::min(payment - balance * gross_monthly, balance);

            const double incentive = pool.gross_rate - mortgage_rate;
            const double c = cpr(pp, pool.age + i + 1, (pp.start_calendar_month + i) % 12, incentive, burn);
            const double smm = 1.0 - std::pow(1.0 - c, 1.0 / 12.0);
            prepaid = smm * (balance - scheduled);
            interest = balance * net_monthly;
            balance -= scheduled + prepaid;
            if (balance < 1e-12 * pool.balance) balance = 0.0;
            burn += std::max(incentive, 0.0) * rates.dt;
        }
        interest_out[offset + i] = interest;
        sched_out[offset + i] = scheduled;
        prepay_out[offset + i] = prepaid;

        const double z = sign * inverse_normal(rng.open_uniform());
        x = phi * x + stdev * z;
    }
}

template <class Fn>
void parallel_for(int count, int threads, Fn&& fn) {
    unsigned hw = std::thread::hardware_concurrency();
    int n = threads > 0 ? threads : static_cast<int>(hw == 0 ? 1 : hw);
    n = std::max(1, std::min(n, count));
    if (n == 1) {
        for (int i = 0; i < count; ++i) fn(i);
        return;
    }
    std::vector<std::thread> pool;
    pool.reserve(n);
    std::vector<std::exception_ptr> errors(n);
    for (int t = 0; t < n; ++t) {
        pool.emplace_back([&, t] {
            try {
                // Static contiguous chunks: work per path is uniform.
                const int begin = static_cast<int>(static_cast<long long>(count) * t / n);
                const int end = static_cast<int>(static_cast<long long>(count) * (t + 1) / n);
                for (int i = begin; i < end; ++i) fn(i);
            } catch (...) {
                errors[t] = std::current_exception();
            }
        });
    }
    for (auto& th : pool) th.join();
    for (auto& e : errors)
        if (e) std::rethrow_exception(e);
}

bool valid(const qmbs_pool& p, const qmbs_rate_spec& r, const qmbs_prepay_spec& pp, const qmbs_sim_spec& s) {
    if (!(p.balance > 0) || p.remaining_term <= 0 || p.age < 0) return false;
    if (!(p.gross_rate >= 0 && p.gross_rate <= 1) || !(p.net_coupon >= 0 && p.net_coupon <= 1)) return false;
    if (r.steps < p.remaining_term || !(r.dt > 0) || r.kappa < 0 || r.sigma < 0) return false;
    if (!r.alpha || !r.mortgage_intercept) return false;
    if (r.discounting != QMBS_DISCOUNT_CONTINUOUS && r.discounting != QMBS_DISCOUNT_SIMPLE) return false;
    if (pp.start_calendar_month < 0 || pp.start_calendar_month > 11) return false;
    if (s.paths <= 0 || (s.antithetic && (s.paths % 2) != 0)) return false;
    return true;
}

} // namespace

extern "C" {

QMBS_API int32_t qmbs_abi_version(void) { return QMBS_ABI_VERSION; }

QMBS_API const char* qmbs_version(void) { return QMBS_VERSION_STRING; }

QMBS_API int32_t qmbs_simulate(const qmbs_pool* pool, const qmbs_rate_spec* rates, const qmbs_prepay_spec* prepay,
                               const qmbs_sim_spec* sim, double* short_rate, double* interest,
                               double* scheduled_principal, double* prepayment) {
    if (!pool || !rates || !prepay || !sim || !short_rate || !interest || !scheduled_principal || !prepayment)
        return QMBS_NULL_ARGUMENT;
    if (!valid(*pool, *rates, *prepay, *sim)) return QMBS_INVALID_ARGUMENT;
    try {
        parallel_for(sim->paths, sim->threads, [&](int p) {
            simulate_path(p, *pool, *rates, *prepay, *sim, short_rate, interest, scheduled_principal, prepayment);
        });
        return QMBS_OK;
    } catch (...) {
        return QMBS_INTERNAL_ERROR;
    }
}

QMBS_API int32_t qmbs_present_values(const double* short_rate, int32_t paths, int32_t steps, double dt, int32_t discounting,
                                     double spread, double delay_years, const double* cashflows, int32_t threads,
                                     double* pv_out) {
    if (!short_rate || !cashflows || !pv_out) return QMBS_NULL_ARGUMENT;
    if (paths <= 0 || steps <= 0 || !(dt > 0)) return QMBS_INVALID_ARGUMENT;
    if (discounting != QMBS_DISCOUNT_CONTINUOUS && discounting != QMBS_DISCOUNT_SIMPLE) return QMBS_INVALID_ARGUMENT;
    try {
        parallel_for(paths, threads, [&](int p) {
            const std::size_t offset = static_cast<std::size_t>(p) * steps;
            double df = 1.0, pv = 0.0;
            for (int i = 0; i < steps; ++i) {
                const double r = short_rate[offset + i] + spread;
                df *= discount(discounting, r, dt);
                const double cf = cashflows[offset + i];
                if (cf == 0) continue;
                const double delay = delay_years > 0 ? discount(discounting, r, delay_years) : 1.0;
                pv += cf * df * delay;
            }
            pv_out[p] = pv;
        });
        return QMBS_OK;
    } catch (...) {
        return QMBS_INTERNAL_ERROR;
    }
}

} // extern "C"

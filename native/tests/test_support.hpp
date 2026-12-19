#pragma once

#include "qmbs/kernel.h"

#include <cmath>
#include <cstdio>
#include <vector>

namespace qmbs::test {

inline int failures = 0;

#define QMBS_CHECK(cond)                                                                  \
    do {                                                                                  \
        if (!(cond)) {                                                                    \
            std::fprintf(stderr, "%s:%d: CHECK failed: %s\n", __FILE__, __LINE__, #cond); \
            ++qmbs::test::failures;                                                       \
        }                                                                                 \
    } while (0)

#define QMBS_CHECK_NEAR(a, b, tol)                                                                          \
    do {                                                                                                    \
        const double _a = (a), _b = (b);                                                                    \
        if (!(std::fabs(_a - _b) <= (tol))) {                                                               \
            std::fprintf(stderr, "%s:%d: %s=%.15g vs %s=%.15g (tol %g)\n", __FILE__, __LINE__, #a, _a, #b, _b, \
                         static_cast<double>(tol));                                                          \
            ++qmbs::test::failures;                                                                         \
        }                                                                                                   \
    } while (0)

// The toy set-up from Section 12 of the theory notes: flat 4% short rate (Vasicek, theta = r0),
// mortgage rate = r + 1.7%, 6% turnover + 35% refinancing S-curve.
struct ToyCase {
    int steps = 360;
    std::vector<double> alpha, intercept;
    qmbs_pool pool{100.0, 0.065, 0.06, 360, 0};
    qmbs_rate_spec rates{};
    qmbs_prepay_spec prepay{};
    qmbs_sim_spec sim{1000, 42, 1, 0};

    explicit ToyCase(double r0 = 0.04, double sigma = 0.012) : alpha(360, r0), intercept(360, r0 + 0.017) {
        rates = {360, 1.0 / 12.0, 0.15, sigma, alpha.data(), intercept.data(), 1.0, QMBS_DISCOUNT_SIMPLE};
        prepay.turnover_cpr = 0.06;
        prepay.refi_max_cpr = 0.35;
        prepay.refi_midpoint = 0.0075;
        prepay.refi_slope = 200.0;
        prepay.ramp_months = 30.0;
        prepay.burnout_beta = 0.0;
        for (double& s : prepay.seasonality) s = 1.0;
        prepay.start_calendar_month = 0;
    }
};

} // namespace qmbs::test

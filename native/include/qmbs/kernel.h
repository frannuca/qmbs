/*
 * qmbs native kernel — C ABI.
 *
 * Hot loops of the MBS Monte Carlo engine: Gaussian short-rate path simulation fused with the pool cash-flow
 * recursion (theory notes, Sec. 4.5), and path-wise discounting (Eq. 2). The managed reference implementation
 * is src/Qmbs.Kernels/ManagedKernel.cs; both must produce identical numbers for the same inputs.
 *
 * Bump QMBS_ABI_VERSION whenever a struct layout or function signature changes, and update
 * NativeMethods.ExpectedAbiVersion in Qmbs.Kernels accordingly.
 */
#ifndef QMBS_KERNEL_H
#define QMBS_KERNEL_H

#include <stdint.h>

#if defined(_WIN32)
#  define QMBS_API __declspec(dllexport)
#else
#  define QMBS_API __attribute__((visibility("default")))
#endif

#define QMBS_ABI_VERSION 1

#ifdef __cplusplus
extern "C" {
#endif

typedef enum qmbs_status {
    QMBS_OK = 0,
    QMBS_NULL_ARGUMENT = 1,
    QMBS_INVALID_ARGUMENT = 2,
    QMBS_INTERNAL_ERROR = 3
} qmbs_status;

typedef enum qmbs_discounting {
    QMBS_DISCOUNT_CONTINUOUS = 0, /* exp(-r dt)      */
    QMBS_DISCOUNT_SIMPLE = 1      /* 1 / (1 + r dt)  */
} qmbs_discounting;

typedef struct qmbs_pool {
    double balance;        /* current balance B0                          */
    double gross_rate;     /* WAC, decimal                                */
    double net_coupon;     /* pass-through rate, decimal                  */
    int32_t remaining_term;/* WAM in months == number of simulated steps  */
    int32_t age;           /* WALA in months                              */
} qmbs_pool;

typedef struct qmbs_rate_spec {
    int32_t steps;                     /* grid length (>= remaining_term)           */
    double dt;                         /* step in years (1/12)                      */
    double kappa;                      /* mean reversion                            */
    double sigma;                      /* volatility                                */
    const double* alpha;               /* [steps] r_i = alpha[i] + x_i              */
    const double* mortgage_intercept;  /* [steps] R_i = intercept[i] + slope * x_i  */
    double mortgage_slope;
    int32_t discounting;               /* qmbs_discounting                          */
} qmbs_rate_spec;

typedef struct qmbs_prepay_spec {
    double turnover_cpr;
    double refi_max_cpr;
    double refi_midpoint;
    double refi_slope;
    double ramp_months;
    double burnout_beta;
    double seasonality[12];
    int32_t start_calendar_month; /* 0..11, calendar month of the first period */
} qmbs_prepay_spec;

typedef struct qmbs_sim_spec {
    int32_t paths;
    uint64_t seed;
    int32_t antithetic; /* non-zero: path 2k uses Z, path 2k+1 uses -Z */
    int32_t threads;    /* <= 0: hardware concurrency */
} qmbs_sim_spec;

QMBS_API int32_t qmbs_abi_version(void);
QMBS_API const char* qmbs_version(void);

/*
 * Simulates `sim->paths` paths of `pool->remaining_term` monthly steps. All outputs are row-major
 * [paths x remaining_term] buffers allocated by the caller.
 */
QMBS_API int32_t qmbs_simulate(const qmbs_pool* pool,
                               const qmbs_rate_spec* rates,
                               const qmbs_prepay_spec* prepay,
                               const qmbs_sim_spec* sim,
                               double* short_rate,
                               double* interest,
                               double* scheduled_principal,
                               double* prepayment);

/*
 * pv_out[p] = sum_i cashflows[p,i] * prod_{j<=i} d(short_rate[p,j] + spread) * d_delay(short_rate[p,i] + spread)
 */
QMBS_API int32_t qmbs_present_values(const double* short_rate,
                                     int32_t paths,
                                     int32_t steps,
                                     double dt,
                                     int32_t discounting,
                                     double spread,
                                     double delay_years,
                                     const double* cashflows,
                                     int32_t threads,
                                     double* pv_out);

#ifdef __cplusplus
}
#endif

#endif /* QMBS_KERNEL_H */

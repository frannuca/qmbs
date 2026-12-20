// Shared runner for the native tutorial: one executable per concept, each made of named steps run in order.
#pragma once

#include "../test_support.hpp"

#include <cstdio>
#include <initializer_list>

namespace qmbs::tutorial {

struct Step {
    const char* name;
    void (*run)();
};

// Runs every step, printing one line per step, and returns the process exit code (0 when all checks passed).
inline int run(const char* concept_title, std::initializer_list<Step> steps) {
    std::printf("== %s\n", concept_title);
    for (const Step& s : steps) {
        const int before = qmbs::test::failures;
        s.run();
        std::printf("  [%s] %s\n", qmbs::test::failures == before ? "ok" : "FAILED", s.name);
    }
    if (qmbs::test::failures) {
        std::fprintf(stderr, "%d check(s) failed\n", qmbs::test::failures);
        return 1;
    }
    return 0;
}

// Buffers for one qmbs_simulate call: row-major [paths x remaining_term], element (p, i) at p * steps + i.
struct Simulation {
    int paths, steps, status;
    std::vector<double> short_rate, interest, scheduled, prepayment;

    explicit Simulation(const qmbs::test::ToyCase& c)
        : paths(c.sim.paths), steps(c.pool.remaining_term),
          short_rate(static_cast<std::size_t>(paths) * steps), interest(short_rate.size()),
          scheduled(short_rate.size()), prepayment(short_rate.size()) {
        // Point at this case's own vectors: a copied ToyCase still holds the original's pointers.
        qmbs_rate_spec rates = c.rates;
        rates.alpha = c.alpha.data();
        rates.mortgage_intercept = c.intercept.data();
        status = qmbs_simulate(&c.pool, &rates, &c.prepay, &c.sim, short_rate.data(), interest.data(),
                               scheduled.data(), prepayment.data());
    }

    double at(const std::vector<double>& m, int p, int i) const { return m[static_cast<std::size_t>(p) * steps + i]; }
};

} // namespace qmbs::tutorial

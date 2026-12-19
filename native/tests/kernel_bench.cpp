// Quick throughput check: qmbs_kernel_bench [paths] [threads]
#include "test_support.hpp"

#include <chrono>
#include <cstdlib>

int main(int argc, char** argv) {
    qmbs::test::ToyCase c;
    c.sim.paths = argc > 1 ? std::atoi(argv[1]) : 20000;
    c.sim.threads = argc > 2 ? std::atoi(argv[2]) : 0;
    const std::size_t n = static_cast<std::size_t>(c.sim.paths) * 360;
    std::vector<double> sr(n), in(n), sp(n), pp(n), cf(n), pv(c.sim.paths);

    auto t0 = std::chrono::steady_clock::now();
    if (qmbs_simulate(&c.pool, &c.rates, &c.prepay, &c.sim, sr.data(), in.data(), sp.data(), pp.data()) != QMBS_OK) return 1;
    auto t1 = std::chrono::steady_clock::now();
    for (std::size_t k = 0; k < n; ++k) cf[k] = in[k] + sp[k] + pp[k];
    if (qmbs_present_values(sr.data(), c.sim.paths, 360, 1.0 / 12, QMBS_DISCOUNT_SIMPLE, 0.0, 0.0, cf.data(), c.sim.threads, pv.data()) != QMBS_OK) return 1;
    auto t2 = std::chrono::steady_clock::now();

    double mean = 0;
    for (double v : pv) mean += v;
    mean /= c.sim.paths;
    auto ms = [](auto a, auto b) { return std::chrono::duration<double, std::milli>(b - a).count(); };
    std::printf("paths=%d simulate=%.1fms discount=%.1fms price=%.4f\n", c.sim.paths, ms(t0, t1), ms(t1, t2), mean);
    return 0;
}

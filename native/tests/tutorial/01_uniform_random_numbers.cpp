// Tutorial 01 — Uniform random numbers (theory Sec. 8.1; code: native/src/numerics.hpp, Xoshiro256).
// Monte Carlo needs reproducible, independent uniforms. Each path p gets its own xoshiro256** generator seeded from
// (seed, stream = p) through splitmix64, so a path's numbers never depend on which thread simulates it. The C# twin is
// src/Qmbs.Core/Random/Xoshiro256StarStar.cs; both must produce the same bits.
#include "numerics.hpp"
#include "tutorial.hpp"

using qmbs::detail::splitmix64;
using qmbs::detail::Xoshiro256;

namespace {

void step1_splitmix64_expands_one_seed_into_well_mixed_words() {
    // Reference value of SplitMix64 started from 0 (Vigna's reference implementation).
    uint64_t state = 0;
    QMBS_CHECK(splitmix64(state) == 0xE220A8397B1DCDAFULL);
    QMBS_CHECK(state == 0x9E3779B97F4A7C15ULL); // the state advances by the golden-ratio increment
}

void step2_same_seed_and_stream_give_the_same_sequence() {
    Xoshiro256 a(42, 7), b(42, 7);
    for (int i = 0; i < 1000; ++i) QMBS_CHECK(a.next() == b.next());
}

void step3_different_streams_give_different_sequences() {
    // Path k and path k+1 must not share numbers, or they would not be independent draws.
    Xoshiro256 a(42, 0), b(42, 1);
    int equal = 0;
    for (int i = 0; i < 1000; ++i) equal += a.next() == b.next();
    QMBS_CHECK(equal == 0);
}

void step4_open_uniforms_never_hit_zero_or_one() {
    // 53 random bits + 0.5, scaled by 2^-53: the smallest value is 2^-54, the largest 1 − 2^-54. The inverse normal
    // of tutorial 02 is therefore always finite.
    Xoshiro256 g(1, 0);
    for (int i = 0; i < 1'000'000; ++i) {
        const double u = g.open_uniform();
        QMBS_CHECK(u > 0.0 && u < 1.0);
    }
}

void step5_uniforms_have_mean_one_half_and_variance_one_twelfth() {
    Xoshiro256 g(2026, 0);
    const int n = 1'000'000;
    double sum = 0, sum2 = 0;
    for (int i = 0; i < n; ++i) {
        const double u = g.open_uniform();
        sum += u;
        sum2 += u * u;
    }
    const double mean = sum / n, var = sum2 / n - mean * mean;
    QMBS_CHECK_NEAR(mean, 0.5, 2e-3);        // standard error ≈ 0.29 / 1000
    QMBS_CHECK_NEAR(var, 1.0 / 12.0, 1e-3);
}

} // namespace

int main() {
    return qmbs::tutorial::run("Uniform random numbers", {
        {"splitmix64 expands one seed into well-mixed words", step1_splitmix64_expands_one_seed_into_well_mixed_words},
        {"same seed and stream give the same sequence", step2_same_seed_and_stream_give_the_same_sequence},
        {"different streams give different sequences", step3_different_streams_give_different_sequences},
        {"open uniforms never hit zero or one", step4_open_uniforms_never_hit_zero_or_one},
        {"uniforms have mean 1/2 and variance 1/12", step5_uniforms_have_mean_one_half_and_variance_one_twelfth},
    });
}

// Tutorial 02 — Inverse-normal sampling (theory Sec. 7.2, 8.1; code: native/src/numerics.hpp, inverse_normal).
// The rate shocks Z ~ N(0,1) are produced by inversion, Z = Φ⁻¹(U), with Wichura's AS 241 algorithm (relative error
// ~1e-16). Inversion (rather than Box–Muller) maps one uniform to one normal, which keeps antithetic pairs exact:
// Φ⁻¹(1 − U) = −Φ⁻¹(U). C# twin: Qmbs.Core.Numerics.NormalDistribution.InverseCdf.
#include "numerics.hpp"
#include "tutorial.hpp"

using qmbs::detail::inverse_normal;
using qmbs::detail::Xoshiro256;

namespace {

void step1_known_quantiles() {
    QMBS_CHECK_NEAR(inverse_normal(0.5), 0.0, 1e-16);
    QMBS_CHECK_NEAR(inverse_normal(0.975), 1.959963984540054, 1e-14);   // the 95% two-sided quantile
    QMBS_CHECK_NEAR(inverse_normal(0.8413447460685429), 1.0, 1e-13);   // Φ(1)
    QMBS_CHECK_NEAR(inverse_normal(1e-10), -6.361340902404056, 1e-12); // the far tail branch
}

void step2_the_function_is_odd_around_one_half() {
    for (double p : {0.001, 0.1, 0.3, 0.49})
        QMBS_CHECK_NEAR(inverse_normal(p), -inverse_normal(1.0 - p), 1e-12);

    // But not in the far tail: 1 − 1e-12 is not representable, so Φ⁻¹(1 − U) drifts in the 6th digit. This is why
    // the kernel builds the antithetic partner as −Φ⁻¹(U) (sign flip on Z) instead of Φ⁻¹(1 − U).
    const double p = 1e-12;
    QMBS_CHECK(std::fabs(inverse_normal(p) + inverse_normal(1.0 - p)) > 1e-7);
}

void step3_the_function_is_increasing() {
    double previous = inverse_normal(1e-15);
    for (int k = 1; k < 1000; ++k) {
        const double z = inverse_normal(k / 1000.0);
        QMBS_CHECK(z > previous);
        previous = z;
    }
}

void step4_inverted_uniforms_are_standard_normal() {
    Xoshiro256 g(7, 0);
    const int n = 1'000'000;
    double sum = 0, sum2 = 0, sum4 = 0;
    int below = 0;
    for (int i = 0; i < n; ++i) {
        const double z = inverse_normal(g.open_uniform());
        sum += z;
        sum2 += z * z;
        sum4 += z * z * z * z;
        below += z < 1.959963984540054;
    }
    QMBS_CHECK_NEAR(sum / n, 0.0, 4e-3);
    QMBS_CHECK_NEAR(sum2 / n, 1.0, 5e-3);
    QMBS_CHECK_NEAR(sum4 / n, 3.0, 3e-2); // normal kurtosis
    QMBS_CHECK_NEAR(static_cast<double>(below) / n, 0.975, 5e-4);
}

} // namespace

int main() {
    return qmbs::tutorial::run("Inverse-normal sampling", {
        {"known quantiles", step1_known_quantiles},
        {"the function is odd around one half (antithetic symmetry)", step2_the_function_is_odd_around_one_half},
        {"the function is increasing", step3_the_function_is_increasing},
        {"inverted uniforms are standard normal", step4_inverted_uniforms_are_standard_normal},
    });
}

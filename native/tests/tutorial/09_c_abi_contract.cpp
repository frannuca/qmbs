// Tutorial 09 — The C ABI contract (code: native/include/qmbs/kernel.h, src/Qmbs.Kernels/NativeMethods.cs).
// .NET (and Python via ctypes in notebooks/qmbs_nb.py) call the kernel through plain C: fixed-layout structs, caller-
// allocated row-major buffers, integer status codes and no exceptions across the boundary. Changing a struct means
// bumping QMBS_ABI_VERSION, which the .NET side checks before using the library.
#include "tutorial.hpp"

#include <cstddef>
#include <cstring>

using qmbs::test::ToyCase;
using qmbs::tutorial::Simulation;

namespace {

void step1_the_library_reports_its_abi_and_version() {
    QMBS_CHECK(qmbs_abi_version() == QMBS_ABI_VERSION);
    QMBS_CHECK(qmbs_abi_version() == 1); // NativeMethods.ExpectedAbiVersion must match
    QMBS_CHECK(std::strlen(qmbs_version()) > 0);
}

void step2_struct_layouts_are_fixed() {
    // These offsets are what [StructLayout(LayoutKind.Sequential)] in C# and ctypes.Structure in Python assume.
    QMBS_CHECK(offsetof(qmbs_pool, balance) == 0);
    QMBS_CHECK(offsetof(qmbs_pool, remaining_term) == 24);
    QMBS_CHECK(sizeof(qmbs_pool) == 32);
    QMBS_CHECK(offsetof(qmbs_sim_spec, seed) == 8); // int32 paths, 4 bytes padding, uint64 seed
    QMBS_CHECK(sizeof(qmbs_prepay_spec) == 6 * 8 + 12 * 8 + 8);
}

void step3_buffers_are_row_major_paths_by_steps() {
    // Element (path p, month i) lives at p * steps + i; the caller owns and sizes every buffer.
    ToyCase c;
    c.sim.paths = 4;
    Simulation s(c);
    QMBS_CHECK(s.status == QMBS_OK);
    QMBS_CHECK(s.short_rate.size() == 4u * 360u);
    QMBS_CHECK(s.short_rate[2 * 360 + 0] == 0.04); // month 0 of path 2: every path starts at r0
    QMBS_CHECK(s.short_rate[2 * 360 + 1] != s.short_rate[1 * 360 + 1]); // month 1 of paths 2 and 1 differ
}

void step4_errors_are_status_codes_not_exceptions() {
    ToyCase c;
    std::vector<double> buf(static_cast<std::size_t>(c.sim.paths) * 360);
    QMBS_CHECK(qmbs_simulate(nullptr, &c.rates, &c.prepay, &c.sim, buf.data(), buf.data(), buf.data(), buf.data()) == QMBS_NULL_ARGUMENT);

    ToyCase odd;
    odd.sim.paths = 3; // antithetic pairs need an even count
    QMBS_CHECK(Simulation(odd).status == QMBS_INVALID_ARGUMENT);

    ToyCase short_grid;
    short_grid.rates.steps = 120; // the rate grid must cover the pool's remaining term
    QMBS_CHECK(Simulation(short_grid).status == QMBS_INVALID_ARGUMENT);

    double pv = 0, r = 0.05, cf = 1;
    QMBS_CHECK(qmbs_present_values(&r, 1, 1, 1.0 / 12, 7, 0, 0, &cf, 1, &pv) == QMBS_INVALID_ARGUMENT); // unknown convention
}

} // namespace

int main() {
    return qmbs::tutorial::run("C ABI contract", {
        {"the library reports its ABI and version", step1_the_library_reports_its_abi_and_version},
        {"struct layouts are fixed", step2_struct_layouts_are_fixed},
        {"buffers are row-major paths x steps", step3_buffers_are_row_major_paths_by_steps},
        {"errors are status codes, not exceptions", step4_errors_are_status_codes_not_exceptions},
    });
}

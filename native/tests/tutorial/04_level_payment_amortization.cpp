// Tutorial 04 — Level-payment amortization (theory Sec. 2: Thm. 2.2, Cor. 2.3, Lemma 2.5; code: kernel.cpp
// annuity_factor and the top of the simulate_path loop).
// Each month the kernel recomputes the payment from the current balance and the remaining term:
//   payment = B_i · r / (1 − (1+r)^−(N−i)),  scheduled = payment − B_i · r.
// With no prepayment that is the textbook level-payment mortgage, which this tutorial checks against closed forms.
#include "tutorial.hpp"

using qmbs::test::ToyCase;
using qmbs::tutorial::Simulation;

namespace {

constexpr double kRate = 0.065 / 12.0;
constexpr int kTerm = 360;

ToyCase no_prepayment() {
    ToyCase c(0.04, 0.0);
    c.prepay.turnover_cpr = 0;
    c.prepay.refi_max_cpr = 0;
    c.pool.net_coupon = c.pool.gross_rate; // investors earn the note rate: the pure loan
    c.sim = {2, 1, 1, 1};
    return c;
}

double level_payment() { return 100.0 * kRate / (1.0 - std::pow(1.0 + kRate, -kTerm)); }

void step1_every_payment_is_the_same_level_amount() {
    Simulation s(no_prepayment());
    QMBS_CHECK(s.status == QMBS_OK);
    for (int i = 0; i < kTerm; ++i) QMBS_CHECK_NEAR(s.at(s.interest, 0, i) + s.at(s.scheduled, 0, i), level_payment(), 1e-10);
    QMBS_CHECK_NEAR(level_payment() * 1000, 632.068, 1e-3); // $632.07 a month per $100,000
}

void step2_interest_is_charged_on_the_balance_before_the_payment() {
    Simulation s(no_prepayment());
    double balance = 100;
    for (int i = 0; i < kTerm; ++i) {
        QMBS_CHECK_NEAR(s.at(s.interest, 0, i), balance * kRate, 1e-11);
        balance -= s.at(s.scheduled, 0, i);
    }
    QMBS_CHECK_NEAR(balance, 0.0, 1e-9); // fully repaid at maturity
}

void step3_the_balance_follows_the_closed_form() {
    // Cor. 2.3: B_t = B·((1+r)^N − (1+r)^t) / ((1+r)^N − 1).
    Simulation s(no_prepayment());
    double balance = 100;
    const double gn = std::pow(1 + kRate, kTerm);
    for (int t = 1; t <= kTerm; ++t) {
        balance -= s.at(s.scheduled, 0, t - 1);
        QMBS_CHECK_NEAR(balance, 100 * (gn - std::pow(1 + kRate, t)) / (gn - 1), 1e-9);
    }
}

void step4_scheduled_principal_grows_by_one_plus_r_each_month() {
    // Prop. 2.4: early payments are mostly interest, late ones mostly principal.
    Simulation s(no_prepayment());
    for (int i = 0; i + 1 < kTerm; ++i)
        QMBS_CHECK_NEAR(s.at(s.scheduled, 0, i + 1), s.at(s.scheduled, 0, i) * (1 + kRate), 1e-11);
}

void step5_the_investor_receives_the_net_coupon_not_the_note_rate() {
    // Net coupon 6% on a 6.5% loan: same principal, interest scaled by 6/6.5. The 0.5% fee never reaches the pool.
    ToyCase c = no_prepayment();
    c.pool.net_coupon = 0.06;
    Simulation net(c), gross(no_prepayment());
    for (int i = 0; i < kTerm; ++i) {
        QMBS_CHECK(net.at(net.scheduled, 0, i) == gross.at(gross.scheduled, 0, i));
        QMBS_CHECK_NEAR(net.at(net.interest, 0, i), gross.at(gross.interest, 0, i) * 0.06 / 0.065, 1e-12);
    }
}

} // namespace

int main() {
    return qmbs::tutorial::run("Level-payment amortization", {
        {"every payment is the same level amount", step1_every_payment_is_the_same_level_amount},
        {"interest is charged on the balance before the payment", step2_interest_is_charged_on_the_balance_before_the_payment},
        {"the balance follows the closed form", step3_the_balance_follows_the_closed_form},
        {"scheduled principal grows by (1 + r) each month", step4_scheduled_principal_grows_by_one_plus_r_each_month},
        {"the investor receives the net coupon, not the note rate", step5_the_investor_receives_the_net_coupon_not_the_note_rate},
    });
}

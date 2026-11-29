using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Domain.Tests.Finance;

/// <summary>Phase 4a: an Admin records the result confirmed with the provider (D-109, D-112).</summary>
public class AdminPaymentResultTests
{
    private const int MaxRetries = 3;
    private static readonly DateTime Now = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan MaxDuration = TimeSpan.FromDays(3);

    // ---- Escrow states that need an Admin

    private static EscrowPayment Authorized()
    {
        var payment = EscrowPayment.Open(Guid.NewGuid(), Guid.NewGuid(), 100m, Now).Value;
        payment.RecordAuthorizationSucceeded(1, "auth-1", Now);
        return payment;
    }

    private static EscrowPayment CaptureTimedOut()
    {
        var payment = Authorized();
        payment.BeginCapture(1, Now);
        payment.RecordCaptureOutcomeUnknown(1, 0, Now);
        payment.RecordConfirmationStillUnknown(MaxDuration, Now + MaxDuration).ShouldBeTrue();
        payment.ClearDomainEvents();
        return payment;
    }

    private static EscrowPayment AuthorizationTimedOut()
    {
        var payment = EscrowPayment.Open(Guid.NewGuid(), Guid.NewGuid(), 100m, Now).Value;
        payment.RecordAuthorizationOutcomeUnknown(1, Now);
        payment.RecordConfirmationStillUnknown(MaxDuration, Now + MaxDuration).ShouldBeTrue();
        payment.ClearDomainEvents();
        return payment;
    }

    private static EscrowPayment VoidFailed()
    {
        var payment = Authorized();
        payment.BeginVoid(Now).ShouldBeTrue();
        payment.RecordVoidDeclined("void_declined", Now);
        payment.ClearDomainEvents();
        return payment;
    }

    private static EscrowPayment RefundFailed()
    {
        var payment = Authorized();
        payment.BeginCapture(1, Now);
        payment.RecordCaptureOutcomeUnknown(1, 0, Now);
        payment.RecordCaptureConfirmed("capture-1", hireStillActive: false, Now).ShouldBeTrue();
        payment.RecordRefundDeclined("refund_declined", Now);
        payment.ClearDomainEvents();
        return payment;
    }

    public static TheoryData<string> StuckStates() => ["capture", "authorization", "void", "refund"];

    private static EscrowPayment Stuck(string kind) => kind switch
    {
        "capture" => CaptureTimedOut(),
        "authorization" => AuthorizationTimedOut(),
        "void" => VoidFailed(),
        _ => RefundFailed(),
    };

    [Theory]
    [MemberData(nameof(StuckStates))]
    public void Given_payment_that_needs_an_Admin_Then_the_stuck_operation_and_its_key_are_known(string kind)
    {
        var payment = Stuck(kind);

        payment.NeedsAdmin.ShouldBeTrue();
        var (operation, key) = kind switch
        {
            "capture" => (PaymentOperation.Capture, $"{payment.Id}:capture-1"),
            "authorization" => (PaymentOperation.Authorize, $"{payment.Id}:authorize-1"),
            "void" => (PaymentOperation.Void, $"{payment.Id}:void-1"),
            _ => (PaymentOperation.Refund, $"{payment.Id}:refund-1"),
        };
        payment.StuckOperation.ShouldBe(operation);
        payment.StuckOperationKey().ShouldBe(key);
    }

    [Fact]
    public void Given_payment_that_needs_no_Admin_When_Admin_records_a_result_Then_NotWaitingForAdmin()
    {
        var payment = Authorized();

        payment.StuckOperation.ShouldBeNull();
        payment.RecordAdminSucceeded("ref", hireStillActive: true, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotWaitingForAdmin);
        payment.RecordAdminDidNotHappen(Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotWaitingForAdmin);
    }

    // A: the second result for the same item is refused.
    [Theory]
    [MemberData(nameof(StuckStates))]
    public void Given_result_already_recorded_When_Admin_records_again_Then_NotWaitingForAdmin(string kind)
    {
        var payment = Stuck(kind);
        payment.RecordAdminDidNotHappen(Now).IsError.ShouldBeFalse();

        payment.NeedsAdmin.ShouldBeFalse();
        payment.RecordAdminDidNotHappen(Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotWaitingForAdmin);
        payment.RecordAdminSucceeded("ref", hireStillActive: true, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotWaitingForAdmin);
    }

    // ---- Capture

    [Fact]
    public void Given_capture_timed_out_When_Admin_records_succeeded_and_hire_active_Then_EscrowFunded()
    {
        var payment = CaptureTimedOut();

        payment.RecordAdminSucceeded("provider-capture", hireStillActive: true, Now).Value.ShouldBe(AdminFollowUp.None);

        payment.Status.ShouldBe(EscrowPaymentStatus.Funded);
        payment.NeedsAdmin.ShouldBeFalse();
        payment.GatewayCaptureReference.ShouldBe("provider-capture");
        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowFunded>();
    }

    // C: taken for a cancelled hire -> the money goes back.
    [Fact]
    public void Given_capture_timed_out_When_Admin_records_succeeded_and_hire_cancelled_Then_refund_starts()
    {
        var payment = CaptureTimedOut();

        payment.RecordAdminSucceeded("provider-capture", hireStillActive: false, Now).Value.ShouldBe(AdminFollowUp.StartRefund);

        payment.Status.ShouldBe(EscrowPaymentStatus.Refunding);
        payment.RefundIdempotencyKey().ShouldBe($"{payment.Id}:refund-1");
        payment.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_capture_timed_out_When_Admin_records_did_not_happen_Then_EscrowFundingFailed_and_a_new_attempt_may_start()
    {
        var payment = CaptureTimedOut();

        payment.RecordAdminDidNotHappen(Now).Value.ShouldBe(AdminFollowUp.None);

        payment.Status.ShouldBe(EscrowPaymentStatus.FundingFailed);
        payment.LastFailureCode.ShouldBe(EscrowPayment.AdminDidNotHappenCode);
        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowFundingFailed>();
        payment.HasHoldToVoidBeforeNewAttempt.ShouldBeTrue(); // D-083: the hold of attempt 1 is voided first
    }

    // ---- Authorization

    [Fact]
    public void Given_authorization_timed_out_When_Admin_records_succeeded_Then_the_hold_is_not_used_and_must_be_voided()
    {
        var payment = AuthorizationTimedOut();

        payment.RecordAdminSucceeded("provider-auth", hireStillActive: true, Now).Value.ShouldBe(AdminFollowUp.VoidHoldIfHireCancelled);

        payment.Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        payment.GatewayAuthorizationReference.ShouldBe("provider-auth");
        payment.HasHoldToVoidBeforeNewAttempt.ShouldBeTrue();
        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAuthorizationFailed>().ConfirmedLater.ShouldBeTrue();
    }

    [Fact]
    public void Given_authorization_timed_out_When_Admin_records_did_not_happen_Then_the_next_attempt_gets_a_new_key()
    {
        var payment = AuthorizationTimedOut();

        payment.RecordAdminDidNotHappen(Now).Value.ShouldBe(AdminFollowUp.None);

        payment.Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        payment.HasHoldToVoidBeforeNewAttempt.ShouldBeFalse();
        payment.BeginAuthorization(Now).IsError.ShouldBeFalse();
        payment.AuthorizationIdempotencyKey().ShouldBe($"{payment.Id}:authorize-2");
    }

    // ---- Void

    [Fact]
    public void Given_void_failed_When_Admin_records_succeeded_Then_AuthorizationVoided_without_a_gateway_call()
    {
        var payment = VoidFailed();

        payment.RecordAdminSucceeded("provider-void", hireStillActive: false, Now).Value.ShouldBe(AdminFollowUp.None);

        payment.Status.ShouldBe(EscrowPaymentStatus.Voided);
        payment.GatewayVoidReference.ShouldBe("provider-void");
        payment.LastFailureCode.ShouldBeNull();
        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<AuthorizationVoided>();
    }

    // B: a new key only after "did not happen".
    [Fact]
    public void Given_void_failed_When_Admin_records_did_not_happen_Then_void_starts_again_with_a_new_key()
    {
        var payment = VoidFailed();
        payment.VoidIdempotencyKey().ShouldBe($"{payment.Id}:void-1");

        payment.RecordAdminDidNotHappen(Now).Value.ShouldBe(AdminFollowUp.StartVoid);

        payment.Status.ShouldBe(EscrowPaymentStatus.Voiding);
        payment.GatewayRetryCount.ShouldBe(0);
        payment.VoidIdempotencyKey().ShouldBe($"{payment.Id}:void-1-2");
        payment.BeginVoid(Now).ShouldBeTrue();
        payment.RecordVoidSucceeded("void-2", Now);
        payment.Status.ShouldBe(EscrowPaymentStatus.Voided);
    }

    // ---- Refund

    [Fact]
    public void Given_refund_failed_When_Admin_records_succeeded_Then_EscrowRefunded_without_a_gateway_call()
    {
        var payment = RefundFailed();

        payment.RecordAdminSucceeded("provider-refund", hireStillActive: false, Now).Value.ShouldBe(AdminFollowUp.None);

        payment.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        payment.GatewayRefundReference.ShouldBe("provider-refund");
        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowRefunded>();
    }

    [Fact]
    public void Given_refund_failed_When_Admin_records_did_not_happen_Then_refund_starts_again_with_a_new_key()
    {
        var payment = RefundFailed();

        payment.RecordAdminDidNotHappen(Now).Value.ShouldBe(AdminFollowUp.StartRefund);

        payment.Status.ShouldBe(EscrowPaymentStatus.Refunding);
        payment.RefundIdempotencyKey().ShouldBe($"{payment.Id}:refund-1-2");
        payment.RecordRefundOutcomeUnknown(30, Now).ShouldBe(GatewayRetryDecision.Retry);
        payment.RefundIdempotencyKey().ShouldBe($"{payment.Id}:refund-1-2"); // retries keep the key
    }

    // ---- Payout

    private static Payout FailedPayout()
    {
        var payout = Payout.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100m, 10m, Now).Value;
        for (var retry = 0; retry < MaxRetries; retry++)
        {
            payout.RecordOutcomeUnknown(1, MaxRetries, Now).ShouldBe(GatewayRetryDecision.Retry);
        }

        payout.RecordOutcomeUnknown(1, MaxRetries, Now).ShouldBe(GatewayRetryDecision.GaveUp);
        payout.ClearDomainEvents();
        return payout;
    }

    [Fact]
    public void Given_payout_failed_When_Admin_records_succeeded_Then_fee_deducted_and_paid_out()
    {
        var payout = FailedPayout();
        payout.IsWaitingForAdmin.ShouldBeTrue();

        payout.RecordAdminSucceeded("provider-payout", Now).IsError.ShouldBeFalse();

        payout.Status.ShouldBe(PayoutStatus.PaidOut);
        payout.NeedsAdmin.ShouldBeFalse();
        payout.GatewayReference.ShouldBe("provider-payout");
        payout.DomainEvents.Select(e => e.GetType()).ShouldBe([typeof(PlatformFeeDeducted), typeof(ContractorPaidOut)]);
    }

    // B: the payout key changes only after "did not happen".
    [Fact]
    public void Given_payout_failed_When_Admin_records_did_not_happen_Then_next_attempt_has_a_new_key_and_fresh_retries()
    {
        var payout = FailedPayout();
        var oldKey = payout.IdempotencyKey();

        payout.RecordAdminDidNotHappen(Now).Value.ShouldBe(2);

        payout.Status.ShouldBe(PayoutStatus.Paying);
        payout.RetryCount.ShouldBe(0);
        payout.IdempotencyKey().ShouldNotBe(oldKey);
        payout.IdempotencyKey().ShouldEndWith(":payout-2");
        payout.BeginAttempt(2, Now).ShouldBeTrue();
        payout.BeginAttempt(1, Now).ShouldBeFalse();
    }

    [Fact]
    public void Given_payout_not_failed_When_Admin_records_a_result_Then_NotWaitingForAdmin()
    {
        var payout = Payout.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100m, 10m, Now).Value;

        payout.RecordAdminSucceeded("ref", Now).FirstError.ShouldBe(DomainErrors.Payout.NotWaitingForAdmin);
        payout.RecordAdminDidNotHappen(Now).FirstError.ShouldBe(DomainErrors.Payout.NotWaitingForAdmin);

        var failed = FailedPayout();
        failed.RecordAdminDidNotHappen(Now).IsError.ShouldBeFalse();
        failed.RecordAdminDidNotHappen(Now).FirstError.ShouldBe(DomainErrors.Payout.NotWaitingForAdmin); // A
    }

    [Fact]
    public void Audit_entry_keeps_values_within_their_column_length()
    {
        var entry = PaymentAuditEntry.Create(Guid.NewGuid(), null, PaymentAuditKind.AdminRecordedResult, PaymentOperation.Refund,
            "key", "DidNotHappen", new string('r', 300), null, Guid.NewGuid(), "  " + new string('n', 1200), Now);

        entry.Reference!.Length.ShouldBe(PaymentAuditEntry.ValueLength);
        entry.Note!.Length.ShouldBe(PaymentAuditEntry.NoteLength);
        entry.Note.ShouldStartWith("n");
    }
}

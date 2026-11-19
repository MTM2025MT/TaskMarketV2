using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Domain.Tests.Finance;

/// <summary>Rows 2.1 and 2.2 and the EscrowPayment rules of spec section 9 that apply in Phase 3a.</summary>
public class EscrowPaymentTests
{
    private static readonly DateTime Now = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = Now.AddMinutes(5);
    private static readonly Guid ContractId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();

    private static EscrowPayment Authorizing() => EscrowPayment.Open(ContractId, CustomerId, 150m, Now).Value;

    private static EscrowPayment Authorized()
    {
        var payment = Authorizing();
        payment.RecordAuthorizationSucceeded(1, "auth-1", Now);
        payment.ClearDomainEvents();
        return payment;
    }

    private static EscrowPayment Capturing()
    {
        var payment = Authorized();
        payment.BeginCapture(1, Now);
        return payment;
    }

    private static EscrowPayment FundingFailed()
    {
        var payment = Capturing();
        payment.RecordCaptureDeclined(1, "insufficient_funds", Now);
        payment.ClearDomainEvents();
        return payment;
    }

    /// <summary>D-083: the hold of the failed attempt is voided before the customer's next attempt.</summary>
    private static EscrowPayment FundingFailedWithHoldVoided()
    {
        var payment = FundingFailed();
        payment.RecordPreviousAuthorizationVoided("void-1", Now);
        payment.ClearDomainEvents();
        return payment;
    }

    private static EscrowPayment AwaitingConfirmation()
    {
        var payment = Capturing();
        payment.RecordCaptureOutcomeUnknown(1, 0, Now);
        payment.ClearDomainEvents();
        return payment;
    }

    private static EscrowPayment Funded()
    {
        var payment = Capturing();
        payment.RecordCaptureSucceeded(1, "capture-1", Now);
        payment.ClearDomainEvents();
        return payment;
    }

    [Fact]
    public void Given_contract_When_first_authorization_starts_Then_payment_is_Authorizing_without_an_event()
    {
        var payment = Authorizing();

        payment.Status.ShouldBe(EscrowPaymentStatus.Authorizing);
        payment.AuthorizationAttempt.ShouldBe(1);
        payment.Amount.ShouldBe(150m);
        payment.JobContractId.ShouldBe(ContractId);
        payment.CustomerAccountId.ShouldBe(CustomerId);
        payment.CreatedAtUtc.ShouldBe(Now);
        payment.DomainEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Given_non_positive_amount_When_Open_Then_error(int amount)
    {
        EscrowPayment.Open(ContractId, CustomerId, amount, Now).FirstError
            .ShouldBe(DomainErrors.EscrowPayment.AmountMustBePositive);
    }

    // Spec section 5: key = {EscrowPaymentId}:{operation} (D-071: the operation carries the attempt).
    [Fact]
    public void Idempotency_keys_contain_the_payment_id_the_operation_and_the_attempt()
    {
        var payment = FundingFailedWithHoldVoided();
        payment.CaptureIdempotencyKey().ShouldBe($"{payment.Id}:capture-1");
        payment.VoidIdempotencyKey().ShouldBe($"{payment.Id}:void-1");
        payment.RefundIdempotencyKey().ShouldBe($"{payment.Id}:refund-1");

        payment.BeginAuthorization(Later);

        payment.AuthorizationIdempotencyKey().ShouldBe($"{payment.Id}:authorize-2");
        payment.CaptureIdempotencyKey().ShouldBe($"{payment.Id}:capture-2");
    }

    // 2.1 Customer AuthorizePaymentMethod -> PaymentMethodAuthorized
    [Fact]
    public void Given_authorizing_When_gateway_authorizes_Then_PaymentMethodAuthorized()
    {
        var payment = Authorizing();

        payment.RecordAuthorizationSucceeded(1, "auth-1", Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentMethodAuthorized>();
        evt.EscrowPaymentId.ShouldBe(payment.Id);
        evt.JobContractId.ShouldBe(ContractId);
        evt.CustomerAccountId.ShouldBe(CustomerId);
        evt.Amount.ShouldBe(150m);
        evt.AuthorizationAttempt.ShouldBe(1);
        evt.OccurredOnUtc.ShouldBe(Later);
        payment.Status.ShouldBe(EscrowPaymentStatus.Authorized);
        payment.GatewayAuthorizationReference.ShouldBe("auth-1");
        payment.AuthorizedAtUtc.ShouldBe(Later);
    }

    // 2.1 Customer AuthorizePaymentMethod -> PaymentAuthorizationFailed
    [Fact]
    public void Given_authorizing_When_gateway_declines_Then_PaymentAuthorizationFailed()
    {
        var payment = Authorizing();

        payment.RecordAuthorizationDeclined(1, "card_declined", Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAuthorizationFailed>();
        evt.EscrowPaymentId.ShouldBe(payment.Id);
        evt.AuthorizationAttempt.ShouldBe(1);
        evt.FailureCode.ShouldBe("card_declined");
        payment.Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        payment.LastFailureCode.ShouldBe("card_declined");
    }

    [Fact]
    public void Given_failed_authorization_When_customer_retries_Then_a_new_attempt_starts()
    {
        var payment = Authorizing();
        payment.RecordAuthorizationDeclined(1, "card_declined", Now);

        payment.BeginAuthorization(Later).IsError.ShouldBeFalse();

        payment.Status.ShouldBe(EscrowPaymentStatus.Authorizing);
        payment.AuthorizationAttempt.ShouldBe(2);
        payment.LastFailureCode.ShouldBeNull();
        payment.AuthorizationIdempotencyKey().ShouldBe($"{payment.Id}:authorize-2");
    }

    // D-073: an unknown outcome is repeated with the same key.
    [Fact]
    public void Given_authorization_with_unknown_outcome_When_customer_retries_Then_the_same_attempt_resumes()
    {
        var payment = Authorizing();

        payment.BeginAuthorization(Later).IsError.ShouldBeFalse();

        payment.Status.ShouldBe(EscrowPaymentStatus.Authorizing);
        payment.AuthorizationAttempt.ShouldBe(1);
    }

    [Fact]
    public void Given_authorized_capturing_or_funded_When_BeginAuthorization_Then_AlreadyAuthorized()
    {
        foreach (var payment in new[] { Authorized(), Capturing(), Funded() })
        {
            payment.BeginAuthorization(Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.AlreadyAuthorized);
        }
    }

    [Fact]
    public void Given_settled_or_older_attempt_When_authorization_result_arrives_Then_nothing_happens()
    {
        var payment = Authorized();
        payment.RecordAuthorizationSucceeded(1, "other", Later);
        payment.RecordAuthorizationDeclined(1, "late", Later);
        payment.DomainEvents.ShouldBeEmpty();
        payment.GatewayAuthorizationReference.ShouldBe("auth-1");

        var retried = FundingFailedWithHoldVoided();
        retried.BeginAuthorization(Later);
        retried.RecordAuthorizationSucceeded(1, "old-attempt", Later);
        retried.Status.ShouldBe(EscrowPaymentStatus.Authorizing);
        retried.DomainEvents.ShouldBeEmpty();
    }

    // Rule: CaptureEscrowFunds only after PaymentMethodAuthorized.
    [Fact]
    public void Given_no_authorization_When_BeginCapture_Then_NotAuthorized()
    {
        Authorizing().BeginCapture(1, Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotAuthorized);

        var failed = Authorizing();
        failed.RecordAuthorizationDeclined(1, "card_declined", Now);
        failed.BeginCapture(1, Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotAuthorized);

        FundingFailed().BeginCapture(1, Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotAuthorized);
        Funded().BeginCapture(1, Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotAuthorized);
    }

    [Fact]
    public void Given_authorized_When_BeginCapture_for_another_attempt_Then_NotAuthorized()
    {
        Authorized().BeginCapture(2, Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotAuthorized);
    }

    [Fact]
    public void Given_authorized_When_BeginCapture_Then_Capturing_and_it_can_be_resumed()
    {
        var payment = Authorized();

        payment.BeginCapture(1, Later).IsError.ShouldBeFalse();
        payment.Status.ShouldBe(EscrowPaymentStatus.Capturing);
        payment.DomainEvents.ShouldBeEmpty();

        payment.BeginCapture(1, Later).IsError.ShouldBeFalse();
        payment.Status.ShouldBe(EscrowPaymentStatus.Capturing);
    }

    // 2.2 System CaptureEscrowFunds -> EscrowFunded
    [Fact]
    public void Given_capturing_When_gateway_captures_Then_EscrowFunded()
    {
        var payment = Capturing();

        payment.RecordCaptureSucceeded(1, "capture-1", Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowFunded>();
        evt.EscrowPaymentId.ShouldBe(payment.Id);
        evt.JobContractId.ShouldBe(ContractId);
        evt.CustomerAccountId.ShouldBe(CustomerId);
        evt.Amount.ShouldBe(150m);
        payment.Status.ShouldBe(EscrowPaymentStatus.Funded);
        payment.GatewayCaptureReference.ShouldBe("capture-1");
        payment.FundedAtUtc.ShouldBe(Later);
    }

    // 2.2 System CaptureEscrowFunds -> EscrowFundingFailed
    [Fact]
    public void Given_capturing_When_gateway_declines_Then_EscrowFundingFailed()
    {
        var payment = Capturing();

        payment.RecordCaptureDeclined(1, "insufficient_funds", Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowFundingFailed>();
        evt.AuthorizationAttempt.ShouldBe(1);
        evt.FailureCode.ShouldBe("insufficient_funds");
        payment.Status.ShouldBe(EscrowPaymentStatus.FundingFailed);
        payment.FundedAtUtc.ShouldBeNull();
    }

    // Row 2.2 "retry within the payment window" (D-072): the customer authorizes again, then P11 captures again.
    [Fact]
    public void Given_funding_failed_When_customer_authorizes_again_Then_capture_can_run_for_the_new_attempt()
    {
        var payment = FundingFailedWithHoldVoided();

        payment.BeginAuthorization(Later).IsError.ShouldBeFalse();
        payment.RecordAuthorizationSucceeded(2, "auth-2", Later);
        payment.BeginCapture(2, Later).IsError.ShouldBeFalse();
        payment.RecordCaptureSucceeded(2, "capture-2", Later);

        payment.Status.ShouldBe(EscrowPaymentStatus.Funded);
        payment.GatewayAuthorizationReference.ShouldBe("auth-2");
        payment.GatewayCaptureReference.ShouldBe("capture-2");
        payment.LastFailureCode.ShouldBeNull();
    }

    [Fact]
    public void Given_funded_When_capture_result_arrives_again_Then_nothing_happens()
    {
        var payment = Funded();

        payment.RecordCaptureSucceeded(1, "capture-again", Later);
        payment.RecordCaptureDeclined(1, "late", Later);

        payment.DomainEvents.ShouldBeEmpty();
        payment.Status.ShouldBe(EscrowPaymentStatus.Funded);
        payment.GatewayCaptureReference.ShouldBe("capture-1");
    }

    // ---- D-073 (owner review): unknown capture outcomes, at most PaymentMaxRetries automatic retries

    private const int MaxRetries = 3;

    [Fact]
    public void Given_capturing_When_outcome_unknown_up_to_the_limit_Then_retry_with_the_same_key()
    {
        var payment = Capturing();
        var key = payment.CaptureIdempotencyKey();

        for (var retry = 1; retry <= MaxRetries; retry++)
        {
            payment.RecordCaptureOutcomeUnknown(1, MaxRetries, Later).ShouldBe(GatewayRetryDecision.Retry);
            payment.GatewayRetryCount.ShouldBe(retry);
            payment.BeginCapture(1, Later).IsError.ShouldBeFalse(); // the retry resumes the same capture
            payment.CaptureIdempotencyKey().ShouldBe(key);
        }

        payment.Status.ShouldBe(EscrowPaymentStatus.Capturing);
        payment.NeedsAdmin.ShouldBeFalse();
        payment.DomainEvents.ShouldBeEmpty();
    }

    // D-086: after the retries the capture waits for confirmation instead of failing.
    [Fact]
    public void Given_capturing_When_outcome_still_unknown_after_the_limit_Then_EscrowAwaitingConfirmation()
    {
        var payment = Capturing();
        for (var retry = 1; retry <= MaxRetries; retry++)
        {
            payment.RecordCaptureOutcomeUnknown(1, MaxRetries, Now);
        }

        payment.RecordCaptureOutcomeUnknown(1, MaxRetries, Later).ShouldBe(GatewayRetryDecision.GaveUp);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowAwaitingConfirmation>();
        evt.EscrowPaymentId.ShouldBe(payment.Id);
        evt.JobContractId.ShouldBe(ContractId);
        evt.AuthorizationAttempt.ShouldBe(1);
        payment.Status.ShouldBe(EscrowPaymentStatus.AwaitingConfirmation);
        payment.ConfirmationStartedAtUtc.ShouldBe(Later);
        payment.NeedsAdmin.ShouldBeFalse();
        payment.CaptureIdempotencyKey().ShouldBe($"{payment.Id}:capture-1"); // the status check asks for this same key
    }

    [Fact]
    public void Given_zero_retries_allowed_When_outcome_unknown_Then_waits_for_confirmation_at_once()
    {
        var payment = Capturing();

        payment.RecordCaptureOutcomeUnknown(1, 0, Later).ShouldBe(GatewayRetryDecision.GaveUp);

        payment.Status.ShouldBe(EscrowPaymentStatus.AwaitingConfirmation);
    }

    [Fact]
    public void Given_settled_capture_When_outcome_unknown_arrives_Then_NotInProgress()
    {
        Funded().RecordCaptureOutcomeUnknown(1, MaxRetries, Later).ShouldBe(GatewayRetryDecision.NotInProgress);
        Capturing().RecordCaptureOutcomeUnknown(2, MaxRetries, Later).ShouldBe(GatewayRetryDecision.NotInProgress);
    }

    // The money may have moved, so a new attempt (new key) could charge twice: refused until the result is known.
    [Fact]
    public void Given_awaiting_confirmation_When_customer_authorizes_again_Then_PaymentBeingConfirmed()
    {
        var payment = AwaitingConfirmation();

        payment.BeginAuthorization(Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.PaymentBeingConfirmed);
        payment.AuthorizationAttempt.ShouldBe(1);
    }

    [Fact]
    public void Given_a_new_capture_When_it_begins_Then_the_retry_count_starts_again()
    {
        var payment = Capturing();
        payment.RecordCaptureOutcomeUnknown(1, MaxRetries, Later);
        payment.RecordCaptureDeclined(1, "insufficient_funds", Later);
        payment.RecordPreviousAuthorizationVoided("void-1", Later);
        payment.BeginAuthorization(Later);
        payment.RecordAuthorizationSucceeded(2, "auth-2", Later);

        payment.BeginCapture(2, Later);

        payment.GatewayRetryCount.ShouldBe(0);
    }

    // ---- D-083 (owner review): VoidAuthorization after HireCancelled

    [Fact]
    public void Given_authorized_When_BeginVoid_Then_Voiding_with_a_void_key_and_no_event()
    {
        var payment = Authorized();

        payment.BeginVoid(Later).ShouldBeTrue();

        payment.Status.ShouldBe(EscrowPaymentStatus.Voiding);
        payment.VoidIdempotencyKey().ShouldBe($"{payment.Id}:void-1");
        payment.DomainEvents.ShouldBeEmpty();
        payment.BeginVoid(Later).ShouldBeTrue(); // an unknown void outcome is resumed
    }

    [Fact]
    public void Given_definitely_declined_capture_When_BeginVoid_Then_the_hold_is_voided()
    {
        FundingFailed().BeginVoid(Later).ShouldBeTrue();
    }

    [Fact]
    public void Given_voiding_When_gateway_voids_Then_AuthorizationVoided()
    {
        var payment = Authorized();
        payment.BeginVoid(Now);

        payment.RecordVoidSucceeded("void-1", Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<AuthorizationVoided>();
        evt.EscrowPaymentId.ShouldBe(payment.Id);
        evt.JobContractId.ShouldBe(ContractId);
        evt.AuthorizationAttempt.ShouldBe(1);
        payment.Status.ShouldBe(EscrowPaymentStatus.Voided);
        payment.GatewayVoidReference.ShouldBe("void-1");
        payment.VoidedAtUtc.ShouldBe(Later);

        payment.ClearDomainEvents();
        payment.RecordVoidSucceeded("again", Later);
        payment.RecordVoidDeclined("late", Later);
        payment.DomainEvents.ShouldBeEmpty();
        payment.BeginVoid(Later).ShouldBeFalse();
    }

    [Fact]
    public void Given_voiding_When_gateway_declines_Then_AuthorizationVoidFailed_needing_Admin()
    {
        var payment = Authorized();
        payment.BeginVoid(Now);

        payment.RecordVoidDeclined("void_refused", Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<AuthorizationVoidFailed>();
        evt.FailureCode.ShouldBe("void_refused");
        evt.OutcomeUnknown.ShouldBeFalse();
        payment.Status.ShouldBe(EscrowPaymentStatus.VoidFailed);
        payment.NeedsAdmin.ShouldBeTrue();
    }

    [Fact]
    public void Given_voiding_When_outcome_stays_unknown_past_the_limit_Then_AuthorizationVoidFailed()
    {
        var payment = Authorized();
        payment.BeginVoid(Now);

        payment.RecordVoidOutcomeUnknown(1, Later).ShouldBe(GatewayRetryDecision.Retry);
        payment.RecordVoidOutcomeUnknown(1, Later).ShouldBe(GatewayRetryDecision.GaveUp);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<AuthorizationVoidFailed>();
        evt.OutcomeUnknown.ShouldBeTrue();
        evt.FailureCode.ShouldBe(EscrowPayment.VoidOutcomeUnknownCode);
        payment.RecordVoidOutcomeUnknown(1, Later).ShouldBe(GatewayRetryDecision.NotInProgress);
    }

    // D-094: an authorization with an unknown outcome is left to the confirmation job, not voided or failed at once.
    [Fact]
    public void Given_authorization_with_unknown_outcome_When_BeginVoid_Then_nothing_happens()
    {
        foreach (var payment in new[] { Authorizing(), UnconfirmedAuthorization() })
        {
            payment.BeginVoid(Later).ShouldBeFalse();

            payment.Status.ShouldBe(EscrowPaymentStatus.Authorizing);
            payment.NeedsAdmin.ShouldBeFalse();
            payment.DomainEvents.ShouldBeEmpty();
        }
    }

    // ---- D-094: an authorization that never answered is confirmed like a capture

    private static EscrowPayment UnconfirmedAuthorization()
    {
        var payment = Authorizing();
        payment.RecordAuthorizationOutcomeUnknown(1, Now);
        payment.ClearDomainEvents();
        return payment;
    }

    [Fact]
    public void Given_authorizing_When_outcome_unknown_Then_it_waits_for_confirmation_once()
    {
        var payment = Authorizing();
        payment.IsAuthorizationUnconfirmed.ShouldBeFalse(); // in flight

        payment.RecordAuthorizationOutcomeUnknown(1, Later);
        payment.RecordAuthorizationOutcomeUnknown(1, Later.AddMinutes(1));

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowAwaitingConfirmation>();
        evt.AuthorizationAttempt.ShouldBe(1);
        payment.Status.ShouldBe(EscrowPaymentStatus.Authorizing);
        payment.ConfirmationStartedAtUtc.ShouldBe(Later);
        payment.IsAuthorizationUnconfirmed.ShouldBeTrue();
        payment.IsAwaitingConfirmation.ShouldBeTrue();
    }

    [Fact]
    public void Given_unconfirmed_authorization_When_customer_authorizes_again_Then_refused_until_resolved()
    {
        var payment = UnconfirmedAuthorization();

        payment.BeginAuthorization(Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.PaymentBeingConfirmed);

        payment.RecordAuthorizationSucceeded(1, "late-answer", Later); // only the status check settles it
        payment.Status.ShouldBe(EscrowPaymentStatus.Authorizing);
        payment.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_unconfirmed_authorization_When_confirmed_granted_Then_failed_attempt_whose_hold_must_be_voided()
    {
        var payment = UnconfirmedAuthorization();

        payment.RecordAuthorizationConfirmedSucceeded("auth-1", confirmedLater: true, Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAuthorizationFailed>();
        evt.FailureCode.ShouldBe(EscrowPayment.AuthorizationConfirmedLateCode);
        evt.ConfirmedLater.ShouldBeTrue();
        payment.Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        payment.GatewayAuthorizationReference.ShouldBe("auth-1");
        payment.HasHoldToVoidBeforeNewAttempt.ShouldBeTrue();
        payment.BeginAuthorization(Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.PreviousHoldNotReleased);

        payment.RecordPreviousAuthorizationVoided("void-1", Later);
        payment.BeginAuthorization(Later).IsError.ShouldBeFalse();
        payment.AuthorizationAttempt.ShouldBe(2);
        payment.ConfirmationStartedAtUtc.ShouldBeNull();
        payment.IsAuthorizationUnconfirmed.ShouldBeFalse();
    }

    [Fact]
    public void Given_unconfirmed_authorization_When_confirmed_failed_Then_a_new_attempt_may_start()
    {
        var payment = UnconfirmedAuthorization();

        payment.RecordAuthorizationConfirmedFailed("fake_not_found", confirmedLater: false, Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAuthorizationFailed>();
        evt.ConfirmedLater.ShouldBeFalse();
        payment.Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        payment.HasHoldToVoidBeforeNewAttempt.ShouldBeFalse();
        payment.BeginAuthorization(Later).IsError.ShouldBeFalse();
    }

    [Fact]
    public void Given_unconfirmed_authorization_When_still_unknown_after_the_limit_Then_EscrowConfirmationTimedOut()
    {
        var payment = UnconfirmedAuthorization();

        payment.RecordConfirmationStillUnknown(ConfirmationMaxDuration, Now + ConfirmationMaxDuration).ShouldBeTrue();

        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowConfirmationTimedOut>();
        payment.NeedsAdmin.ShouldBeTrue();
        payment.RecordAuthorizationConfirmedSucceeded("auth-1", true, Later); // handed to the Admins
        payment.Status.ShouldBe(EscrowPaymentStatus.Authorizing);
    }

    [Fact]
    public void Given_authorization_confirmed_late_When_the_hire_is_cancelled_Then_its_hold_is_voided()
    {
        var payment = UnconfirmedAuthorization();
        payment.RecordAuthorizationConfirmedSucceeded("auth-1", true, Now);

        payment.BeginVoid(Later).ShouldBeTrue();

        payment.Status.ShouldBe(EscrowPaymentStatus.Voiding);
        payment.VoidIdempotencyKey().ShouldBe($"{payment.Id}:void-1");
    }

    [Fact]
    public void Confirmation_results_for_an_authorization_in_flight_or_settled_do_nothing()
    {
        foreach (var payment in new[] { Authorizing(), Authorized(), Funded() })
        {
            var status = payment.Status;
            payment.RecordAuthorizationConfirmedSucceeded("x", true, Later);
            payment.RecordAuthorizationConfirmedFailed("x", true, Later);
            payment.Status.ShouldBe(status);
            payment.DomainEvents.ShouldBeEmpty();
        }
    }

    [Fact]
    public void Given_nothing_to_release_When_BeginVoid_Then_nothing_happens()
    {
        var declined = Authorizing();
        declined.RecordAuthorizationDeclined(1, "card_declined", Now);
        declined.ClearDomainEvents();

        var unknownCapture = Capturing();
        unknownCapture.RecordCaptureOutcomeUnknown(1, 0, Now);
        unknownCapture.ClearDomainEvents();

        foreach (var payment in new[] { declined, Capturing(), Funded(), unknownCapture, FundingFailedWithHoldVoided() })
        {
            var status = payment.Status;
            payment.BeginVoid(Later).ShouldBeFalse();
            payment.Status.ShouldBe(status);
            payment.DomainEvents.ShouldBeEmpty();
        }
    }

    [Fact]
    public void Given_voided_When_customer_authorizes_again_Then_Closed()
    {
        var payment = Authorized();
        payment.BeginVoid(Now);
        payment.RecordVoidSucceeded("void-1", Now);

        payment.BeginAuthorization(Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.Closed);
    }

    // ---- D-083 (second review): the previous hold is voided before a new attempt

    [Fact]
    public void Given_declined_capture_with_a_hold_When_customer_authorizes_again_Then_refused_until_the_hold_is_voided()
    {
        var payment = FundingFailed();
        payment.HasHoldToVoidBeforeNewAttempt.ShouldBeTrue();

        payment.BeginAuthorization(Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.PreviousHoldNotReleased);
        payment.AuthorizationAttempt.ShouldBe(1);
    }

    [Fact]
    public void Given_declined_capture_When_the_previous_hold_is_voided_Then_AuthorizationVoided_and_a_new_attempt_can_start()
    {
        var payment = FundingFailed();

        payment.RecordPreviousAuthorizationVoided("void-1", Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<AuthorizationVoided>();
        evt.AuthorizationAttempt.ShouldBe(1);
        payment.HasHoldToVoidBeforeNewAttempt.ShouldBeFalse();
        payment.GatewayVoidReference.ShouldBe("void-1");
        payment.Status.ShouldBe(EscrowPaymentStatus.FundingFailed);
        payment.BeginAuthorization(Later).IsError.ShouldBeFalse();
        payment.AuthorizationAttempt.ShouldBe(2);

        payment.ClearDomainEvents();
        payment.RecordPreviousAuthorizationVoided("again", Later); // nothing left to void
        payment.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_declined_authorization_When_customer_authorizes_again_Then_no_hold_needs_voiding()
    {
        var payment = Authorizing();
        payment.RecordAuthorizationDeclined(1, "card_declined", Now);

        payment.HasHoldToVoidBeforeNewAttempt.ShouldBeFalse();
        payment.BeginAuthorization(Later).IsError.ShouldBeFalse();
    }

    // ---- D-086 (second review): background confirmation of an unknown capture

    private static readonly TimeSpan ConfirmationMaxDuration = TimeSpan.FromDays(3);

    [Fact]
    public void Given_awaiting_confirmation_When_confirmed_taken_and_hire_active_Then_EscrowFunded()
    {
        var payment = AwaitingConfirmation();

        payment.RecordCaptureConfirmed("capture-1", hireStillActive: true, Later).ShouldBeFalse();

        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowFunded>().Amount.ShouldBe(150m);
        payment.Status.ShouldBe(EscrowPaymentStatus.Funded);
        payment.GatewayCaptureReference.ShouldBe("capture-1");
        payment.FundedAtUtc.ShouldBe(Later);
    }

    [Fact]
    public void Given_awaiting_confirmation_When_confirmed_taken_but_hire_cancelled_Then_Refunding_without_EscrowFunded()
    {
        var payment = AwaitingConfirmation();

        payment.RecordCaptureConfirmed("capture-1", hireStillActive: false, Later).ShouldBeTrue();

        payment.Status.ShouldBe(EscrowPaymentStatus.Refunding);
        payment.GatewayCaptureReference.ShouldBe("capture-1");
        payment.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_awaiting_confirmation_When_confirmed_failed_Then_EscrowFundingFailed_and_the_payment_is_unlocked()
    {
        var payment = AwaitingConfirmation();

        payment.RecordCaptureConfirmedFailed("fake_not_found", Later);

        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowFundingFailed>().FailureCode.ShouldBe("fake_not_found");
        payment.Status.ShouldBe(EscrowPaymentStatus.FundingFailed);
        payment.NeedsAdmin.ShouldBeFalse();
        payment.HasHoldToVoidBeforeNewAttempt.ShouldBeTrue(); // the authorization still holds money
    }

    [Fact]
    public void Given_awaiting_confirmation_When_still_unknown_before_the_limit_Then_keeps_waiting()
    {
        var payment = AwaitingConfirmation();

        payment.RecordConfirmationStillUnknown(ConfirmationMaxDuration, Now + ConfirmationMaxDuration - TimeSpan.FromTicks(1))
            .ShouldBeFalse();

        payment.NeedsAdmin.ShouldBeFalse();
        payment.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_awaiting_confirmation_When_still_unknown_after_the_limit_Then_EscrowConfirmationTimedOut_once()
    {
        var payment = AwaitingConfirmation();

        payment.RecordConfirmationStillUnknown(ConfirmationMaxDuration, Now + ConfirmationMaxDuration).ShouldBeTrue();
        payment.RecordConfirmationStillUnknown(ConfirmationMaxDuration, Now + ConfirmationMaxDuration).ShouldBeFalse();

        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowConfirmationTimedOut>().EscrowPaymentId.ShouldBe(payment.Id);
        payment.NeedsAdmin.ShouldBeTrue();
        payment.Status.ShouldBe(EscrowPaymentStatus.AwaitingConfirmation);
        payment.BeginAuthorization(Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.PaymentUnderReview);
    }

    [Fact]
    public void Given_no_confirmation_pending_When_confirmation_results_arrive_Then_nothing_happens()
    {
        foreach (var payment in new[] { Funded(), FundingFailed(), Capturing() })
        {
            var status = payment.Status;
            payment.RecordCaptureConfirmed("x", true, Later).ShouldBeFalse();
            payment.RecordCaptureConfirmedFailed("x", Later);
            payment.RecordConfirmationStillUnknown(TimeSpan.Zero, Later).ShouldBeFalse();
            payment.Status.ShouldBe(status);
            payment.DomainEvents.ShouldBeEmpty();
        }
    }

    // ---- D-091: automatic refund (row 2.8) when the capture is confirmed after the hire was cancelled

    private static EscrowPayment Refunding()
    {
        var payment = AwaitingConfirmation();
        payment.RecordCaptureConfirmed("capture-1", false, Now);
        return payment;
    }

    [Fact]
    public void Given_refunding_When_gateway_refunds_Then_EscrowRefunded_once()
    {
        var payment = Refunding();

        payment.RecordRefundSucceeded("refund-1", Later);
        payment.RecordRefundSucceeded("again", Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowRefunded>();
        evt.Amount.ShouldBe(150m);
        evt.JobContractId.ShouldBe(ContractId);
        payment.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        payment.GatewayRefundReference.ShouldBe("refund-1");
        payment.RefundedAtUtc.ShouldBe(Later);
        payment.BeginAuthorization(Later).FirstError.ShouldBe(DomainErrors.EscrowPayment.Closed);
    }

    [Fact]
    public void Given_refunding_When_gateway_declines_Then_EscrowRefundFailed_needing_Admin()
    {
        var payment = Refunding();

        payment.RecordRefundDeclined("refund_refused", Later);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowRefundFailed>();
        evt.OutcomeUnknown.ShouldBeFalse();
        evt.FailureCode.ShouldBe("refund_refused");
        payment.Status.ShouldBe(EscrowPaymentStatus.RefundFailed);
        payment.NeedsAdmin.ShouldBeTrue();
    }

    [Fact]
    public void Given_refunding_When_outcome_stays_unknown_past_the_limit_Then_EscrowRefundFailed()
    {
        var payment = Refunding();

        payment.RecordRefundOutcomeUnknown(1, Later).ShouldBe(GatewayRetryDecision.Retry);
        payment.RefundIdempotencyKey().ShouldBe($"{payment.Id}:refund-1");
        payment.RecordRefundOutcomeUnknown(1, Later).ShouldBe(GatewayRetryDecision.GaveUp);
        payment.RecordRefundOutcomeUnknown(1, Later).ShouldBe(GatewayRetryDecision.NotInProgress);

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowRefundFailed>();
        evt.OutcomeUnknown.ShouldBeTrue();
        evt.FailureCode.ShouldBe(EscrowPayment.RefundOutcomeUnknownCode);
    }
}

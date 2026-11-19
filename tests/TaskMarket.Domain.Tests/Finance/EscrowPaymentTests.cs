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
        var payment = FundingFailed();
        payment.CaptureIdempotencyKey().ShouldBe($"{payment.Id}:capture-1");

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

        var retried = FundingFailed();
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
        var payment = FundingFailed();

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
}

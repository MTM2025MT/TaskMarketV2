using ErrorOr;
using FluentValidation;
using Mediator;
using Microsoft.Extensions.Logging;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Commands;

public sealed record AuthorizePaymentMethodResult(Guid EscrowPaymentId, string Status);

/// <summary>
/// 2.1 Customer AuthorizePaymentMethod (calls the gateway) -> PaymentMethodAuthorized / PaymentAuthorizationFailed.
/// Only the contract's customer, only within the payment window. The attempt is saved before the gateway is called,
/// and a declined attempt is saved before the error is returned (D-077). A new attempt first voids the hold of the
/// previous one (D-083), and is refused while an earlier capture waits for confirmation (D-086). An authorization that
/// never answered is first resolved with the gateway's status check (D-094).
/// </summary>
public sealed record AuthorizePaymentMethod(Guid CustomerAccountId, Guid JobContractId, string PaymentMethodToken)
    : ICommand<ErrorOr<AuthorizePaymentMethodResult>>;

public sealed class AuthorizePaymentMethodValidator : AbstractValidator<AuthorizePaymentMethod>
{
    public const int MaxTokenLength = 200;

    public AuthorizePaymentMethodValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
        RuleFor(x => x.PaymentMethodToken).NotEmpty().MaximumLength(MaxTokenLength);
    }
}

public sealed class AuthorizePaymentMethodHandler(
    IJobContractRepository contracts,
    IEscrowPaymentRepository payments,
    IPaymentGateway gateway,
    IContractorProfileRepository profiles,
    IPaymentAuditLog audit,
    INotificationService notifications,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<AuthorizePaymentMethodHandler> logger)
    : ICommandHandler<AuthorizePaymentMethod, ErrorOr<AuthorizePaymentMethodResult>>
{
    public async ValueTask<ErrorOr<AuthorizePaymentMethodResult>> Handle(
        AuthorizePaymentMethod command, CancellationToken cancellationToken)
    {
        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        if (contract.CustomerAccountId != command.CustomerAccountId)
        {
            return DomainErrors.JobContract.NotCustomer;
        }

        // D-125: a hire with a suspended contractor is not paid; P10 cancels it at the end of the window as usual.
        if (await profiles.GetByIdAsync(contract.ContractorProfileId, cancellationToken) is { IsSuspended: true })
        {
            return DomainErrors.ContractorProfile.Suspended;
        }

        var now = clock.UtcNow;
        var awaiting = contract.EnsureAwaitingPayment(now);
        if (awaiting.IsError)
        {
            return awaiting.Errors;
        }

        var payment = await payments.GetByJobContractIdAsync(contract.Id, cancellationToken);
        if (payment is null)
        {
            var opened = EscrowPayment.Open(contract.Id, contract.CustomerAccountId, contract.Price, now);
            if (opened.IsError)
            {
                return opened.Errors;
            }

            payment = opened.Value;
            payments.Add(payment);
        }
        else
        {
            if (payment.IsAuthorizationUnconfirmed)
            {
                var resolved = await ResolveUnconfirmedAuthorizationAsync(payment, cancellationToken);
                if (resolved.IsError)
                {
                    return resolved.Errors;
                }
            }

            if (payment.HasHoldToVoidBeforeNewAttempt)
            {
                var released = await VoidPreviousHoldAsync(payment, cancellationToken);
                if (released.IsError)
                {
                    return released.Errors;
                }
            }

            var begun = payment.BeginAuthorization(now);
            if (begun.IsError)
            {
                return begun.Errors;
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken); // the attempt and its key exist before the gateway is called

        var attempt = payment.AuthorizationAttempt;
        var request = new AuthorizePaymentRequest(
            payment.AuthorizationIdempotencyKey(), payment.Amount, command.PaymentMethodToken);
        var result = await PaymentGatewayCaller.CallAsync(
            () => gateway.AuthorizeAsync(request, cancellationToken),
            PaymentAuditTarget.ForEscrow(payment.Id, PaymentOperation.Authorize, request.IdempotencyKey), audit, clock, logger,
            cancellationToken);

        switch (result.Outcome)
        {
            case PaymentGatewayOutcome.Succeeded:
                payment.RecordAuthorizationSucceeded(attempt, result.Reference!, clock.UtcNow);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return new AuthorizePaymentMethodResult(payment.Id, payment.Status.ToString());

            case PaymentGatewayOutcome.Declined:
                payment.RecordAuthorizationDeclined(attempt, result.FailureCode!, clock.UtcNow);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return DomainErrors.EscrowPayment.AuthorizationDeclined;

            default:
                // D-094: the attempt waits for confirmation; the retry or the hourly job asks the gateway about this key.
                payment.RecordAuthorizationOutcomeUnknown(attempt, clock.UtcNow);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return DomainErrors.EscrowPayment.GatewayUnavailable;
        }
    }

    /// <summary>
    /// D-094: the previous authorization never answered, so ask the gateway about its key before anything else.
    /// Granted: its hold is voided next (D-083). Not granted: a new attempt may start. Unknown: 503, nothing changes.
    /// </summary>
    private async Task<ErrorOr<Success>> ResolveUnconfirmedAuthorizationAsync(EscrowPayment payment, CancellationToken cancellationToken)
    {
        var status = await PaymentGatewayCaller.GetStatusAsync(gateway,
            PaymentAuditTarget.ForEscrow(payment.Id, PaymentOperation.Authorize, payment.AuthorizationIdempotencyKey()), audit, clock, logger,
            cancellationToken);

        switch (status.Status)
        {
            case PaymentOperationStatus.Succeeded:
                payment.RecordAuthorizationConfirmedSucceeded(status.Reference!, confirmedLater: false, clock.UtcNow);
                return Result.Success;

            case PaymentOperationStatus.Failed:
                payment.RecordAuthorizationConfirmedFailed(status.FailureCode ?? "authorization_failed", confirmedLater: false, clock.UtcNow);
                return Result.Success;

            default:
                return DomainErrors.EscrowPayment.GatewayUnavailable;
        }
    }

    /// <summary>
    /// D-083: before a new attempt, the hold of the failed attempt is voided, so the customer never has two holds on the
    /// card. Same key on every try. Unknown: 503, the customer tries again. Declined: refused and the Admins are told.
    /// </summary>
    private async Task<ErrorOr<Success>> VoidPreviousHoldAsync(EscrowPayment payment, CancellationToken cancellationToken)
    {
        var request = new VoidAuthorizationRequest(payment.VoidIdempotencyKey(), payment.GatewayAuthorizationReference!);
        var result = await PaymentGatewayCaller.CallAsync(
            () => gateway.VoidAuthorizationAsync(request, cancellationToken),
            PaymentAuditTarget.ForEscrow(payment.Id, PaymentOperation.Void, request.IdempotencyKey), audit, clock, logger,
            cancellationToken);

        switch (result.Outcome)
        {
            case PaymentGatewayOutcome.Succeeded:
                payment.RecordPreviousAuthorizationVoided(result.Reference!, clock.UtcNow);
                return Result.Success;

            case PaymentGatewayOutcome.Declined:
                logger.LogError("Previous hold of escrow payment {EscrowPaymentId} could not be voided: {Code}",
                    payment.Id, result.FailureCode);
                await notifications.NotifyAdminsOfPaymentProblemsAsync(
                    [new PaymentProblem(PaymentProblemKind.VoidFailed, payment.JobContractId, payment.Id,
                        $"The hold of attempt {payment.AuthorizationAttempt} was not released ({result.FailureCode}), so the "
                        + "customer cannot pay again. Release it with the payment provider.")],
                    cancellationToken);
                return DomainErrors.EscrowPayment.PreviousHoldNotReleased;

            default:
                return DomainErrors.EscrowPayment.GatewayUnavailable;
        }
    }
}

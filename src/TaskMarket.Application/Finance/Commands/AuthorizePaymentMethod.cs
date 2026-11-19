using ErrorOr;
using FluentValidation;
using Mediator;
using Microsoft.Extensions.Logging;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Commands;

public sealed record AuthorizePaymentMethodResult(Guid EscrowPaymentId, string Status);

/// <summary>
/// 2.1 Customer AuthorizePaymentMethod (calls the gateway) -> PaymentMethodAuthorized / PaymentAuthorizationFailed.
/// Only the contract's customer, only within the payment window. The attempt is saved before the gateway is called,
/// and a declined attempt is saved before the error is returned (D-077).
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
            () => gateway.AuthorizeAsync(request, cancellationToken), logger, "authorize", payment.Id);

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
                return DomainErrors.EscrowPayment.GatewayUnavailable; // stays Authorizing; a retry repeats the same key
        }
    }
}

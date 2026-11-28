using ErrorOr;
using FluentValidation;
using Mediator;
using Microsoft.Extensions.Logging;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Commands;

/// <summary>The provider's answer about the stuck operation, as stored in the audit log (D-111).</summary>
public sealed record GatewayCheckResult(
    string Operation, string IdempotencyKey, string Status, string? Reference, string? FailureCode, DateTime CheckedAtUtc);

/// <summary>
/// Admin "check the gateway again now" for an escrow payment that needs an Admin (D-111). Asks GetOperationStatusAsync about
/// the stuck operation's own key, saves the answer with the Admin's id, and returns it. Changes no money state: the Admin
/// decides and records the result.
/// </summary>
public sealed record CheckEscrowPaymentWithGateway(Guid AdminAccountId, Guid EscrowPaymentId) : ICommand<ErrorOr<GatewayCheckResult>>;

/// <summary>Admin "check the gateway again now" for a failed payout (D-111). Same rules as for an escrow payment.</summary>
public sealed record CheckPayoutWithGateway(Guid AdminAccountId, Guid PayoutId) : ICommand<ErrorOr<GatewayCheckResult>>;

/// <summary>
/// Admin "record the result I confirmed with the provider" for an escrow payment that needs an Admin (D-112). Succeeded: the
/// normal success step of the stuck operation, with no gateway call. DidNotHappen: the normal failure step; a failed void
/// or refund starts once more with a new key. Saved with the Admin's id, the time and the note.
/// </summary>
public sealed record RecordEscrowPaymentResult(
    Guid AdminAccountId, Guid EscrowPaymentId, AdminPaymentResult Result, string? ProviderReference, string Note)
    : ICommand<ErrorOr<Success>>;

/// <summary>Admin "record the result" for a failed payout (D-112). DidNotHappen starts the next attempt with a new key.</summary>
public sealed record RecordPayoutResult(
    Guid AdminAccountId, Guid PayoutId, AdminPaymentResult Result, string? ProviderReference, string Note)
    : ICommand<ErrorOr<Success>>;

public sealed class RecordEscrowPaymentResultValidator : AbstractValidator<RecordEscrowPaymentResult>
{
    public RecordEscrowPaymentResultValidator()
    {
        RuleFor(x => x.AdminAccountId).NotEmpty();
        RuleFor(x => x.EscrowPaymentId).NotEmpty();
        AdminResultRules.Apply(this, x => x.Result, x => x.ProviderReference, x => x.Note);
    }
}

public sealed class RecordPayoutResultValidator : AbstractValidator<RecordPayoutResult>
{
    public RecordPayoutResultValidator()
    {
        RuleFor(x => x.AdminAccountId).NotEmpty();
        RuleFor(x => x.PayoutId).NotEmpty();
        AdminResultRules.Apply(this, x => x.Result, x => x.ProviderReference, x => x.Note);
    }
}

/// <summary>D-112: a note is always required; "succeeded" also needs the provider's reference of the operation.</summary>
internal static class AdminResultRules
{
    public static void Apply<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, AdminPaymentResult>> result,
        System.Linq.Expressions.Expression<Func<T, string?>> reference,
        System.Linq.Expressions.Expression<Func<T, string>> note)
    {
        var isSucceeded = result.Compile();
        validator.RuleFor(result).IsInEnum();
        validator.RuleFor(note).NotEmpty().WithMessage("Write what was confirmed with the payment provider.")
            .MaximumLength(PaymentAuditEntry.NoteLength);
        validator.RuleFor(reference).NotEmpty().When(x => isSucceeded(x) == AdminPaymentResult.Succeeded)
            .WithMessage("Give the provider's reference of the operation that succeeded.");
        validator.RuleFor(reference).MaximumLength(PaymentAuditEntry.ValueLength);
    }
}

public sealed class CheckEscrowPaymentWithGatewayHandler(
    IEscrowPaymentRepository payments,
    IPaymentGateway gateway,
    IPaymentAuditLog audit,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<CheckEscrowPaymentWithGatewayHandler> logger)
    : ICommandHandler<CheckEscrowPaymentWithGateway, ErrorOr<GatewayCheckResult>>
{
    public async ValueTask<ErrorOr<GatewayCheckResult>> Handle(
        CheckEscrowPaymentWithGateway command, CancellationToken cancellationToken)
    {
        var payment = await payments.GetByIdAsync(command.EscrowPaymentId, cancellationToken);
        if (payment is null)
        {
            return DomainErrors.EscrowPayment.NotFound;
        }

        if (payment.StuckOperation is not { } operation)
        {
            return DomainErrors.EscrowPayment.NotWaitingForAdmin;
        }

        var target = PaymentAuditTarget.ForEscrow(payment.Id, operation, payment.StuckOperationKey()!);
        return await AdminGatewayCheck.RunAsync(gateway, audit, unitOfWork, clock, logger, target, command.AdminAccountId,
            cancellationToken);
    }
}

public sealed class CheckPayoutWithGatewayHandler(
    IPayoutRepository payouts,
    IPaymentGateway gateway,
    IPaymentAuditLog audit,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<CheckPayoutWithGatewayHandler> logger)
    : ICommandHandler<CheckPayoutWithGateway, ErrorOr<GatewayCheckResult>>
{
    public async ValueTask<ErrorOr<GatewayCheckResult>> Handle(CheckPayoutWithGateway command, CancellationToken cancellationToken)
    {
        var payout = await payouts.GetByIdAsync(command.PayoutId, cancellationToken);
        if (payout is null)
        {
            return DomainErrors.Payout.NotFound;
        }

        if (!payout.IsWaitingForAdmin)
        {
            return DomainErrors.Payout.NotWaitingForAdmin;
        }

        var target = new PaymentAuditTarget(payout.EscrowPaymentId, payout.Id, PaymentOperation.Payout, payout.IdempotencyKey());
        return await AdminGatewayCheck.RunAsync(gateway, audit, unitOfWork, clock, logger, target, command.AdminAccountId,
            cancellationToken);
    }
}

internal static class AdminGatewayCheck
{
    public static async Task<GatewayCheckResult> RunAsync(
        IPaymentGateway gateway,
        IPaymentAuditLog audit,
        IUnitOfWork unitOfWork,
        IClock clock,
        ILogger logger,
        PaymentAuditTarget target,
        Guid adminAccountId,
        CancellationToken cancellationToken)
    {
        var status = await PaymentGatewayCaller.LookUpAsync(gateway, target, logger, cancellationToken);
        var now = clock.UtcNow;
        audit.Add(PaymentAuditEntry.Create(target.EscrowPaymentId, target.PayoutId, PaymentAuditKind.AdminCheck, target.Operation,
            target.IdempotencyKey, status.Status.ToString(), status.Reference, status.FailureCode, adminAccountId, null, now));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new GatewayCheckResult(target.Operation.ToString(), target.IdempotencyKey, status.Status.ToString(),
            status.Reference, status.FailureCode, now);
    }
}

public sealed class RecordEscrowPaymentResultHandler(
    IEscrowPaymentRepository payments,
    IJobContractRepository contracts,
    IPaymentAuditLog audit,
    IJobScheduler scheduler,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<RecordEscrowPaymentResultHandler> logger) : ICommandHandler<RecordEscrowPaymentResult, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(RecordEscrowPaymentResult command, CancellationToken cancellationToken)
    {
        var payment = await payments.GetByIdAsync(command.EscrowPaymentId, cancellationToken);
        if (payment is null)
        {
            return DomainErrors.EscrowPayment.NotFound;
        }

        AdminFollowUp followUp;
        bool hireCancelled;

        // Same lock as CancelHire and ConfirmEscrowCapture (D-074): a capture confirmed by the Admin cannot fund a hire that is
        // cancelled at the same moment (item C); the contract is read under the lock. A change to the payment by anyone else
        // meanwhile fails the save on its rowversion (409, item A).
        await using (var transaction = await unitOfWork.BeginExclusiveTransactionAsync(
            PaymentLocks.ForContract(payment.JobContractId), cancellationToken))
        {
            var contract = await contracts.GetByIdAsync(payment.JobContractId, cancellationToken);
            if (contract is null)
            {
                return DomainErrors.JobContract.NotFound;
            }

            if (payment.StuckOperation is not { } operation)
            {
                return DomainErrors.EscrowPayment.NotWaitingForAdmin;
            }

            var key = payment.StuckOperationKey()!;
            var now = clock.UtcNow;
            hireCancelled = contract.Status == JobContractStatus.HireCancelled;
            var hireStillActive = contract.Status == JobContractStatus.AwaitingPayment;
            var recorded = command.Result == AdminPaymentResult.Succeeded
                ? payment.RecordAdminSucceeded(command.ProviderReference!.Trim(), hireStillActive, now)
                : payment.RecordAdminDidNotHappen(now);
            if (recorded.IsError)
            {
                return recorded.Errors;
            }

            followUp = recorded.Value;
            audit.Add(PaymentAuditEntry.Create(payment.Id, null, PaymentAuditKind.AdminRecordedResult, operation, key,
                command.Result.ToString(), command.ProviderReference?.Trim(), null, command.AdminAccountId, command.Note, now));
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        logger.LogWarning("Admin {AdminAccountId} recorded {Result} for escrow payment {EscrowPaymentId}",
            command.AdminAccountId, command.Result, payment.Id);

        var at = clock.UtcNow;
        switch (followUp)
        {
            case AdminFollowUp.StartRefund:
                scheduler.Schedule(new RefundEscrowInFull(payment.Id), at);
                break;

            case AdminFollowUp.StartVoid:
            case AdminFollowUp.VoidHoldIfHireCancelled when hireCancelled:
                scheduler.Schedule(new VoidAuthorization(payment.JobContractId), at);
                break;

            default:
                break; // an active hire: the customer's next attempt voids the hold first (D-083)
        }

        return Result.Success;
    }
}

public sealed class RecordPayoutResultHandler(
    IPayoutRepository payouts,
    IPaymentAuditLog audit,
    IJobScheduler scheduler,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<RecordPayoutResultHandler> logger) : ICommandHandler<RecordPayoutResult, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(RecordPayoutResult command, CancellationToken cancellationToken)
    {
        var payout = await payouts.GetByIdAsync(command.PayoutId, cancellationToken);
        if (payout is null)
        {
            return DomainErrors.Payout.NotFound;
        }

        var key = payout.IdempotencyKey();
        var now = clock.UtcNow;
        int? nextAttempt = null;
        if (command.Result == AdminPaymentResult.Succeeded)
        {
            var recorded = payout.RecordAdminSucceeded(command.ProviderReference!.Trim(), now);
            if (recorded.IsError)
            {
                return recorded.Errors;
            }
        }
        else
        {
            var recorded = payout.RecordAdminDidNotHappen(now);
            if (recorded.IsError)
            {
                return recorded.Errors;
            }

            nextAttempt = recorded.Value;
        }

        audit.Add(PaymentAuditEntry.Create(payout.EscrowPaymentId, payout.Id, PaymentAuditKind.AdminRecordedResult,
            PaymentOperation.Payout, key, command.Result.ToString(), command.ProviderReference?.Trim(), null,
            command.AdminAccountId, command.Note, now));
        await unitOfWork.SaveChangesAsync(cancellationToken); // rowversion: a second Admin at the same moment gets 409 (item A)

        logger.LogWarning("Admin {AdminAccountId} recorded {Result} for payout {PayoutId}",
            command.AdminAccountId, command.Result, payout.Id);
        if (nextAttempt is { } attempt)
        {
            scheduler.Schedule(new PayoutContractor(payout.EscrowPaymentId, attempt), now);
        }

        return Result.Success;
    }
}

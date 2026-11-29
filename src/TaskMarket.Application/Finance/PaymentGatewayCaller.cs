using Microsoft.Extensions.Logging;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance;

/// <summary>Which operation a gateway call or status lookup belongs to, for the audit log (D-110).</summary>
internal sealed record PaymentAuditTarget(Guid EscrowPaymentId, Guid? PayoutId, PaymentOperation Operation, string IdempotencyKey)
{
    public static PaymentAuditTarget ForEscrow(Guid escrowPaymentId, PaymentOperation operation, string idempotencyKey) =>
        new(escrowPaymentId, null, operation, idempotencyKey);
}

internal static class PaymentGatewayCaller
{
    /// <summary>
    /// Runs a gateway call. A provider failure means the outcome is unknown, so it becomes
    /// <see cref="PaymentGatewayResult.Unavailable"/> and the call is repeated with the same key (D-073).
    /// Cancellation is not caught: the caller's state already allows the call to be repeated.
    /// Every call is written to the payment audit log at once (D-110).
    /// </summary>
    public static async Task<PaymentGatewayResult> CallAsync(
        Func<Task<PaymentGatewayResult>> call,
        PaymentAuditTarget target,
        IPaymentAuditLog audit,
        IClock clock,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        PaymentGatewayResult result;
        try
        {
            result = await call();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Payment gateway {Operation} failed for escrow payment {EscrowPaymentId}",
                target.Operation, target.EscrowPaymentId);
            result = PaymentGatewayResult.Unavailable;
        }

        await WriteAsync(audit, logger, PaymentAuditEntry.Create(target.EscrowPaymentId, target.PayoutId, PaymentAuditKind.GatewayCall,
            target.Operation, target.IdempotencyKey, result.Outcome.ToString(), result.Reference, result.FailureCode, null, null,
            clock.UtcNow), cancellationToken);
        return result;
    }

    /// <summary>
    /// Asks the gateway about an operation by its key (D-092). A provider failure means Unknown: ask again later.
    /// Written to the audit log at once as a system status check (D-110).
    /// </summary>
    public static async Task<PaymentOperationStatusResult> GetStatusAsync(
        IPaymentGateway gateway,
        PaymentAuditTarget target,
        IPaymentAuditLog audit,
        IClock clock,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var status = await LookUpAsync(gateway, target, logger, cancellationToken);
        await WriteAsync(audit, logger, PaymentAuditEntry.Create(target.EscrowPaymentId, target.PayoutId, PaymentAuditKind.StatusCheck,
            target.Operation, target.IdempotencyKey, status.Status.ToString(), status.Reference, status.FailureCode, null, null,
            clock.UtcNow), cancellationToken);
        return status;
    }

    /// <summary>The lookup only; the caller writes the audit row (an Admin check is saved with the Admin's id, D-111).</summary>
    public static async Task<PaymentOperationStatusResult> LookUpAsync(
        IPaymentGateway gateway, PaymentAuditTarget target, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            return await gateway.GetOperationStatusAsync(target.IdempotencyKey, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Payment gateway status check failed for escrow payment {EscrowPaymentId}", target.EscrowPaymentId);
            return PaymentOperationStatusResult.Unknown;
        }
    }

    /// <summary>The audit log is a record, never a rule: a failed write is logged and the payment flow goes on.</summary>
    private static async Task WriteAsync(IPaymentAuditLog audit, ILogger logger, PaymentAuditEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            await audit.WriteNowAsync(entry, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not write the payment audit row for {Operation} of escrow payment {EscrowPaymentId}",
                entry.Operation, entry.EscrowPaymentId);
        }
    }
}

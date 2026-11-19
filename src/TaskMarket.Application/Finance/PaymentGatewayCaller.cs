using Microsoft.Extensions.Logging;
using TaskMarket.Application.Common.Abstractions;

namespace TaskMarket.Application.Finance;

internal static class PaymentGatewayCaller
{
    /// <summary>
    /// Runs a gateway call. A provider failure means the outcome is unknown, so it becomes
    /// <see cref="PaymentGatewayResult.Unavailable"/> and the call is repeated with the same key (D-073).
    /// Cancellation is not caught: the caller's state already allows the call to be repeated.
    /// </summary>
    public static async Task<PaymentGatewayResult> CallAsync(
        Func<Task<PaymentGatewayResult>> call, ILogger logger, string operation, Guid escrowPaymentId)
    {
        try
        {
            return await call();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Payment gateway {Operation} failed for escrow payment {EscrowPaymentId}", operation, escrowPaymentId);
            return PaymentGatewayResult.Unavailable;
        }
    }
}

using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Abstractions;

public interface IEscrowPaymentRepository
{
    Task<EscrowPayment?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>A contract has at most one escrow payment.</summary>
    Task<EscrowPayment?> GetByJobContractIdAsync(Guid jobContractId, CancellationToken cancellationToken);

    void Add(EscrowPayment payment);

    /// <summary>
    /// Escrow payments the hourly job must ask the gateway about (no NeedsAdmin): captures waiting for confirmation (D-086),
    /// authorizations that answered "unknown", and authorizations still in flight since before
    /// <paramref name="authorizationInFlightBeforeUtc"/> (D-094).
    /// </summary>
    Task<IReadOnlyList<PendingPaymentConfirmation>> GetAwaitingConfirmationAsync(
        DateTime authorizationInFlightBeforeUtc, CancellationToken cancellationToken);
}

/// <param name="IsCapture">True: ConfirmEscrowCapture. False: ConfirmEscrowAuthorization.</param>
public sealed record PendingPaymentConfirmation(Guid EscrowPaymentId, bool IsCapture);

/// <summary>Read side of the daily reconciliation (D-087), implemented in Infrastructure with no tracking.</summary>
public interface IEscrowReconciliationReader
{
    /// <summary>
    /// Every contract and escrow that disagree: a Funded contract without a Funded escrow of the contract price, a Funded
    /// escrow (funded before <paramref name="settledBeforeUtc"/>) whose contract is not Funded, and a capture, void or
    /// refund still in progress since before <paramref name="settledBeforeUtc"/>.
    /// </summary>
    Task<IReadOnlyList<PaymentProblem>> FindMismatchesAsync(DateTime settledBeforeUtc, CancellationToken cancellationToken);
}

/// <summary>The lock that keeps CaptureEscrowFunds and CancelHire of one contract apart (D-074).</summary>
public static class PaymentLocks
{
    public static string ForContract(Guid jobContractId) => $"job-contract-payment:{jobContractId}";
}

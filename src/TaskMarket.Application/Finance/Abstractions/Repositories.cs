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

public interface IPayoutRepository
{
    /// <summary>An escrow payment has at most one payout (D-099; also a unique index).</summary>
    Task<Payout?> GetByEscrowPaymentIdAsync(Guid escrowPaymentId, CancellationToken cancellationToken);

    void Add(Payout payout);
}

/// <param name="IsCapture">True: ConfirmEscrowCapture. False: ConfirmEscrowAuthorization.</param>
public sealed record PendingPaymentConfirmation(Guid EscrowPaymentId, bool IsCapture);

/// <summary>Read side of the daily reconciliation (D-087), implemented in Infrastructure with no tracking.</summary>
public interface IEscrowReconciliationReader
{
    /// <summary>
    /// Every contract and escrow that disagree: a funded contract (Funded, WorkStarted, WorkCompleted) without a Funded escrow
    /// of the contract price; an approved contract without a Released escrow of the contract price (after the grace period);
    /// a Funded or Released escrow whose contract is in another state; a Released escrow without a finished payout; and a
    /// capture, void, refund or payout still in progress since before <paramref name="settledBeforeUtc"/> (D-087, D-105).
    /// </summary>
    Task<IReadOnlyList<PaymentProblem>> FindMismatchesAsync(DateTime settledBeforeUtc, CancellationToken cancellationToken);
}

/// <summary>The lock that keeps CaptureEscrowFunds and CancelHire of one contract apart (D-074).</summary>
public static class PaymentLocks
{
    public static string ForContract(Guid jobContractId) => $"job-contract-payment:{jobContractId}";
}

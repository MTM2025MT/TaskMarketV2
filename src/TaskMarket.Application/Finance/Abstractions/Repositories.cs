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
    Task<Payout?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>An escrow payment has at most one payout (D-099; also a unique index).</summary>
    Task<Payout?> GetByEscrowPaymentIdAsync(Guid escrowPaymentId, CancellationToken cancellationToken);

    void Add(Payout payout);
}

/// <summary>The payment audit log (D-110): every gateway call, status lookup and Admin action.</summary>
public interface IPaymentAuditLog
{
    /// <summary>
    /// Writes the row at once in its own small save, outside the current unit of work, so a gateway call is recorded even
    /// when saving its result fails later.
    /// </summary>
    Task WriteNowAsync(PaymentAuditEntry entry, CancellationToken cancellationToken);

    /// <summary>Adds the row to the current unit of work: an Admin action is saved together with the change it makes.</summary>
    void Add(PaymentAuditEntry entry);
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

    /// <summary>D-124: two payouts of one contractor take his open fines one after the other (item P).</summary>
    public static string ForContractorFines(Guid contractorProfileId) => $"contractor-fines:{contractorProfileId}";
}

public interface ICustomerWalletRepository
{
    /// <summary>A customer has at most one wallet (unique index), with its credits.</summary>
    Task<CustomerWallet?> GetByCustomerAsync(Guid customerAccountId, CancellationToken cancellationToken);

    void Add(CustomerWallet wallet);
}

public interface IContractorFineRepository
{
    /// <summary>One fine per contract (owner rule 6; also a unique index).</summary>
    Task<bool> ExistsForContractAsync(Guid jobContractId, CancellationToken cancellationToken);

    /// <summary>The contractor's fines that are still open, oldest first (D-124).</summary>
    Task<IReadOnlyList<ContractorFine>> GetOpenOfContractorAsync(Guid contractorProfileId, CancellationToken cancellationToken);

    void Add(ContractorFine fine);
}

using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Abstractions;

public interface IEscrowPaymentRepository
{
    Task<EscrowPayment?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>A contract has at most one escrow payment.</summary>
    Task<EscrowPayment?> GetByJobContractIdAsync(Guid jobContractId, CancellationToken cancellationToken);

    void Add(EscrowPayment payment);
}

/// <summary>The lock that keeps CaptureEscrowFunds and CancelHire of one contract apart (D-074).</summary>
public static class PaymentLocks
{
    public static string ForContract(Guid jobContractId) => $"job-contract-payment:{jobContractId}";
}

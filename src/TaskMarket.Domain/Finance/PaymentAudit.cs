namespace TaskMarket.Domain.Finance;

/// <summary>A money operation with the payment provider (spec section 12). Used for the Admin tools (D-109) and the audit log.</summary>
public enum PaymentOperation
{
    Authorize = 1,
    Capture = 2,
    Void = 3,
    Refund = 4,
    Payout = 5,
}

/// <summary>What an audit row records (D-110).</summary>
public enum PaymentAuditKind
{
    /// <summary>A call to the gateway that may move money.</summary>
    GatewayCall = 1,

    /// <summary>An automatic status lookup (GetOperationStatusAsync) by the system.</summary>
    StatusCheck = 2,

    /// <summary>An Admin asked the gateway about the stuck operation (D-111).</summary>
    AdminCheck = 3,

    /// <summary>An Admin recorded the result confirmed with the provider (D-112).</summary>
    AdminRecordedResult = 4,
}

/// <summary>The result an Admin confirmed with the payment provider (D-112).</summary>
public enum AdminPaymentResult
{
    Succeeded = 1,
    DidNotHappen = 2,
}

/// <summary>
/// One row of the payment audit log (D-110): every gateway call, every status lookup and every Admin action on an escrow
/// payment or a payout. Append-only and not part of an aggregate: it is a record of what happened, never a rule.
/// No foreign keys, so a row can be written at once, outside the transaction of the operation it describes.
/// Never holds a payment method token (D-078).
/// </summary>
public sealed class PaymentAuditEntry
{
    public const int ValueLength = 200;
    public const int NoteLength = 1000;

    public Guid Id { get; private set; }
    public Guid EscrowPaymentId { get; private set; }
    public Guid? PayoutId { get; private set; }
    public PaymentAuditKind Kind { get; private set; }
    public PaymentOperation Operation { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;

    /// <summary>Succeeded, Declined or Unavailable for a call; Succeeded, Failed or Unknown for a lookup; the Admin's result.</summary>
    public string Outcome { get; private set; } = null!;

    public string? Reference { get; private set; }
    public string? FailureCode { get; private set; }

    /// <summary>The Admin's UserAccount id; null for the system.</summary>
    public Guid? AdminAccountId { get; private set; }

    public string? Note { get; private set; }
    public DateTime AtUtc { get; private set; }

    private PaymentAuditEntry() { } // EF Core

    public static PaymentAuditEntry Create(
        Guid escrowPaymentId,
        Guid? payoutId,
        PaymentAuditKind kind,
        PaymentOperation operation,
        string idempotencyKey,
        string outcome,
        string? reference,
        string? failureCode,
        Guid? adminAccountId,
        string? note,
        DateTime atUtc) => new()
        {
            Id = Guid.NewGuid(),
            EscrowPaymentId = escrowPaymentId,
            PayoutId = payoutId,
            Kind = kind,
            Operation = operation,
            IdempotencyKey = Cut(idempotencyKey, ValueLength)!,
            Outcome = Cut(outcome, ValueLength)!,
            Reference = Cut(reference, ValueLength),
            FailureCode = Cut(failureCode, ValueLength),
            AdminAccountId = adminAccountId,
            Note = Cut(note?.Trim(), NoteLength),
            AtUtc = atUtc,
        };

    private static string? Cut(string? value, int length) =>
        value is null || value.Length <= length ? value : value[..length];
}

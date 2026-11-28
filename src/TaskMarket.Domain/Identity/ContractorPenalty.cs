namespace TaskMarket.Domain.Identity;

/// <summary>The step of the penalty ladder (spec section 9).</summary>
public enum PenaltyLevel
{
    Warning = 1,
    Fine = 2,
    Suspension = 3,
}

/// <summary>Why the contractor was penalized (P14).</summary>
public enum PenaltyReason
{
    WithdrewFromTask = 1,
    NoShow = 2,
    LostDispute = 3,
}

/// <summary>
/// Penalty ladder from configuration (spec section 10): 1 = warning, 2..5 = fine, 6 = suspension. A count between FineTo and
/// SuspensionAt (only possible with another configuration) is a fine; every count from SuspensionAt on suspends (D-123).
/// </summary>
public sealed record PenaltyLadder(int WarningAt, int FineFrom, int FineTo, int SuspensionAt)
{
    public PenaltyLevel LevelOf(int penaltyCount) =>
        penaltyCount >= SuspensionAt ? PenaltyLevel.Suspension
        : penaltyCount >= FineFrom ? PenaltyLevel.Fine
        : PenaltyLevel.Warning;
}

/// <summary>One penalty, tied to the contract that caused it (owner rule 6, D-123). Part of the ContractorProfile aggregate.</summary>
public sealed class ContractorPenalty
{
    public Guid Id { get; private set; }
    public Guid ContractorProfileId { get; private set; }

    /// <summary>Unique: the same contract never creates two penalties, also with outbox duplicates.</summary>
    public Guid JobContractId { get; private set; }

    /// <summary>The PenaltyCount after this penalty.</summary>
    public int Number { get; private set; }

    public PenaltyLevel Level { get; private set; }
    public PenaltyReason Reason { get; private set; }

    /// <summary>The fine of a Fine step (ContractorFineAmount when it was given); 0 otherwise.</summary>
    public decimal FineAmount { get; private set; }

    public DateTime AtUtc { get; private set; }

    private ContractorPenalty() { } // EF Core

    internal ContractorPenalty(
        Guid contractorProfileId, Guid jobContractId, int number, PenaltyLevel level, PenaltyReason reason, decimal fineAmount, DateTime atUtc)
    {
        Id = Guid.NewGuid();
        ContractorProfileId = contractorProfileId;
        JobContractId = jobContractId;
        Number = number;
        Level = level;
        Reason = reason;
        FineAmount = fineAmount;
        AtUtc = atUtc;
    }
}

using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Execution;

public enum DisputeStatus
{
    Open = 1,
    ResolvedForContractor = 2,
    ResolvedForCustomer = 3,
    ResolvedWithSplit = 4,
}

/// <summary>Who raised the dispute or added evidence.</summary>
public enum DisputeSide
{
    Customer = 1,
    Contractor = 2,
}

/// <summary>2.19 RaiseDispute (triggers P18).</summary>
public sealed record DisputeRaised(
    Guid DisputeTicketId,
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    DisputeSide RaisedBy) : DomainEvent;

/// <summary>AddDisputeEvidence (D-121, not in spec section 7): text and URLs added while the dispute is open.</summary>
public sealed record DisputeEvidenceAdded(Guid DisputeTicketId, Guid JobContractId, DisputeSide AddedBy) : DomainEvent;

/// <summary>2.22 ResolveDispute → for the contractor (triggers P19 and MarkTaskCompleted).</summary>
public sealed record DisputeResolvedForContractor(
    Guid DisputeTicketId, Guid JobContractId, Guid TaskId, Guid CustomerAccountId, Guid ContractorProfileId,
    Guid ContractorAccountId) : DomainEvent;

/// <summary>2.22 ResolveDispute → for the customer (triggers P14 and P22).</summary>
public sealed record DisputeResolvedForCustomer(
    Guid DisputeTicketId, Guid JobContractId, Guid TaskId, Guid CustomerAccountId, Guid ContractorProfileId,
    Guid ContractorAccountId) : DomainEvent;

/// <summary>2.22 ResolveDispute → split (carries the contractor percent; triggers P21 and P22).</summary>
public sealed record DisputeResolvedWithSplit(
    Guid DisputeTicketId, Guid JobContractId, Guid TaskId, Guid CustomerAccountId, Guid ContractorProfileId,
    Guid ContractorAccountId, int ContractorPercent) : DomainEvent;

/// <summary>Evidence of one side: text and URLs (owner rule 4: no uploads). Part of the DisputeTicket aggregate.</summary>
public sealed class DisputeEvidence
{
    private List<string> _urls = [];

    public Guid Id { get; private set; }
    public Guid DisputeTicketId { get; private set; }
    public Guid AuthorAccountId { get; private set; }
    public DisputeSide Side { get; private set; }
    public string Text { get; private set; } = null!;
    public IReadOnlyList<string> Urls => _urls;
    public DateTime AddedAtUtc { get; private set; }

    private DisputeEvidence() { } // EF Core

    internal DisputeEvidence(Guid disputeTicketId, Guid authorAccountId, DisputeSide side, string text, List<string> urls, DateTime addedAtUtc)
    {
        Id = Guid.NewGuid();
        DisputeTicketId = disputeTicketId;
        AuthorAccountId = authorAccountId;
        Side = side;
        Text = text;
        _urls = urls;
        AddedAtUtc = addedAtUtc;
    }
}

/// <summary>
/// DisputeTicket (spec section 6): a dispute about one contract and its resolution. Owner rule 4 (D-121): both sides may raise
/// it, at most one per contract ever (also a unique index), evidence is text + URLs, and only an Admin resolves it (§9).
/// </summary>
public sealed class DisputeTicket : AggregateRoot<Guid>
{
    public const int MaxTextLength = 2000;
    public const int MaxUrls = 10;
    public const int MaxNoteLength = 1000;

    private readonly List<DisputeEvidence> _evidence = [];

    public Guid JobContractId { get; private set; }
    public Guid TaskId { get; private set; }
    public Guid CustomerAccountId { get; private set; }
    public Guid ContractorProfileId { get; private set; }
    public Guid ContractorAccountId { get; private set; }
    public DisputeSide RaisedBy { get; private set; }
    public DisputeStatus Status { get; private set; }
    public DateTime RaisedAtUtc { get; private set; }
    public int? ContractorPercent { get; private set; }
    public Guid? ResolvedByAdminAccountId { get; private set; }
    public string? ResolutionNote { get; private set; }
    public DateTime? ResolvedAtUtc { get; private set; }
    public IReadOnlyList<DisputeEvidence> Evidence => _evidence;

    private DisputeTicket() { } // EF Core

    /// <summary>Which side the account is on, or null for anyone else.</summary>
    public DisputeSide? SideOf(Guid accountId) =>
        accountId == CustomerAccountId ? DisputeSide.Customer
        : accountId == ContractorAccountId ? DisputeSide.Contractor
        : null;

    /// <summary>
    /// 2.19 RaiseDispute -> DisputeRaised, with the first evidence. The caller checks the contract first
    /// (<see cref="JobContract.EnsureCanBeDisputed"/>) and marks it Disputed in the same transaction (D-121).
    /// </summary>
    public static ErrorOr<DisputeTicket> Raise(
        JobContract contract, Guid raisedByAccountId, string text, IEnumerable<string>? urls, DateTime nowUtc)
    {
        var side = raisedByAccountId == contract.CustomerAccountId ? DisputeSide.Customer
            : raisedByAccountId == contract.ContractorAccountId ? DisputeSide.Contractor
            : (DisputeSide?)null;
        if (side is null)
        {
            return DomainErrors.Dispute.NotParticipant;
        }

        var (cleanText, cleanUrls, errors) = Validate(text, urls);
        if (errors.Count > 0)
        {
            return errors;
        }

        var ticket = new DisputeTicket
        {
            Id = Guid.NewGuid(),
            JobContractId = contract.Id,
            TaskId = contract.TaskId,
            CustomerAccountId = contract.CustomerAccountId,
            ContractorProfileId = contract.ContractorProfileId,
            ContractorAccountId = contract.ContractorAccountId,
            RaisedBy = side.Value,
            Status = DisputeStatus.Open,
            RaisedAtUtc = nowUtc,
        };
        ticket.MarkCreated(nowUtc);
        ticket._evidence.Add(new DisputeEvidence(ticket.Id, raisedByAccountId, side.Value, cleanText, cleanUrls, nowUtc));
        ticket.AddDomainEvent(new DisputeRaised(ticket.Id, contract.Id, contract.TaskId, contract.CustomerAccountId,
            contract.ContractorProfileId, contract.ContractorAccountId, side.Value)
        {
            OccurredOnUtc = nowUtc,
        });
        return ticket;
    }

    /// <summary>AddDisputeEvidence -> DisputeEvidenceAdded (D-121): either side, only while Open.</summary>
    public ErrorOr<Success> AddEvidence(Guid authorAccountId, string text, IEnumerable<string>? urls, DateTime nowUtc)
    {
        if (SideOf(authorAccountId) is not { } side)
        {
            return DomainErrors.Dispute.NotParticipant;
        }

        if (Status != DisputeStatus.Open)
        {
            return DomainErrors.Dispute.NotOpen;
        }

        var (cleanText, cleanUrls, errors) = Validate(text, urls);
        if (errors.Count > 0)
        {
            return errors;
        }

        _evidence.Add(new DisputeEvidence(Id, authorAccountId, side, cleanText, cleanUrls, nowUtc));
        AddDomainEvent(new DisputeEvidenceAdded(Id, JobContractId, side) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// 2.22 Admin ResolveDispute -> DisputeResolvedForContractor / ForCustomer / WithSplit (owner rule 5, D-122). Only while Open;
    /// a split needs a contractor percent from 1 to 99 (§9), the other rulings none. The note is required.
    /// </summary>
    public ErrorOr<Success> Resolve(
        DisputeOutcome outcome, int? contractorPercent, Guid adminAccountId, string note, DateTime nowUtc)
    {
        if (Status != DisputeStatus.Open)
        {
            return DomainErrors.Dispute.NotOpen;
        }

        if ((outcome == DisputeOutcome.WithSplit) != contractorPercent.HasValue
            || contractorPercent is < 1 or > 99)
        {
            return DomainErrors.Dispute.InvalidContractorPercent;
        }

        if (string.IsNullOrWhiteSpace(note))
        {
            return DomainErrors.Dispute.NoteRequired;
        }

        ContractorPercent = contractorPercent;
        ResolvedByAdminAccountId = adminAccountId;
        ResolutionNote = note.Trim().Length > MaxNoteLength ? note.Trim()[..MaxNoteLength] : note.Trim();
        ResolvedAtUtc = nowUtc;
        switch (outcome)
        {
            case DisputeOutcome.ForContractor:
                Status = DisputeStatus.ResolvedForContractor;
                AddDomainEvent(new DisputeResolvedForContractor(Id, JobContractId, TaskId, CustomerAccountId, ContractorProfileId,
                    ContractorAccountId)
                { OccurredOnUtc = nowUtc });
                break;

            case DisputeOutcome.ForCustomer:
                Status = DisputeStatus.ResolvedForCustomer;
                AddDomainEvent(new DisputeResolvedForCustomer(Id, JobContractId, TaskId, CustomerAccountId, ContractorProfileId,
                    ContractorAccountId)
                { OccurredOnUtc = nowUtc });
                break;

            default:
                Status = DisputeStatus.ResolvedWithSplit;
                AddDomainEvent(new DisputeResolvedWithSplit(Id, JobContractId, TaskId, CustomerAccountId, ContractorProfileId,
                    ContractorAccountId, contractorPercent!.Value)
                { OccurredOnUtc = nowUtc });
                break;
        }

        return Result.Success;
    }

    private static (string Text, List<string> Urls, List<Error> Errors) Validate(string text, IEnumerable<string>? urls)
    {
        var errors = new List<Error>();
        var cleanText = text?.Trim() ?? string.Empty;
        var cleanUrls = (urls ?? []).Select(u => u.Trim()).Where(u => u.Length > 0).Distinct().ToList();
        if (cleanText.Length == 0)
        {
            errors.Add(DomainErrors.Dispute.TextRequired);
        }

        if (cleanText.Length > MaxTextLength)
        {
            errors.Add(DomainErrors.Dispute.TextTooLong);
        }

        if (cleanUrls.Count > MaxUrls)
        {
            errors.Add(DomainErrors.Dispute.TooManyUrls);
        }

        if (cleanUrls.Any(u => !Urls.IsHttp(u)))
        {
            errors.Add(DomainErrors.Dispute.InvalidUrl);
        }

        return (cleanText, cleanUrls, errors);
    }
}

using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Identity;

public enum ContractorProfileStatus
{
    Submitted = 1,
    Verified = 2,
    Rejected = 3,
    Active = 4,
}

/// <summary>
/// Contractor profile attached to a UserAccount (spec rows 0.5 to 0.8).
/// City and skills (service category ids) were added in Phase 2; penalties and suspension in Phase 4c (D-123, D-125).
/// </summary>
public sealed class ContractorProfile : AggregateRoot<Guid>
{
    /// <summary>D-054.</summary>
    public const int MaxVerificationDocuments = 10;

    private readonly List<ContractorSkill> _skills = [];
    private readonly List<ContractorPenalty> _penalties = [];
    private List<string> _verificationDocumentUrls = [];

    public Guid UserAccountId { get; private set; }
    public string DisplayName { get; private set; } = null!;
    public string PhoneNumber { get; private set; } = null!;
    public string? Bio { get; private set; }
    public string City { get; private set; } = null!;

    /// <summary>Skills: the service categories the contractor works in.</summary>
    public IReadOnlyList<ContractorSkill> Skills => _skills;

    /// <summary>The category ids of <see cref="Skills"/>, ascending.</summary>
    public IReadOnlyList<int> CategoryIds => _skills.Select(s => s.CategoryId).OrderBy(id => id).ToList();

    /// <summary>Identity documents for the Admin's verification (D-054): absolute http/https URLs.</summary>
    public IReadOnlyList<string> VerificationDocumentUrls => _verificationDocumentUrls;
    public ContractorProfileStatus Status { get; private set; }
    public DateTime SubmittedAtUtc { get; private set; }
    public DateTime? VerifiedAtUtc { get; private set; }
    public DateTime? RejectedAtUtc { get; private set; }
    public string? RejectionReason { get; private set; }
    public DateTime? ActivatedAtUtc { get; private set; }
    public bool IsSuspended { get; private set; }

    /// <summary>2.9: penalties so far; never reset (spec section 9), also not when a suspension is lifted.</summary>
    public int PenaltyCount { get; private set; }

    public DateTime? SuspendedAtUtc { get; private set; }

    /// <summary>One per contract (owner rule 6, D-123).</summary>
    public IReadOnlyList<ContractorPenalty> Penalties => _penalties;

    /// <summary>Only active, non-suspended contractors can be matched, receive direct offers, or bid.</summary>
    public bool IsAvailableForMatching => Status == ContractorProfileStatus.Active && !IsSuspended;

    private ContractorProfile() { } // EF Core

    /// <summary>0.5 SubmitContractorProfile -> ProfileSubmitted (first submission).</summary>
    public static ErrorOr<ContractorProfile> Submit(
        Guid userAccountId,
        string displayName,
        string phoneNumber,
        string? bio,
        string city,
        IEnumerable<int> categoryIds,
        IEnumerable<string> verificationDocumentUrls,
        DateTime nowUtc)
    {
        var skills = categoryIds.Distinct().ToList();
        var documents = verificationDocumentUrls.Select(u => u.Trim()).ToList();
        var errors = ValidateDetails(displayName, phoneNumber, city, skills);
        errors.AddRange(ValidateDocuments(documents));
        if (errors.Count > 0)
        {
            return errors;
        }

        var profile = new ContractorProfile { Id = Guid.NewGuid(), UserAccountId = userAccountId };
        profile.MarkCreated(nowUtc);
        profile.ApplySubmission(displayName, phoneNumber, bio, city, skills, documents, nowUtc);
        return profile;
    }

    /// <summary>0.5 SubmitContractorProfile again after a 0.7 rejection -> ProfileSubmitted.</summary>
    public ErrorOr<Success> Resubmit(
        string displayName,
        string phoneNumber,
        string? bio,
        string city,
        IEnumerable<int> categoryIds,
        IEnumerable<string> verificationDocumentUrls,
        DateTime nowUtc)
    {
        if (Status != ContractorProfileStatus.Rejected)
        {
            return DomainErrors.ContractorProfile.CannotResubmit;
        }

        var skills = categoryIds.Distinct().ToList();
        var documents = verificationDocumentUrls.Select(u => u.Trim()).ToList();
        var errors = ValidateDetails(displayName, phoneNumber, city, skills);
        errors.AddRange(ValidateDocuments(documents));
        if (errors.Count > 0)
        {
            return errors;
        }

        ApplySubmission(displayName, phoneNumber, bio, city, skills, documents, nowUtc);
        return Result.Success;
    }

    /// <summary>0.6 VerifyContractorIdentity (Admin) -> ContractorIdentityVerified.</summary>
    public ErrorOr<Success> VerifyIdentity(DateTime nowUtc)
    {
        if (Status != ContractorProfileStatus.Submitted)
        {
            return DomainErrors.ContractorProfile.NotAwaitingVerification;
        }

        Status = ContractorProfileStatus.Verified;
        VerifiedAtUtc = nowUtc;
        AddDomainEvent(new ContractorIdentityVerified(Id, UserAccountId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>0.7 RejectContractorIdentity (Admin) -> ContractorIdentityRejected. The contractor may resubmit.</summary>
    public ErrorOr<Success> RejectIdentity(string reason, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return DomainErrors.ContractorProfile.RejectionReasonRequired;
        }

        if (Status != ContractorProfileStatus.Submitted)
        {
            return DomainErrors.ContractorProfile.NotAwaitingVerification;
        }

        Status = ContractorProfileStatus.Rejected;
        RejectedAtUtc = nowUtc;
        RejectionReason = reason.Trim();
        AddDomainEvent(new ContractorIdentityRejected(Id, UserAccountId, RejectionReason) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>0.8 ActivateContractor (System) -> ContractorActivated. Only after ContractorIdentityVerified.</summary>
    public ErrorOr<Success> Activate(DateTime nowUtc)
    {
        if (Status == ContractorProfileStatus.Active)
        {
            return DomainErrors.ContractorProfile.AlreadyActive;
        }

        if (Status != ContractorProfileStatus.Verified)
        {
            return DomainErrors.ContractorProfile.NotVerified;
        }

        Status = ContractorProfileStatus.Active;
        ActivatedAtUtc = nowUtc;
        AddDomainEvent(new ContractorActivated(Id, UserAccountId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// UpdateContractorProfile (D-057, not in spec section 7) -> ContractorProfileUpdated.
    /// Only an active profile; changes city, skills, bio and phone without a new verification.
    /// </summary>
    public ErrorOr<Success> Update(string city, IEnumerable<int> categoryIds, string? bio, string phoneNumber, DateTime nowUtc)
    {
        if (Status != ContractorProfileStatus.Active)
        {
            return DomainErrors.ContractorProfile.NotActive;
        }

        var skills = categoryIds.Distinct().ToList();
        var errors = ValidateDetails(DisplayName, phoneNumber, city, skills);
        if (errors.Count > 0)
        {
            return errors;
        }

        City = city.Trim();
        SetSkills(skills);
        Bio = string.IsNullOrWhiteSpace(bio) ? null : bio.Trim();
        PhoneNumber = phoneNumber.Trim();
        AddDomainEvent(new ContractorProfileUpdated(Id, UserAccountId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// 2.9 System PenalizeContractor -> ContractorWarned / ContractorFined / ContractorSuspended (spec section 9, D-123). A
    /// penalty is tied to the contract that caused it: a second one for the same contract does nothing and returns false.
    /// A suspension keeps the account usable (D-125); only new work is blocked.
    /// </summary>
    public bool Penalize(Guid jobContractId, PenaltyReason reason, PenaltyLadder ladder, decimal fineAmount, DateTime nowUtc)
    {
        if (_penalties.Any(p => p.JobContractId == jobContractId))
        {
            return false;
        }

        PenaltyCount++;
        var level = ladder.LevelOf(PenaltyCount);
        var fine = level == PenaltyLevel.Fine ? fineAmount : 0m;
        _penalties.Add(new ContractorPenalty(Id, jobContractId, PenaltyCount, level, reason, fine, nowUtc));
        switch (level)
        {
            case PenaltyLevel.Warning:
                AddDomainEvent(new ContractorWarned(Id, UserAccountId, jobContractId, PenaltyCount) { OccurredOnUtc = nowUtc });
                break;

            case PenaltyLevel.Fine:
                AddDomainEvent(new ContractorFined(Id, UserAccountId, jobContractId, PenaltyCount, fine) { OccurredOnUtc = nowUtc });
                break;

            default:
                IsSuspended = true;
                SuspendedAtUtc = nowUtc;
                AddDomainEvent(new ContractorSuspended(Id, UserAccountId, jobContractId, PenaltyCount, nowUtc) { OccurredOnUtc = nowUtc });
                break;
        }

        return true;
    }

    /// <summary>LiftContractorSuspension (Admin only, D-125) -> ContractorSuspensionLifted. PenaltyCount stays.</summary>
    public ErrorOr<Success> LiftSuspension(Guid adminAccountId, DateTime nowUtc)
    {
        if (!IsSuspended)
        {
            return DomainErrors.ContractorProfile.NotSuspended;
        }

        IsSuspended = false;
        SuspendedAtUtc = null;
        AddDomainEvent(new ContractorSuspensionLifted(Id, UserAccountId, adminAccountId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    private void ApplySubmission(
        string displayName,
        string phoneNumber,
        string? bio,
        string city,
        List<int> categoryIds,
        List<string> verificationDocumentUrls,
        DateTime nowUtc)
    {
        DisplayName = displayName.Trim();
        PhoneNumber = phoneNumber.Trim();
        Bio = string.IsNullOrWhiteSpace(bio) ? null : bio.Trim();
        City = city.Trim();
        SetSkills(categoryIds);
        _verificationDocumentUrls = verificationDocumentUrls;
        Status = ContractorProfileStatus.Submitted;
        SubmittedAtUtc = nowUtc;
        VerifiedAtUtc = null;
        RejectedAtUtc = null;
        RejectionReason = null;
        AddDomainEvent(new ProfileSubmitted(Id, UserAccountId) { OccurredOnUtc = nowUtc });
    }

    /// <summary>Keeps skills that stay, so only real changes reach the ContractorSkills table.</summary>
    private void SetSkills(List<int> categoryIds)
    {
        _skills.RemoveAll(s => !categoryIds.Contains(s.CategoryId));
        foreach (var categoryId in categoryIds.Where(id => _skills.All(s => s.CategoryId != id)))
        {
            _skills.Add(new ContractorSkill(Id, categoryId));
        }
    }

    private static List<Error> ValidateDocuments(List<string> documentUrls)
    {
        var errors = new List<Error>();
        if (documentUrls.Count == 0)
        {
            errors.Add(DomainErrors.ContractorProfile.VerificationDocumentsRequired);
        }

        if (documentUrls.Count > MaxVerificationDocuments)
        {
            errors.Add(DomainErrors.ContractorProfile.TooManyVerificationDocuments);
        }

        if (documentUrls.Any(u => !Urls.IsHttp(u)))
        {
            errors.Add(DomainErrors.ContractorProfile.InvalidVerificationDocumentUrl);
        }

        return errors;
    }

    private static List<Error> ValidateDetails(string displayName, string phoneNumber, string city, List<int> categoryIds)
    {
        var errors = new List<Error>();
        if (string.IsNullOrWhiteSpace(displayName))
        {
            errors.Add(DomainErrors.ContractorProfile.DisplayNameRequired);
        }

        if (string.IsNullOrWhiteSpace(phoneNumber))
        {
            errors.Add(DomainErrors.ContractorProfile.PhoneNumberRequired);
        }

        if (string.IsNullOrWhiteSpace(city))
        {
            errors.Add(DomainErrors.ContractorProfile.CityRequired);
        }

        if (categoryIds.Count == 0)
        {
            errors.Add(DomainErrors.ContractorProfile.SkillsRequired);
        }

        return errors;
    }
}

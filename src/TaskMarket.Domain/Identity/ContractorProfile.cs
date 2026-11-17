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
/// City, skills and categories are added in Phase 2; penalties and suspension in Phase 4.
/// </summary>
public sealed class ContractorProfile : AggregateRoot<Guid>
{
    public Guid UserAccountId { get; private set; }
    public string DisplayName { get; private set; } = null!;
    public string PhoneNumber { get; private set; } = null!;
    public string? Bio { get; private set; }
    public ContractorProfileStatus Status { get; private set; }
    public DateTime SubmittedAtUtc { get; private set; }
    public DateTime? VerifiedAtUtc { get; private set; }
    public DateTime? RejectedAtUtc { get; private set; }
    public string? RejectionReason { get; private set; }
    public DateTime? ActivatedAtUtc { get; private set; }
    public bool IsSuspended { get; private set; }

    /// <summary>Only active, non-suspended contractors can be matched, receive direct offers, or bid.</summary>
    public bool IsAvailableForMatching => Status == ContractorProfileStatus.Active && !IsSuspended;

    private ContractorProfile() { } // EF Core

    /// <summary>0.5 SubmitContractorProfile -> ProfileSubmitted (first submission).</summary>
    public static ErrorOr<ContractorProfile> Submit(
        Guid userAccountId, string displayName, string phoneNumber, string? bio, DateTime nowUtc)
    {
        var errors = ValidateDetails(displayName, phoneNumber);
        if (errors.Count > 0)
        {
            return errors;
        }

        var profile = new ContractorProfile { Id = Guid.NewGuid(), UserAccountId = userAccountId };
        profile.ApplySubmission(displayName, phoneNumber, bio, nowUtc);
        return profile;
    }

    /// <summary>0.5 SubmitContractorProfile again after a 0.7 rejection -> ProfileSubmitted.</summary>
    public ErrorOr<Success> Resubmit(string displayName, string phoneNumber, string? bio, DateTime nowUtc)
    {
        if (Status != ContractorProfileStatus.Rejected)
        {
            return DomainErrors.ContractorProfile.CannotResubmit;
        }

        var errors = ValidateDetails(displayName, phoneNumber);
        if (errors.Count > 0)
        {
            return errors;
        }

        ApplySubmission(displayName, phoneNumber, bio, nowUtc);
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

    private void ApplySubmission(string displayName, string phoneNumber, string? bio, DateTime nowUtc)
    {
        DisplayName = displayName.Trim();
        PhoneNumber = phoneNumber.Trim();
        Bio = string.IsNullOrWhiteSpace(bio) ? null : bio.Trim();
        Status = ContractorProfileStatus.Submitted;
        SubmittedAtUtc = nowUtc;
        VerifiedAtUtc = null;
        RejectedAtUtc = null;
        RejectionReason = null;
        AddDomainEvent(new ProfileSubmitted(Id, UserAccountId) { OccurredOnUtc = nowUtc });
    }

    private static List<Error> ValidateDetails(string displayName, string phoneNumber)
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

        return errors;
    }
}

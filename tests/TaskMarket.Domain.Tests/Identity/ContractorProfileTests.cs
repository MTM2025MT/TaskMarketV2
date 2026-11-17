using TaskMarket.Domain.Common;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Domain.Tests.Identity;

/// <summary>Rows 0.5 to 0.8 and the ContractorProfile rules of spec section 9.</summary>
public class ContractorProfileTests
{
    private static readonly DateTime Now = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid AccountId = Guid.NewGuid();

    private static ContractorProfile Submitted()
    {
        var profile = ContractorProfile.Submit(AccountId, "Bob the Builder", "+1 555 0100", "Plumbing", "Springfield", [1], Now).Value;
        profile.ClearDomainEvents();
        return profile;
    }

    private static ContractorProfile Verified()
    {
        var profile = Submitted();
        profile.VerifyIdentity(Now);
        profile.ClearDomainEvents();
        return profile;
    }

    private static ContractorProfile Rejected()
    {
        var profile = Submitted();
        profile.RejectIdentity("Document unreadable", Now);
        profile.ClearDomainEvents();
        return profile;
    }

    private static ContractorProfile Active()
    {
        var profile = Verified();
        profile.Activate(Now);
        profile.ClearDomainEvents();
        return profile;
    }

    // 0.5 Contractor SubmitContractorProfile -> ProfileSubmitted
    [Fact]
    public void Given_no_profile_When_SubmitContractorProfile_Then_ProfileSubmitted()
    {
        var result = ContractorProfile.Submit(AccountId, "  Bob  ", "+1 555 0100", null, " Springfield ", [1, 2, 2], Now);

        var profile = result.Value;
        var evt = profile.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProfileSubmitted>();
        evt.ContractorProfileId.ShouldBe(profile.Id);
        evt.UserAccountId.ShouldBe(AccountId);
        profile.Status.ShouldBe(ContractorProfileStatus.Submitted);
        profile.DisplayName.ShouldBe("Bob");
        profile.City.ShouldBe("Springfield");
        profile.CategoryIds.ShouldBe([1, 2]);
        profile.IsAvailableForMatching.ShouldBeFalse();
    }

    [Fact]
    public void Given_missing_details_When_SubmitContractorProfile_Then_validation_errors()
    {
        var result = ContractorProfile.Submit(AccountId, " ", "", null, " ", [], Now);

        result.IsError.ShouldBeTrue();
        result.Errors.ShouldContain(DomainErrors.ContractorProfile.DisplayNameRequired);
        result.Errors.ShouldContain(DomainErrors.ContractorProfile.PhoneNumberRequired);
        result.Errors.ShouldContain(DomainErrors.ContractorProfile.CityRequired);
        result.Errors.ShouldContain(DomainErrors.ContractorProfile.SkillsRequired);
    }

    // 0.7 -> 0.5: contractor may resubmit after rejection
    [Fact]
    public void Given_rejected_profile_When_SubmitContractorProfile_again_Then_ProfileSubmitted()
    {
        var profile = Rejected();

        var result = profile.Resubmit("Bob", "+1 555 0199", "Clear document attached", "Shelbyville", [3], Now.AddDays(1));

        result.IsError.ShouldBeFalse();
        profile.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProfileSubmitted>();
        profile.Status.ShouldBe(ContractorProfileStatus.Submitted);
        profile.RejectionReason.ShouldBeNull();
        profile.PhoneNumber.ShouldBe("+1 555 0199");
        profile.City.ShouldBe("Shelbyville");
        profile.CategoryIds.ShouldBe([3]);
    }

    [Theory]
    [InlineData(ContractorProfileStatus.Submitted)]
    [InlineData(ContractorProfileStatus.Verified)]
    [InlineData(ContractorProfileStatus.Active)]
    public void Given_profile_not_rejected_When_resubmitted_Then_error_and_no_event(ContractorProfileStatus status)
    {
        var profile = status switch
        {
            ContractorProfileStatus.Submitted => Submitted(),
            ContractorProfileStatus.Verified => Verified(),
            _ => Active(),
        };

        var result = profile.Resubmit("Bob", "+1 555 0100", null, "Springfield", [1], Now);

        result.FirstError.ShouldBe(DomainErrors.ContractorProfile.CannotResubmit);
        profile.DomainEvents.ShouldBeEmpty();
        profile.Status.ShouldBe(status);
    }

    // 0.6 Admin VerifyContractorIdentity -> ContractorIdentityVerified
    [Fact]
    public void Given_submitted_profile_When_VerifyContractorIdentity_Then_ContractorIdentityVerified()
    {
        var profile = Submitted();

        var result = profile.VerifyIdentity(Now);

        result.IsError.ShouldBeFalse();
        var evt = profile.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorIdentityVerified>();
        evt.ContractorProfileId.ShouldBe(profile.Id);
        evt.UserAccountId.ShouldBe(AccountId);
        profile.Status.ShouldBe(ContractorProfileStatus.Verified);
        profile.IsAvailableForMatching.ShouldBeFalse(); // not yet activated
    }

    [Fact]
    public void Given_rejected_profile_When_VerifyContractorIdentity_Then_error()
    {
        var profile = Rejected();

        profile.VerifyIdentity(Now).FirstError.ShouldBe(DomainErrors.ContractorProfile.NotAwaitingVerification);
        profile.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_verified_profile_When_VerifyContractorIdentity_again_Then_error()
    {
        var profile = Verified();

        profile.VerifyIdentity(Now).FirstError.ShouldBe(DomainErrors.ContractorProfile.NotAwaitingVerification);
        profile.DomainEvents.ShouldBeEmpty();
    }

    // 0.7 Admin RejectContractorIdentity -> ContractorIdentityRejected
    [Fact]
    public void Given_submitted_profile_When_RejectContractorIdentity_Then_ContractorIdentityRejected()
    {
        var profile = Submitted();

        var result = profile.RejectIdentity("Document unreadable", Now);

        result.IsError.ShouldBeFalse();
        profile.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorIdentityRejected>().Reason.ShouldBe("Document unreadable");
        profile.Status.ShouldBe(ContractorProfileStatus.Rejected);
    }

    [Fact]
    public void Given_submitted_profile_When_RejectContractorIdentity_without_reason_Then_validation_error()
    {
        var profile = Submitted();

        profile.RejectIdentity("  ", Now).FirstError.ShouldBe(DomainErrors.ContractorProfile.RejectionReasonRequired);
        profile.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_active_profile_When_RejectContractorIdentity_Then_error()
    {
        var profile = Active();

        profile.RejectIdentity("Too late", Now).FirstError.ShouldBe(DomainErrors.ContractorProfile.NotAwaitingVerification);
        profile.DomainEvents.ShouldBeEmpty();
    }

    // 0.8 System ActivateContractor -> ContractorActivated
    [Fact]
    public void Given_verified_profile_When_ActivateContractor_Then_ContractorActivated_and_available_for_matching()
    {
        var profile = Verified();

        var result = profile.Activate(Now);

        result.IsError.ShouldBeFalse();
        profile.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorActivated>().ContractorProfileId.ShouldBe(profile.Id);
        profile.Status.ShouldBe(ContractorProfileStatus.Active);
        profile.IsAvailableForMatching.ShouldBeTrue();
    }

    // Rule: ActivateContractor only after ContractorIdentityVerified
    [Fact]
    public void Given_submitted_profile_When_ActivateContractor_Then_NotVerified_error()
    {
        var profile = Submitted();

        profile.Activate(Now).FirstError.ShouldBe(DomainErrors.ContractorProfile.NotVerified);
        profile.DomainEvents.ShouldBeEmpty();
        profile.IsAvailableForMatching.ShouldBeFalse();
    }

    [Fact]
    public void Given_rejected_profile_When_ActivateContractor_Then_NotVerified_error()
    {
        var profile = Rejected();

        profile.Activate(Now).FirstError.ShouldBe(DomainErrors.ContractorProfile.NotVerified);
        profile.DomainEvents.ShouldBeEmpty();
    }

    // Timer/System command "state moved on": activating twice raises nothing
    [Fact]
    public void Given_active_profile_When_ActivateContractor_again_Then_AlreadyActive_and_no_event()
    {
        var profile = Active();

        profile.Activate(Now).FirstError.ShouldBe(DomainErrors.ContractorProfile.AlreadyActive);
        profile.DomainEvents.ShouldBeEmpty();
    }
}

using ErrorOr;

namespace TaskMarket.Domain.Common;

public static class DomainErrors
{
    public static class UserAccount
    {
        public static readonly Error AlreadyConfirmed =
            Error.Conflict("UserAccount.AlreadyConfirmed", "The account is already confirmed.");

        public static readonly Error VerificationTokenExpired =
            Error.Validation("UserAccount.VerificationTokenExpired", "The verification token has expired. Request a new one.");

        public static readonly Error InvalidVerificationToken =
            Error.Validation("UserAccount.InvalidVerificationToken", "The verification token is invalid.");

        public static readonly Error NotFound =
            Error.NotFound("UserAccount.NotFound", "The account was not found.");

        public static readonly Error NotConfirmed =
            Error.Forbidden("UserAccount.NotConfirmed", "The account email is not confirmed.");
    }

    public static class ContractorProfile
    {
        public static readonly Error NotFound =
            Error.NotFound("ContractorProfile.NotFound", "The contractor profile was not found.");

        public static readonly Error AlreadyExists =
            Error.Conflict("ContractorProfile.AlreadyExists", "A contractor profile already exists for this account and cannot be resubmitted in its current state.");

        public static readonly Error NotAwaitingVerification =
            Error.Conflict("ContractorProfile.NotAwaitingVerification", "Only a submitted profile can be verified or rejected.");

        public static readonly Error NotVerified =
            Error.Conflict("ContractorProfile.NotVerified", "A contractor can only be activated after identity verification.");

        public static readonly Error AlreadyActive =
            Error.Conflict("ContractorProfile.AlreadyActive", "The contractor is already active.");

        public static readonly Error CannotResubmit =
            Error.Conflict("ContractorProfile.CannotResubmit", "Only a rejected profile can be resubmitted.");

        public static readonly Error DisplayNameRequired =
            Error.Validation("ContractorProfile.DisplayNameRequired", "Display name is required.");

        public static readonly Error PhoneNumberRequired =
            Error.Validation("ContractorProfile.PhoneNumberRequired", "Phone number is required.");

        public static readonly Error RejectionReasonRequired =
            Error.Validation("ContractorProfile.RejectionReasonRequired", "A rejection reason is required.");
    }
}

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

        public static readonly Error FirstNameRequired =
            Error.Validation("UserAccount.FirstNameRequired", "First name is required.");

        public static readonly Error LastNameRequired =
            Error.Validation("UserAccount.LastNameRequired", "Last name is required.");

        public static readonly Error PhoneNumberRequired =
            Error.Validation("UserAccount.PhoneNumberRequired", "Phone number is required.");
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

        public static readonly Error CityRequired =
            Error.Validation("ContractorProfile.CityRequired", "City is required.");

        public static readonly Error SkillsRequired =
            Error.Validation("ContractorProfile.SkillsRequired", "At least one service category (skill) is required.");

        public static readonly Error VerificationDocumentsRequired =
            Error.Validation("ContractorProfile.VerificationDocumentsRequired", "At least one verification document is required.");

        public static readonly Error TooManyVerificationDocuments =
            Error.Validation("ContractorProfile.TooManyVerificationDocuments",
                $"At most {TaskMarket.Domain.Identity.ContractorProfile.MaxVerificationDocuments} verification documents.");

        public static readonly Error InvalidVerificationDocumentUrl =
            Error.Validation("ContractorProfile.InvalidVerificationDocumentUrl", "Verification documents must be absolute http or https URLs.");

        public static readonly Error NotActive =
            Error.Conflict("ContractorProfile.NotActive", "Only an active contractor profile can be updated.");

        public static readonly Error NotAvailable =
            Error.Conflict("ContractorProfile.NotAvailable", "Only active, non-suspended contractors can be matched, receive direct offers, or bid.");

        public static readonly Error NotSuspended =
            Error.Conflict("ContractorProfile.NotSuspended", "The contractor is not suspended.");

        public static readonly Error Suspended =
            Error.Conflict("ContractorProfile.Suspended",
                "The contractor is suspended and cannot take new work. Open contracts he may finish are not affected.");
    }

    public static class ServiceCategory
    {
        public static readonly Error NotFound =
            Error.Validation("ServiceCategory.NotFound", "The service category does not exist.");
    }

    public static class Task
    {
        public static readonly Error NotFound =
            Error.NotFound("Task.NotFound", "The task was not found.");

        public static readonly Error NotOwner =
            Error.Forbidden("Task.NotOwner", "Only the customer who posted the task can do this.");

        public static readonly Error NotVisible =
            Error.Forbidden("Task.NotVisible", "Only the customer, contractors with an offer or bid, and (while bidding is open) contractors can see this task.");

        public static readonly Error TitleRequired =
            Error.Validation("Task.TitleRequired", "Title is required.");

        public static readonly Error TooManyPhotos =
            Error.Validation("Task.TooManyPhotos", $"A task can have at most {TaskMarket.Domain.Marketplace.TaskItem.MaxPhotos} photos.");

        public static readonly Error InvalidPhotoUrl =
            Error.Validation("Task.InvalidPhotoUrl", "Photo URLs must be absolute http or https URLs.");

        public static readonly Error CategoryRequired =
            Error.Validation("Task.CategoryRequired", "A category is required before the task can be published or offered.");

        public static readonly Error CityRequired =
            Error.Validation("Task.CityRequired", "A city is required before the task can be published or offered.");

        public static readonly Error StreetRequired =
            Error.Validation("Task.StreetRequired", "The street is required before the task can be published or offered.");

        public static readonly Error BuildingRequired =
            Error.Validation("Task.BuildingRequired", "The building is required before the task can be published or offered.");

        public static readonly Error BudgetMustBePositive =
            Error.Validation("Task.BudgetMustBePositive", "The budget must be greater than 0.");

        public static readonly Error CannotCancel =
            Error.Conflict("Task.CannotCancel", "Only a task in Draft, OfferPending or Published can be cancelled before hire.");

        public static readonly Error AgreementPending =
            Error.Conflict("Task.AgreementPending", "An offer or bid was already accepted; the contractor is being hired.");

        public static readonly Error ScheduledDateRequired =
            Error.Validation("Task.ScheduledDateRequired", "A scheduled date is required before the task can be published or offered.");

        public static readonly Error ScheduledDateMustBeInFuture =
            Error.Validation("Task.ScheduledDateMustBeInFuture", "The scheduled date must be in the future.");

        public static readonly Error NotDraft =
            Error.Conflict("Task.NotDraft", "Only a draft task can be changed, published or offered.");

        public static readonly Error NotClosed =
            Error.Conflict("Task.NotClosed", "Only a closed task can be reposted.");

        public static readonly Error NotOpenForBidding =
            Error.Conflict("Task.NotOpenForBidding", "The task is not open for bidding in this bidding round.");

        public static readonly Error NotAwaitingThisOffer =
            Error.Conflict("Task.NotAwaitingThisOffer", "The task is not waiting for this direct offer.");

        public static readonly Error ContractorAlreadyHired =
            Error.Conflict("Task.ContractorAlreadyHired", "A contractor is already hired for this task.");

        public static readonly Error NotOpenForHire =
            Error.Conflict("Task.NotOpenForHire", "The task has no open offer or bidding to hire from.");

        public static readonly Error HasActiveContract =
            Error.Conflict("Task.HasActiveContract", "The task has an active job contract.");
    }

    public static class Negotiation
    {
        public static readonly Error PriceMustBePositive =
            Error.Validation("Negotiation.PriceMustBePositive", "Price must be greater than 0.");

        public static readonly Error ProposedDateMustBeInFuture =
            Error.Validation("Negotiation.ProposedDateMustBeInFuture", "The proposed date must be in the future.");

        public static readonly Error MustImprovePrice =
            Error.Validation("Negotiation.MustImprovePrice",
                "The side that sent the last offer may only send another one that improves the price for the other side (contractor lower, customer higher).");

        public static readonly Error NotYourTurn =
            Error.Conflict("Negotiation.NotYourTurn", "Only the side that did not send the last offer can accept or reject it.");

        public static readonly Error NoOpenCounter =
            Error.Conflict("Negotiation.NoOpenCounter", "There is no open counter offer to accept or reject.");

        public static readonly Error AlreadyCountered =
            Error.Conflict("Negotiation.AlreadyCountered", "The original offer was countered; accept or reject the latest counter instead.");

        public static readonly Error Closed =
            Error.Conflict("Negotiation.Closed", "No action is allowed: the negotiation is accepted, declined, expired, ended, rejected or withdrawn.");

        public static readonly Error NoteTooLong =
            Error.Validation("Negotiation.NoteTooLong", $"A note can have at most {TaskMarket.Domain.Marketplace.Negotiation.MaxNoteLength} characters.");

        public static readonly Error CannotDealWithOwnTask =
            Error.Validation("Negotiation.CannotDealWithOwnTask", "A contractor cannot bid on, or receive an offer for, a task posted by their own account.");
    }

    public static class DirectOffer
    {
        public static readonly Error NotFound =
            Error.NotFound("DirectOffer.NotFound", "The direct offer was not found.");

        public static readonly Error NotParticipant =
            Error.Forbidden("DirectOffer.NotParticipant", "Only the customer or the contractor of this offer can do this.");
    }

    public static class Bid
    {
        public static readonly Error NotFound =
            Error.NotFound("Bid.NotFound", "The bid was not found.");

        public static readonly Error NotParticipant =
            Error.Forbidden("Bid.NotParticipant", "Only the customer or the contractor of this bid can do this.");

        public static readonly Error OpenBidExists =
            Error.Conflict("Bid.OpenBidExists", "You already have an open bid on this task.");
    }

    public static class ChatChannel
    {
        public static readonly Error NotFound =
            Error.NotFound("ChatChannel.NotFound", "The chat was not found.");

        public static readonly Error NotParticipant =
            Error.Forbidden("ChatChannel.NotParticipant", "Only the customer and the contractor of this chat can use it.");

        public static readonly Error MessageRequired =
            Error.Validation("ChatChannel.MessageRequired", "The message text is required.");

        public static readonly Error MessageTooLong =
            Error.Validation("ChatChannel.MessageTooLong", $"A message can have at most {TaskMarket.Domain.Communication.ChatChannel.MaxMessageLength} characters.");

        public static readonly Error MessageNotFound =
            Error.NotFound("ChatChannel.MessageNotFound", "The message was not found in this chat.");

        public static readonly Error CannotReadOwnMessage =
            Error.Conflict("ChatChannel.CannotReadOwnMessage", "Only the recipient can mark a message as read.");
    }

    public static class JobContract
    {
        public static readonly Error PriceMustBePositive =
            Error.Validation("JobContract.PriceMustBePositive", "Price must be greater than 0.");

        public static readonly Error NotFound =
            Error.NotFound("JobContract.NotFound", "The job contract was not found.");

        public static readonly Error NotCustomer =
            Error.Forbidden("JobContract.NotCustomer", "Only the customer of this contract can do this.");

        public static readonly Error NotParticipant =
            Error.Forbidden("JobContract.NotParticipant", "Only the customer or the contractor of this contract can see it.");

        public static readonly Error NotAwaitingPayment =
            Error.Conflict("JobContract.NotAwaitingPayment", "This contract is not waiting for payment.");

        public static readonly Error PaymentWindowClosed =
            Error.Conflict("JobContract.PaymentWindowClosed", "The payment window for this contract has ended.");

        public static readonly Error EscrowOfAnotherContract =
            Error.Conflict("JobContract.EscrowOfAnotherContract", "The escrow payment belongs to another contract.");

        public static readonly Error EscrowNotFunded =
            Error.Conflict("JobContract.EscrowNotFunded", "The escrow payment is not funded.");

        public static readonly Error FundedAmountMismatch =
            Error.Conflict("JobContract.FundedAmountMismatch", "The amount held in escrow does not equal the contract price.");

        public static readonly Error NotContractor =
            Error.Forbidden("JobContract.NotContractor", "Only the contractor of this contract can do this.");

        public static readonly Error NotFunded =
            Error.Conflict("JobContract.NotFunded", "Work can only start after the payment is held in escrow.");

        public static readonly Error WorkAlreadyStarted =
            Error.Conflict("JobContract.WorkAlreadyStarted", "Work on this contract has already started.");

        public static readonly Error WorkNotStarted =
            Error.Conflict("JobContract.WorkNotStarted", "Work on this contract is not in progress.");

        public static readonly Error WorkNotCompleted =
            Error.Conflict("JobContract.WorkNotCompleted", "The work is not waiting for the customer's approval.");

        public static readonly Error RevisionLimitReached =
            Error.Conflict("JobContract.RevisionLimitReached",
                "The maximum number of revisions was reached. The work can now only be approved.");

        public static readonly Error WorkNotApproved =
            Error.Conflict("JobContract.WorkNotApproved", "The work of this contract is not approved.");

        public static readonly Error CannotCancel =
            Error.Conflict("JobContract.CannotCancel",
                "A contract can only be cancelled after it is paid and before the work starts.");

        public static readonly Error CannotDispute =
            Error.Conflict("JobContract.CannotDispute",
                "A dispute can only be raised when the work is completed, or rejected and the dispute window is open.");

        public static readonly Error DisputeWindowClosed =
            Error.Conflict("JobContract.DisputeWindowClosed", "The time to raise a dispute about the rejection has ended.");

        public static readonly Error NotDisputed =
            Error.Conflict("JobContract.NotDisputed", "This contract is not in an open dispute.");

        public static readonly Error ContractorNotSuspended =
            Error.Conflict("JobContract.ContractorNotSuspended", "Only contracts of a suspended contractor can be cancelled by an Admin.");
    }

    public static class Dispute
    {
        public static readonly Error NotFound =
            Error.NotFound("Dispute.NotFound", "The dispute was not found.");

        public static readonly Error AlreadyExists =
            Error.Conflict("Dispute.AlreadyExists", "This contract already has a dispute. There is only one dispute per contract.");

        public static readonly Error NotParticipant =
            Error.Forbidden("Dispute.NotParticipant", "Only the customer or the contractor of this contract can do this.");

        public static readonly Error NotOpen =
            Error.Conflict("Dispute.NotOpen", "The dispute is already resolved.");

        public static readonly Error TextRequired =
            Error.Validation("Dispute.TextRequired", "Describe the problem.");

        public static readonly Error TextTooLong =
            Error.Validation("Dispute.TextTooLong", $"The text can have at most {TaskMarket.Domain.Execution.DisputeTicket.MaxTextLength} characters.");

        public static readonly Error TooManyUrls =
            Error.Validation("Dispute.TooManyUrls", $"At most {TaskMarket.Domain.Execution.DisputeTicket.MaxUrls} evidence URLs.");

        public static readonly Error InvalidUrl =
            Error.Validation("Dispute.InvalidUrl", "Evidence URLs must be absolute http or https URLs.");

        public static readonly Error InvalidContractorPercent =
            Error.Validation("Dispute.InvalidContractorPercent", "A split needs a contractor percent from 1 to 99; other rulings none.");

        public static readonly Error NoteRequired =
            Error.Validation("Dispute.NoteRequired", "Explain the ruling.");
    }

    public static class Review
    {
        public static readonly Error InvalidRating =
            Error.Validation("Review.InvalidRating", "The rating must be from 1 to 5.");

        public static readonly Error CommentTooLong =
            Error.Validation("Review.CommentTooLong",
                $"The comment can have at most {TaskMarket.Domain.Execution.Review.MaxCommentLength} characters.");

        public static readonly Error WorkNotApproved =
            Error.Conflict("Review.WorkNotApproved", "A review is only possible after the work is approved.");

        public static readonly Error EscrowNotReleased =
            Error.Conflict("Review.EscrowNotReleased", "A review is only possible after the payment is released to the contractor.");

        public static readonly Error AlreadyReviewed =
            Error.Conflict("Review.AlreadyReviewed", "You have already reviewed this contract.");
    }

    public static class Payout
    {
        public static readonly Error AmountMustBePositive =
            Error.Validation("Payout.AmountMustBePositive", "The payout amount must be greater than 0.");

        public static readonly Error InvalidFeePercent =
            Error.Validation("Payout.InvalidFeePercent", "The platform fee percent must be from 0 to 100.");

        public static readonly Error NotFound =
            Error.NotFound("Payout.NotFound", "The payout was not found.");

        public static readonly Error NotWaitingForAdmin =
            Error.Conflict("Payout.NotWaitingForAdmin", "This payout does not need an Admin.");

        public static readonly Error FineTooLarge =
            Error.Validation("Payout.FineTooLarge", "Fines can take a payout down to 0, not below.");
    }

    public static class ContractorFine
    {
        public static readonly Error AmountMustBePositive =
            Error.Validation("ContractorFine.AmountMustBePositive", "A fine must be greater than 0.");
    }

    public static class CustomerWallet
    {
        public static readonly Error AmountMustBePositive =
            Error.Validation("CustomerWallet.AmountMustBePositive", "A discount credit must be greater than 0.");
    }

    public static class EscrowPayment
    {
        public static readonly Error NotFound =
            Error.NotFound("EscrowPayment.NotFound", "The escrow payment was not found.");

        public static readonly Error AmountMustBePositive =
            Error.Validation("EscrowPayment.AmountMustBePositive", "The amount must be greater than 0.");

        public static readonly Error AlreadyAuthorized =
            Error.Conflict("EscrowPayment.AlreadyAuthorized", "The payment method for this contract is already authorized.");

        public static readonly Error NotAuthorized =
            Error.Conflict("EscrowPayment.NotAuthorized", "Funds can only be captured after the payment method is authorized.");

        public static readonly Error AuthorizationDeclined =
            Error.Conflict("EscrowPayment.AuthorizationDeclined", "The payment method was declined. Try again within the payment window.");

        public static readonly Error GatewayUnavailable =
            Error.Failure("EscrowPayment.GatewayUnavailable", "The payment provider did not give a result. Try again.");

        public static readonly Error PaymentUnderReview =
            Error.Conflict("EscrowPayment.PaymentUnderReview",
                "Our team is checking your last payment with the payment provider. Please do not pay again.");

        public static readonly Error PaymentBeingConfirmed =
            Error.Conflict("EscrowPayment.PaymentBeingConfirmed",
                "We are still confirming your last payment with the payment provider. Please do not pay again.");

        public static readonly Error PreviousHoldNotReleased =
            Error.Conflict("EscrowPayment.PreviousHoldNotReleased",
                "The hold of your previous payment could not be released yet, so a new payment cannot start. Try again later.");

        public static readonly Error Closed =
            Error.Conflict("EscrowPayment.Closed", "This payment is closed because the hire was cancelled.");

        public static readonly Error AlreadyReleased =
            Error.Conflict("EscrowPayment.AlreadyReleased", "The money of this payment was already released to the contractor.");

        public static readonly Error NotFunded =
            Error.Conflict("EscrowPayment.NotFunded", "The escrow payment is not funded, so it cannot be released.");

        public static readonly Error OfAnotherContract =
            Error.Conflict("EscrowPayment.OfAnotherContract", "The escrow payment belongs to another contract.");

        public static readonly Error AmountMismatch =
            Error.Conflict("EscrowPayment.AmountMismatch", "The amount held in escrow does not equal the contract price.");

        public static readonly Error Frozen =
            Error.Conflict("EscrowPayment.Frozen", "The escrow is frozen by a dispute; only the Admin's ruling can move the money.");

        public static readonly Error NotWaitingForAdmin =
            Error.Conflict("EscrowPayment.NotWaitingForAdmin", "This escrow payment does not need an Admin.");
    }
}

using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Execution;

public enum ReviewSide
{
    /// <summary>2.26 ReviewContractor.</summary>
    CustomerReviewsContractor = 1,

    /// <summary>2.27 ReviewCustomer.</summary>
    ContractorReviewsCustomer = 2,
}

/// <summary>2.26 ReviewContractor.</summary>
public sealed record ContractorReviewed(
    Guid ReviewId, Guid JobContractId, Guid ContractorProfileId, Guid ContractorAccountId, int Rating) : DomainEvent;

/// <summary>2.27 ReviewCustomer.</summary>
public sealed record CustomerReviewed(Guid ReviewId, Guid JobContractId, Guid CustomerAccountId, int Rating) : DomainEvent;

/// <summary>
/// Review (spec section 6): one per side per contract (unique index; the handler checks first). Rules (spec section 9,
/// D-102): only after the work is approved and the escrow is released; rating 1 to 5; optional comment.
/// </summary>
public sealed class Review : AggregateRoot<Guid>
{
    public const int MinRating = 1;
    public const int MaxRating = 5;
    public const int MaxCommentLength = 1000;

    public Guid JobContractId { get; private set; }
    public Guid TaskId { get; private set; }
    public ReviewSide Side { get; private set; }
    public Guid ReviewerAccountId { get; private set; }
    public Guid RevieweeAccountId { get; private set; }

    /// <summary>The contract's contractor, for the contractor's rating (D-103).</summary>
    public Guid ContractorProfileId { get; private set; }

    public int Rating { get; private set; }
    public string? Comment { get; private set; }

    private Review() { } // EF Core

    /// <summary>2.26 Customer ReviewContractor -> ContractorReviewed.</summary>
    public static ErrorOr<Review> ReviewContractor(
        JobContract contract, bool escrowReleased, int rating, string? comment, DateTime nowUtc)
    {
        var created = Create(contract, ReviewSide.CustomerReviewsContractor, contract.CustomerAccountId,
            contract.ContractorAccountId, escrowReleased, rating, comment, nowUtc);
        if (created.IsError)
        {
            return created.Errors;
        }

        var review = created.Value;
        review.AddDomainEvent(new ContractorReviewed(
            review.Id, contract.Id, contract.ContractorProfileId, contract.ContractorAccountId, review.Rating)
        {
            OccurredOnUtc = nowUtc,
        });
        return review;
    }

    /// <summary>2.27 Contractor ReviewCustomer -> CustomerReviewed.</summary>
    public static ErrorOr<Review> ReviewCustomer(
        JobContract contract, bool escrowReleased, int rating, string? comment, DateTime nowUtc)
    {
        var created = Create(contract, ReviewSide.ContractorReviewsCustomer, contract.ContractorAccountId,
            contract.CustomerAccountId, escrowReleased, rating, comment, nowUtc);
        if (created.IsError)
        {
            return created.Errors;
        }

        var review = created.Value;
        review.AddDomainEvent(new CustomerReviewed(review.Id, contract.Id, contract.CustomerAccountId, review.Rating)
        {
            OccurredOnUtc = nowUtc,
        });
        return review;
    }

    private static ErrorOr<Review> Create(
        JobContract contract,
        ReviewSide side,
        Guid reviewerAccountId,
        Guid revieweeAccountId,
        bool escrowReleased,
        int rating,
        string? comment,
        DateTime nowUtc)
    {
        if (rating is < MinRating or > MaxRating)
        {
            return DomainErrors.Review.InvalidRating;
        }

        var trimmed = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (trimmed?.Length > MaxCommentLength)
        {
            return DomainErrors.Review.CommentTooLong;
        }

        if (contract.Status != JobContractStatus.WorkApproved)
        {
            return DomainErrors.Review.WorkNotApproved;
        }

        if (!escrowReleased)
        {
            return DomainErrors.Review.EscrowNotReleased;
        }

        var review = new Review
        {
            Id = Guid.NewGuid(),
            JobContractId = contract.Id,
            TaskId = contract.TaskId,
            Side = side,
            ReviewerAccountId = reviewerAccountId,
            RevieweeAccountId = revieweeAccountId,
            ContractorProfileId = contract.ContractorProfileId,
            Rating = rating,
            Comment = trimmed,
        };
        review.MarkCreated(nowUtc);
        return review;
    }
}

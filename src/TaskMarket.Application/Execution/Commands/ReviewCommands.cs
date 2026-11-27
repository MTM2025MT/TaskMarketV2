using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Execution.Commands;

public sealed record ReviewResult(Guid ReviewId);

/// <summary>
/// 2.26 Customer ReviewContractor -> ContractorReviewed. Only the contract's customer, once, after the work is approved and
/// the escrow released (D-102).
/// </summary>
public sealed record ReviewContractor(Guid CustomerAccountId, Guid JobContractId, int Rating, string? Comment)
    : ICommand<ErrorOr<ReviewResult>>;

/// <summary>
/// 2.27 Contractor ReviewCustomer -> CustomerReviewed. Only the contract's contractor, once, after the work is approved and
/// the escrow released (D-102).
/// </summary>
public sealed record ReviewCustomer(Guid ContractorAccountId, Guid JobContractId, int Rating, string? Comment)
    : ICommand<ErrorOr<ReviewResult>>;

public sealed class ReviewContractorValidator : AbstractValidator<ReviewContractor>
{
    public ReviewContractorValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
        RuleFor(x => x.Rating).InclusiveBetween(Review.MinRating, Review.MaxRating);
        RuleFor(x => x.Comment).MaximumLength(Review.MaxCommentLength);
    }
}

public sealed class ReviewCustomerValidator : AbstractValidator<ReviewCustomer>
{
    public ReviewCustomerValidator()
    {
        RuleFor(x => x.ContractorAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
        RuleFor(x => x.Rating).InclusiveBetween(Review.MinRating, Review.MaxRating);
        RuleFor(x => x.Comment).MaximumLength(Review.MaxCommentLength);
    }
}

/// <summary>
/// Both review rows. "Released" is read from the escrow, the source of truth for money (D-089). A second review of the same
/// side is refused here; two at the same moment are stopped by the unique index (409, D-043).
/// </summary>
public abstract class ReviewHandler(
    IJobContractRepository contracts,
    IEscrowPaymentRepository payments,
    IReviewRepository reviews,
    IUnitOfWork unitOfWork,
    IClock clock)
{
    protected async ValueTask<ErrorOr<ReviewResult>> ReviewAsync(
        Guid jobContractId,
        ReviewSide side,
        Func<JobContract, bool> isReviewer,
        Error notReviewer,
        Func<JobContract, bool, DateTime, ErrorOr<Review>> create,
        CancellationToken cancellationToken)
    {
        var contract = await contracts.GetByIdAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        if (!isReviewer(contract))
        {
            return notReviewer;
        }

        if (await reviews.ExistsAsync(contract.Id, side, cancellationToken))
        {
            return DomainErrors.Review.AlreadyReviewed;
        }

        var payment = await payments.GetByJobContractIdAsync(contract.Id, cancellationToken);
        var released = payment?.Status == EscrowPaymentStatus.Released;
        var review = create(contract, released, clock.UtcNow);
        if (review.IsError)
        {
            return review.Errors;
        }

        reviews.Add(review.Value);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new ReviewResult(review.Value.Id);
    }
}

public sealed class ReviewContractorHandler(
    IJobContractRepository contracts,
    IEscrowPaymentRepository payments,
    IReviewRepository reviews,
    IUnitOfWork unitOfWork,
    IClock clock)
    : ReviewHandler(contracts, payments, reviews, unitOfWork, clock), ICommandHandler<ReviewContractor, ErrorOr<ReviewResult>>
{
    public ValueTask<ErrorOr<ReviewResult>> Handle(ReviewContractor command, CancellationToken cancellationToken) =>
        ReviewAsync(command.JobContractId, ReviewSide.CustomerReviewsContractor,
            c => c.CustomerAccountId == command.CustomerAccountId, DomainErrors.JobContract.NotCustomer,
            (c, released, now) => Review.ReviewContractor(c, released, command.Rating, command.Comment, now),
            cancellationToken);
}

public sealed class ReviewCustomerHandler(
    IJobContractRepository contracts,
    IEscrowPaymentRepository payments,
    IReviewRepository reviews,
    IUnitOfWork unitOfWork,
    IClock clock)
    : ReviewHandler(contracts, payments, reviews, unitOfWork, clock), ICommandHandler<ReviewCustomer, ErrorOr<ReviewResult>>
{
    public ValueTask<ErrorOr<ReviewResult>> Handle(ReviewCustomer command, CancellationToken cancellationToken) =>
        ReviewAsync(command.JobContractId, ReviewSide.ContractorReviewsCustomer,
            c => c.ContractorAccountId == command.ContractorAccountId, DomainErrors.JobContract.NotContractor,
            (c, released, now) => Review.ReviewCustomer(c, released, command.Rating, command.Comment, now),
            cancellationToken);
}

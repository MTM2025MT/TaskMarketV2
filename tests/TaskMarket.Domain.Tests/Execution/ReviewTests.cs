using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Domain.Tests.Execution;

/// <summary>Rows 2.26 and 2.27 and the Review rules of spec section 9 (D-102). "Once per side" is the unique index.</summary>
public class ReviewTests
{
    private static readonly DateTime Now = new(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);

    // 2.26 Customer ReviewContractor -> ContractorReviewed
    [Fact]
    public void Given_approved_and_released_contract_When_ReviewContractor_Then_ContractorReviewed()
    {
        var contract = JobContractWorkTests.Approved();

        var review = Review.ReviewContractor(contract, escrowReleased: true, 5, "  Great work  ", Now).Value;

        var evt = review.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorReviewed>();
        evt.ContractorProfileId.ShouldBe(contract.ContractorProfileId);
        evt.Rating.ShouldBe(5);
        review.Side.ShouldBe(ReviewSide.CustomerReviewsContractor);
        review.ReviewerAccountId.ShouldBe(contract.CustomerAccountId);
        review.RevieweeAccountId.ShouldBe(contract.ContractorAccountId);
        review.Comment.ShouldBe("Great work");
        review.CreatedAtUtc.ShouldBe(Now);
    }

    // 2.27 Contractor ReviewCustomer -> CustomerReviewed
    [Fact]
    public void Given_approved_and_released_contract_When_ReviewCustomer_Then_CustomerReviewed()
    {
        var contract = JobContractWorkTests.Approved();

        var review = Review.ReviewCustomer(contract, escrowReleased: true, 4, null, Now).Value;

        review.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<CustomerReviewed>().CustomerAccountId
            .ShouldBe(contract.CustomerAccountId);
        review.Side.ShouldBe(ReviewSide.ContractorReviewsCustomer);
        review.ReviewerAccountId.ShouldBe(contract.ContractorAccountId);
        review.Comment.ShouldBeNull();
    }

    // H: too early.
    [Fact]
    public void Given_work_not_approved_When_reviewing_Then_WorkNotApproved()
    {
        var contract = JobContractWorkTests.Funded();

        Review.ReviewContractor(contract, escrowReleased: true, 5, null, Now).FirstError
            .ShouldBe(DomainErrors.Review.WorkNotApproved);
        Review.ReviewCustomer(contract, escrowReleased: true, 5, null, Now).FirstError
            .ShouldBe(DomainErrors.Review.WorkNotApproved);
    }

    // Rule: allowed only after EscrowReleased (spec section 9, 15).
    [Fact]
    public void Given_escrow_not_released_When_reviewing_Then_EscrowNotReleased()
    {
        var contract = JobContractWorkTests.Approved();

        Review.ReviewContractor(contract, escrowReleased: false, 5, null, Now).FirstError
            .ShouldBe(DomainErrors.Review.EscrowNotReleased);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    public void Given_rating_outside_1_to_5_When_reviewing_Then_InvalidRating(int rating)
    {
        Review.ReviewContractor(JobContractWorkTests.Approved(), escrowReleased: true, rating, null, Now).FirstError
            .ShouldBe(DomainErrors.Review.InvalidRating);
    }

    [Fact]
    public void Given_too_long_comment_When_reviewing_Then_CommentTooLong()
    {
        var comment = new string('x', Review.MaxCommentLength + 1);

        Review.ReviewCustomer(JobContractWorkTests.Approved(), escrowReleased: true, 3, comment, Now).FirstError
            .ShouldBe(DomainErrors.Review.CommentTooLong);
        Review.ReviewCustomer(JobContractWorkTests.Approved(), escrowReleased: true, 3, comment[..^1], Now).IsError
            .ShouldBeFalse();
    }
}

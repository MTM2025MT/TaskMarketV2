using TaskMarket.Domain.Common;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Domain.Tests.Marketplace;

/// <summary>Rows 1.12 to 1.19 and the Bid rules of spec section 9.</summary>
public class BidTests
{
    private static readonly DateTime Now = TaskItemTests.Now;
    private static readonly DateTime Proposed = Now.AddDays(7);
    private static readonly Guid TaskId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly Guid ProfileId = Guid.NewGuid();
    private static readonly Guid ContractorId = Guid.NewGuid();

    private const NegotiationSide Customer = NegotiationSide.Customer;
    private const NegotiationSide Contractor = NegotiationSide.Contractor;

    private static Bid Submitted(decimal price = 200m)
    {
        var bid = Bid.Submit(TaskId, 1, CustomerId, ProfileId, ContractorId, price, Proposed, null, Now).Value;
        bid.ClearDomainEvents();
        return bid;
    }

    /// <summary>Contractor bid 200, customer countered 150.</summary>
    private static Bid CounteredByCustomer()
    {
        var bid = Submitted();
        bid.SubmitCounter(Customer, 150m, Proposed, null, Now);
        bid.ClearDomainEvents();
        return bid;
    }

    // 1.12 Contractor SubmitBid -> BidSubmitted
    [Fact]
    public void Given_valid_terms_When_SubmitBid_Then_BidSubmitted()
    {
        var bid = Bid.Submit(TaskId, 2, CustomerId, ProfileId, ContractorId, 200m, Proposed, null, Now).Value;

        var evt = bid.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<BidSubmitted>();
        evt.BidId.ShouldBe(bid.Id);
        evt.BiddingRound.ShouldBe(2);
        evt.Price.ShouldBe(200m);
        bid.Status.ShouldBe(BidStatus.Submitted);
        bid.LastOfferBy.ShouldBe(Contractor);
    }

    [Fact]
    public void Given_bad_terms_or_own_task_When_SubmitBid_Then_validation_errors()
    {
        var result = Bid.Submit(TaskId, 1, CustomerId, ProfileId, CustomerId, 0m, Now, null, Now);

        result.Errors.ShouldContain(DomainErrors.Negotiation.PriceMustBePositive);
        result.Errors.ShouldContain(DomainErrors.Negotiation.ProposedDateMustBeInFuture);
        result.Errors.ShouldContain(DomainErrors.Negotiation.CannotDealWithOwnTask);
    }

    // 1.13 Contractor WithdrawBid -> BidWithdrawn
    [Fact]
    public void Given_open_bid_When_WithdrawBid_Then_BidWithdrawn()
    {
        var bid = CounteredByCustomer();

        bid.Withdraw(Now).IsError.ShouldBeFalse();

        bid.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<BidWithdrawn>();
        bid.Status.ShouldBe(BidStatus.Withdrawn);
    }

    // 1.14 SubmitCounterBid -> CounterBidSubmitted
    [Fact]
    public void Given_submitted_bid_When_customer_SubmitCounterBid_Then_CounterBidSubmitted()
    {
        var bid = Submitted();

        bid.SubmitCounter(Customer, 150m, Proposed, null, Now).IsError.ShouldBeFalse();

        var evt = bid.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<CounterBidSubmitted>();
        evt.By.ShouldBe(Customer);
        evt.Price.ShouldBe(150m);
        bid.Status.ShouldBe(BidStatus.Countered);
    }

    [Fact]
    public void Given_contractor_sent_last_When_contractor_counters_with_higher_price_Then_MustImprovePrice()
    {
        var bid = Submitted(200m);

        bid.SubmitCounter(Contractor, 200m, Proposed, null, Now).FirstError.ShouldBe(DomainErrors.Negotiation.MustImprovePrice);
        bid.SubmitCounter(Contractor, 190m, Proposed, null, Now).IsError.ShouldBeFalse();
    }

    [Fact]
    public void Given_customer_sent_last_When_customer_counters_with_lower_price_Then_MustImprovePrice()
    {
        var bid = CounteredByCustomer(); // customer 150

        bid.SubmitCounter(Customer, 140m, Proposed, null, Now).FirstError.ShouldBe(DomainErrors.Negotiation.MustImprovePrice);
        bid.SubmitCounter(Customer, 160m, Proposed, null, Now).IsError.ShouldBeFalse();
    }

    // 1.15 AcceptCounterBid -> CounterBidAccepted
    [Fact]
    public void Given_customer_counter_When_contractor_AcceptCounterBid_Then_CounterBidAccepted_with_counter_terms()
    {
        var bid = CounteredByCustomer();

        bid.AcceptCounter(Contractor, Now).IsError.ShouldBeFalse();

        var evt = bid.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<CounterBidAccepted>();
        evt.Price.ShouldBe(150m);
        evt.BiddingRound.ShouldBe(1);
        bid.Status.ShouldBe(BidStatus.Accepted);
    }

    [Fact]
    public void Given_customer_counter_When_customer_accepts_own_counter_Then_NotYourTurn()
    {
        CounteredByCustomer().AcceptCounter(Customer, Now).FirstError.ShouldBe(DomainErrors.Negotiation.NotYourTurn);
    }

    // 1.16 RejectCounterBid -> CounterBidRejected
    [Fact]
    public void Given_customer_counter_When_contractor_RejectCounterBid_Then_CounterBidRejected()
    {
        var bid = CounteredByCustomer();

        bid.RejectCounter(Contractor, Now).IsError.ShouldBeFalse();

        bid.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<CounterBidRejected>().By.ShouldBe(Contractor);
        bid.Status.ShouldBe(BidStatus.Countered);
        bid.AcceptCounter(Contractor, Now).FirstError.ShouldBe(DomainErrors.Negotiation.NoOpenCounter);
    }

    // 1.17 EndBidNegotiation -> BidNegotiationEnded
    [Fact]
    public void Given_open_bid_When_EndBidNegotiation_Then_BidNegotiationEnded()
    {
        var bid = CounteredByCustomer();

        bid.EndNegotiation(Customer, Now).IsError.ShouldBeFalse();

        bid.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<BidNegotiationEnded>();
        bid.Status.ShouldBe(BidStatus.NegotiationEnded);
    }

    // 1.18 Customer AcceptBid -> BidAccepted
    [Fact]
    public void Given_submitted_bid_When_AcceptBid_Then_BidAccepted_with_terms()
    {
        var bid = Submitted(200m);

        bid.Accept(Now).IsError.ShouldBeFalse();

        var evt = bid.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<BidAccepted>();
        evt.Price.ShouldBe(200m);
        evt.ProposedDateUtc.ShouldBe(Proposed);
        evt.ContractorProfileId.ShouldBe(ProfileId);
        bid.Status.ShouldBe(BidStatus.Accepted);
    }

    [Fact]
    public void Given_countered_bid_When_AcceptBid_Then_AlreadyCountered()
    {
        CounteredByCustomer().Accept(Now).FirstError.ShouldBe(DomainErrors.Negotiation.AlreadyCountered);
    }

    // 1.19 System RejectOtherBids -> BidRejected
    [Fact]
    public void Given_open_bid_When_RejectOtherBids_Then_BidRejected()
    {
        var bid = CounteredByCustomer();

        bid.Reject(Now).IsError.ShouldBeFalse();

        bid.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<BidRejected>();
        bid.Status.ShouldBe(BidStatus.Rejected);
    }

    [Fact]
    public void Given_closed_bid_When_RejectOtherBids_Then_nothing_happens()
    {
        var bid = Submitted();
        bid.Accept(Now);
        bid.ClearDomainEvents();

        bid.Reject(Now).IsError.ShouldBeFalse();

        bid.DomainEvents.ShouldBeEmpty();
        bid.Status.ShouldBe(BidStatus.Accepted);
    }

    // Rule: no action is allowed in a terminal state.
    public static TheoryData<string> TerminalStates => ["Accepted", "Withdrawn", "Rejected", "NegotiationEnded"];

    [Theory]
    [MemberData(nameof(TerminalStates))]
    public void Given_terminal_bid_When_any_action_Then_Closed(string state)
    {
        var bid = Submitted();
        _ = state switch
        {
            "Accepted" => bid.Accept(Now),
            "Withdrawn" => bid.Withdraw(Now),
            "Rejected" => bid.Reject(Now),
            _ => bid.EndNegotiation(Contractor, Now),
        };
        bid.ClearDomainEvents();

        bid.Accept(Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        bid.Withdraw(Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        bid.SubmitCounter(Customer, 500m, Proposed, null, Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        bid.AcceptCounter(Customer, Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        bid.RejectCounter(Customer, Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        bid.EndNegotiation(Customer, Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        bid.DomainEvents.ShouldBeEmpty();
    }

    // D-059: optional note on the bid and on counter bids.
    [Fact]
    public void Given_notes_When_bidding_and_countering_Then_each_round_keeps_its_note()
    {
        var bid = Bid.Submit(TaskId, 1, CustomerId, ProfileId, ContractorId, 200m, Proposed, "Can start early", Now).Value;
        bid.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<BidSubmitted>().Note.ShouldBe("Can start early");
        bid.ClearDomainEvents();

        bid.SubmitCounter(Customer, 150m, Proposed, "Budget is tight", Now.AddHours(1));

        bid.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<CounterBidSubmitted>().Note.ShouldBe("Budget is tight");
        bid.Rounds.Select(r => r.Note).ShouldBe(["Can start early", "Budget is tight"]);
        bid.CreatedAtUtc.ShouldBe(Now);
        bid.UpdatedAtUtc.ShouldBe(Now.AddHours(1));
        Bid.Submit(TaskId, 1, CustomerId, ProfileId, ContractorId, 200m, Proposed, new string('x', 501), Now)
            .FirstError.ShouldBe(DomainErrors.Negotiation.NoteTooLong);
    }
}

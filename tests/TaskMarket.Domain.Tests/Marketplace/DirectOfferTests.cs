using TaskMarket.Domain.Common;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Domain.Tests.Marketplace;

/// <summary>Rows 1.2 to 1.9 and the DirectOffer rules of spec section 9.</summary>
public class DirectOfferTests
{
    private static readonly DateTime Now = TaskItemTests.Now;
    private static readonly DateTime Proposed = Now.AddDays(7);
    private static readonly TimeSpan Timeout = TimeSpan.FromHours(24);
    private static readonly Guid TaskId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly Guid ProfileId = Guid.NewGuid();
    private static readonly Guid ContractorId = Guid.NewGuid();

    private const NegotiationSide Customer = NegotiationSide.Customer;
    private const NegotiationSide Contractor = NegotiationSide.Contractor;

    private static DirectOffer Sent(decimal price = 100m)
    {
        var offer = DirectOffer.Send(TaskId, CustomerId, ProfileId, ContractorId, price, Proposed, null, Now).Value;
        offer.ClearDomainEvents();
        return offer;
    }

    /// <summary>Customer offered 100, contractor countered 150.</summary>
    private static DirectOffer CounteredByContractor()
    {
        var offer = Sent();
        offer.SubmitCounter(Contractor, 150m, Proposed, null, Now);
        offer.ClearDomainEvents();
        return offer;
    }

    // 1.2 Customer SendDirectOffer -> DirectOfferSent
    [Fact]
    public void Given_valid_terms_When_SendDirectOffer_Then_DirectOfferSent()
    {
        var offer = DirectOffer.Send(TaskId, CustomerId, ProfileId, ContractorId, 120m, Proposed, null, Now).Value;

        var evt = offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DirectOfferSent>();
        evt.DirectOfferId.ShouldBe(offer.Id);
        evt.Price.ShouldBe(120m);
        evt.ProposedDateUtc.ShouldBe(Proposed);
        evt.ContractorProfileId.ShouldBe(ProfileId);
        offer.Status.ShouldBe(DirectOfferStatus.Sent);
        offer.LastOfferBy.ShouldBe(Customer);
    }

    // Rule: price > 0, proposed date in the future.
    [Fact]
    public void Given_bad_terms_When_SendDirectOffer_Then_validation_errors()
    {
        var result = DirectOffer.Send(TaskId, CustomerId, ProfileId, ContractorId, 0m, Now, null, Now);

        result.Errors.ShouldContain(DomainErrors.Negotiation.PriceMustBePositive);
        result.Errors.ShouldContain(DomainErrors.Negotiation.ProposedDateMustBeInFuture);
    }

    // D-038: no self-dealing.
    [Fact]
    public void Given_contractor_is_the_customer_When_SendDirectOffer_Then_CannotDealWithOwnTask()
    {
        DirectOffer.Send(TaskId, CustomerId, ProfileId, CustomerId, 100m, Proposed, null, Now)
            .FirstError.ShouldBe(DomainErrors.Negotiation.CannotDealWithOwnTask);
    }

    // 1.3 Contractor AcceptDirectOffer -> DirectOfferAccepted
    [Fact]
    public void Given_sent_offer_When_AcceptDirectOffer_Then_DirectOfferAccepted_with_terms()
    {
        var offer = Sent(100m);

        offer.Accept(Now.AddHours(1)).IsError.ShouldBeFalse();

        var evt = offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DirectOfferAccepted>();
        evt.Price.ShouldBe(100m);
        evt.ProposedDateUtc.ShouldBe(Proposed);
        evt.CustomerAccountId.ShouldBe(CustomerId);
        evt.ContractorAccountId.ShouldBe(ContractorId);
        offer.Status.ShouldBe(DirectOfferStatus.Accepted);
    }

    // D-042: after a counter, the original offer can no longer be accepted or declined.
    [Fact]
    public void Given_countered_offer_When_AcceptDirectOffer_or_Decline_Then_AlreadyCountered()
    {
        var offer = CounteredByContractor();

        offer.Accept(Now).FirstError.ShouldBe(DomainErrors.Negotiation.AlreadyCountered);
        offer.Decline(Now).FirstError.ShouldBe(DomainErrors.Negotiation.AlreadyCountered);
    }

    // 1.4 Contractor DeclineDirectOffer -> DirectOfferDeclined
    [Fact]
    public void Given_sent_offer_When_DeclineDirectOffer_Then_DirectOfferDeclined()
    {
        var offer = Sent();

        offer.Decline(Now).IsError.ShouldBeFalse();

        offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DirectOfferDeclined>().TaskId.ShouldBe(TaskId);
        offer.Status.ShouldBe(DirectOfferStatus.Declined);
    }

    // 1.5 System ExpireDirectOffer -> DirectOfferExpired
    [Fact]
    public void Given_no_response_within_timeout_When_ExpireDirectOffer_Then_DirectOfferExpired()
    {
        var offer = Sent();

        offer.Expire(Timeout, Now + Timeout).IsError.ShouldBeFalse();

        offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DirectOfferExpired>();
        offer.Status.ShouldBe(DirectOfferStatus.Expired);
    }

    // Timer: state moved on -> do nothing.
    [Fact]
    public void Given_contractor_responded_or_timeout_not_reached_When_ExpireDirectOffer_Then_nothing_happens()
    {
        var early = Sent();
        early.Expire(Timeout, Now.AddHours(23)).IsError.ShouldBeFalse();
        early.DomainEvents.ShouldBeEmpty();

        var responded = CounteredByContractor();
        responded.Expire(Timeout, Now.AddDays(2)).IsError.ShouldBeFalse();
        responded.DomainEvents.ShouldBeEmpty();
        responded.Status.ShouldBe(DirectOfferStatus.Countered);

        var accepted = Sent();
        accepted.Accept(Now);
        accepted.ClearDomainEvents();
        accepted.Expire(Timeout, Now.AddDays(2)).IsError.ShouldBeFalse();
        accepted.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_only_the_customer_improved_the_offer_When_ExpireDirectOffer_Then_it_still_expires()
    {
        var offer = Sent(100m);
        offer.SubmitCounter(Customer, 110m, Proposed, null, Now.AddHours(1));
        offer.ClearDomainEvents();

        offer.Expire(Timeout, Now + Timeout);

        offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DirectOfferExpired>();
    }

    // 1.6 SubmitCounterOffer -> CounterOfferSubmitted (alternating sides: any positive price)
    [Fact]
    public void Given_sent_offer_When_contractor_SubmitCounterOffer_with_any_price_Then_CounterOfferSubmitted()
    {
        var offer = Sent(100m);

        offer.SubmitCounter(Contractor, 300m, Proposed.AddDays(1), null, Now).IsError.ShouldBeFalse();

        var evt = offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<CounterOfferSubmitted>();
        evt.By.ShouldBe(Contractor);
        evt.Price.ShouldBe(300m);
        offer.Status.ShouldBe(DirectOfferStatus.Countered);
        offer.Price.ShouldBe(300m);
        offer.ProposedDateUtc.ShouldBe(Proposed.AddDays(1));
        offer.Rounds.Count.ShouldBe(2);
    }

    // Rule: the side that sent the last offer may send another only if it improves the price for the other side.
    [Theory]
    [InlineData(NegotiationSide.Contractor, 149, true)] // contractor must lower
    [InlineData(NegotiationSide.Contractor, 150, false)]
    [InlineData(NegotiationSide.Contractor, 151, false)]
    public void Given_contractor_sent_last_When_contractor_counters_again_Then_only_a_lower_price_is_allowed(
        NegotiationSide side, int price, bool allowed)
    {
        var offer = CounteredByContractor(); // last: contractor 150

        var result = offer.SubmitCounter(side, price, Proposed, null, Now);

        result.IsError.ShouldBe(!allowed);
        if (!allowed)
        {
            result.FirstError.ShouldBe(DomainErrors.Negotiation.MustImprovePrice);
        }
    }

    [Theory]
    [InlineData(101, true)] // customer must raise
    [InlineData(100, false)]
    [InlineData(99, false)]
    public void Given_customer_sent_last_When_customer_counters_again_Then_only_a_higher_price_is_allowed(int price, bool allowed)
    {
        var offer = Sent(100m);

        offer.SubmitCounter(Customer, price, Proposed, null, Now).IsError.ShouldBe(!allowed);
    }

    [Fact]
    public void Given_bad_terms_When_SubmitCounterOffer_Then_validation_errors()
    {
        var result = Sent().SubmitCounter(Contractor, -5m, Now.AddDays(-1), null, Now);

        result.Errors.ShouldContain(DomainErrors.Negotiation.PriceMustBePositive);
        result.Errors.ShouldContain(DomainErrors.Negotiation.ProposedDateMustBeInFuture);
    }

    // 1.7 AcceptCounterOffer (side that did not send the last offer) -> CounterOfferAccepted
    [Fact]
    public void Given_contractor_counter_When_customer_AcceptCounterOffer_Then_CounterOfferAccepted_with_counter_terms()
    {
        var offer = CounteredByContractor();

        offer.AcceptCounter(Customer, Now).IsError.ShouldBeFalse();

        var evt = offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<CounterOfferAccepted>();
        evt.Price.ShouldBe(150m);
        offer.Status.ShouldBe(DirectOfferStatus.Accepted);
    }

    // Rule: only the side that did NOT send the last offer can accept or reject it.
    [Fact]
    public void Given_contractor_counter_When_contractor_accepts_or_rejects_it_Then_NotYourTurn()
    {
        var offer = CounteredByContractor();

        offer.AcceptCounter(Contractor, Now).FirstError.ShouldBe(DomainErrors.Negotiation.NotYourTurn);
        offer.RejectCounter(Contractor, Now).FirstError.ShouldBe(DomainErrors.Negotiation.NotYourTurn);
    }

    [Fact]
    public void Given_no_counter_When_AcceptCounterOffer_Then_NoOpenCounter()
    {
        Sent().AcceptCounter(Contractor, Now).FirstError.ShouldBe(DomainErrors.Negotiation.NoOpenCounter);
    }

    // 1.8 RejectCounterOffer -> CounterOfferRejected (D-042: negotiation continues)
    [Fact]
    public void Given_contractor_counter_When_customer_RejectCounterOffer_Then_CounterOfferRejected_and_negotiation_continues()
    {
        var offer = CounteredByContractor();

        offer.RejectCounter(Customer, Now).IsError.ShouldBeFalse();

        offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<CounterOfferRejected>().By.ShouldBe(Customer);
        offer.Status.ShouldBe(DirectOfferStatus.Countered);
        offer.AcceptCounter(Customer, Now).FirstError.ShouldBe(DomainErrors.Negotiation.NoOpenCounter);
        offer.SubmitCounter(Customer, 120m, Proposed, null, Now).IsError.ShouldBeFalse();
    }

    [Fact]
    public void Given_rejected_counter_When_its_sender_counters_again_Then_it_must_still_improve()
    {
        var offer = CounteredByContractor();
        offer.RejectCounter(Customer, Now);

        offer.SubmitCounter(Contractor, 160m, Proposed, null, Now).FirstError.ShouldBe(DomainErrors.Negotiation.MustImprovePrice);
        offer.SubmitCounter(Contractor, 140m, Proposed, null, Now).IsError.ShouldBeFalse();
    }

    // 1.9 EndDirectOfferNegotiation -> DirectOfferNegotiationEnded
    [Theory]
    [InlineData(NegotiationSide.Customer)]
    [InlineData(NegotiationSide.Contractor)]
    public void Given_open_offer_When_EndDirectOfferNegotiation_Then_DirectOfferNegotiationEnded(NegotiationSide side)
    {
        var offer = CounteredByContractor();

        offer.EndNegotiation(side, Now).IsError.ShouldBeFalse();

        offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DirectOfferNegotiationEnded>().By.ShouldBe(side);
        offer.Status.ShouldBe(DirectOfferStatus.NegotiationEnded);
    }

    // Rule: no action is allowed in a terminal state.
    public static TheoryData<string> TerminalStates => ["Accepted", "Declined", "Expired", "NegotiationEnded"];

    [Theory]
    [MemberData(nameof(TerminalStates))]
    public void Given_terminal_offer_When_any_action_Then_Closed(string state)
    {
        var offer = Sent();
        _ = state switch
        {
            "Accepted" => offer.Accept(Now),
            "Declined" => offer.Decline(Now),
            "Expired" => offer.Expire(Timeout, Now + Timeout),
            _ => offer.EndNegotiation(Customer, Now),
        };
        offer.ClearDomainEvents();

        offer.Accept(Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        offer.Decline(Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        offer.SubmitCounter(Contractor, 50m, Proposed, null, Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        offer.AcceptCounter(Customer, Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        offer.RejectCounter(Customer, Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        offer.EndNegotiation(Customer, Now).FirstError.ShouldBe(DomainErrors.Negotiation.Closed);
        offer.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void SideOf_identifies_the_parties()
    {
        var offer = Sent();

        offer.SideOf(CustomerId).ShouldBe(Customer);
        offer.SideOf(ContractorId).ShouldBe(Contractor);
        offer.SideOf(Guid.NewGuid()).ShouldBeNull();
    }

    // D-059: optional note on every round, at most 500 characters.
    [Fact]
    public void Given_notes_When_sending_and_countering_Then_each_round_keeps_its_note()
    {
        var offer = DirectOffer.Send(TaskId, CustomerId, ProfileId, ContractorId, 100m, Proposed, " Bring a ladder ", Now).Value;
        offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DirectOfferSent>().Note.ShouldBe("Bring a ladder");
        offer.ClearDomainEvents();

        offer.SubmitCounter(Contractor, 150m, Proposed, "Parts included", Now).IsError.ShouldBeFalse();

        offer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<CounterOfferSubmitted>().Note.ShouldBe("Parts included");
        offer.Rounds.Select(r => r.Note).ShouldBe(["Bring a ladder", "Parts included"]);
        offer.Note.ShouldBe("Parts included");
    }

    [Fact]
    public void Given_note_longer_than_500_When_sending_or_countering_Then_NoteTooLong()
    {
        var tooLong = new string('x', Negotiation.MaxNoteLength + 1);

        DirectOffer.Send(TaskId, CustomerId, ProfileId, ContractorId, 100m, Proposed, tooLong, Now)
            .FirstError.ShouldBe(DomainErrors.Negotiation.NoteTooLong);
        Sent().SubmitCounter(Contractor, 150m, Proposed, tooLong, Now).FirstError.ShouldBe(DomainErrors.Negotiation.NoteTooLong);
        DirectOffer.Send(TaskId, CustomerId, ProfileId, ContractorId, 100m, Proposed, new string('x', 500), Now).IsError.ShouldBeFalse();
    }
}

using Microsoft.Extensions.Options;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Communication.Commands;
using TaskMarket.Application.Communication.Policies;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Execution.Policies;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Finance.Policies;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Application.Marketplace.Policies;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Marketplace;
using RecordingSender = TaskMarket.Api.IntegrationTests.Policies.PolicyTests.RecordingSender;

namespace TaskMarket.Api.IntegrationTests.Policies;

/// <summary>Policies P3 to P11: the right command is sent (or scheduled) for the right event (spec section 16).</summary>
public class MarketplacePolicyTests
{
    private static readonly DateTime Now = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Proposed = Now.AddDays(7);
    private static readonly Guid TaskId = Guid.NewGuid();
    private static readonly Guid OfferId = Guid.NewGuid();
    private static readonly Guid BidId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly Guid ProfileId = Guid.NewGuid();
    private static readonly Guid ContractorId = Guid.NewGuid();

    private static readonly IOptions<MarketplaceOptions> Options =
        Microsoft.Extensions.Options.Options.Create(new MarketplaceOptions { OfferResponseTimeout = TimeSpan.FromHours(24) });

    private static DirectOfferSent OfferSent => new(OfferId, TaskId, CustomerId, ProfileId, ContractorId, 100m, Proposed, null)
    {
        OccurredOnUtc = Now,
    };

    [Fact]
    public async Task P3_DirectOfferSent_and_BidSubmitted_send_OpenChatChannel()
    {
        var sender = new RecordingSender();
        var policy = new OpenChatChannelPolicy(sender);

        await policy.Handle(OfferSent, CancellationToken.None);
        await policy.Handle(new BidSubmitted(BidId, TaskId, 1, CustomerId, ProfileId, ContractorId, 90m, Proposed, "note"), CancellationToken.None);

        var expected = new OpenChatChannel(TaskId, CustomerId, ProfileId, ContractorId);
        sender.Sent.ShouldBe([expected, expected]);
    }

    [Fact]
    public async Task P4_DirectOfferSent_schedules_ExpireDirectOffer_after_OfferResponseTimeout()
    {
        var scheduler = new FakeJobScheduler();

        await new ExpireDirectOfferPolicy(scheduler, Options).Handle(OfferSent, CancellationToken.None);

        var job = scheduler.Scheduled.ShouldHaveSingleItem();
        job.Command.ShouldBe(new ExpireDirectOffer(OfferId));
        job.RunAtUtc.ShouldBe(Now.AddHours(24));
    }

    [Fact]
    public async Task P5_TaskPublished_sends_MatchContractors()
    {
        var sender = new RecordingSender();

        await new MatchContractorsPolicy(sender).Handle(Published(round: 2), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new MatchContractors(TaskId, 2));
    }

    [Fact]
    public async Task P6_TaskPublished_schedules_CloseBidding_at_the_end_of_the_window()
    {
        var scheduler = new FakeJobScheduler();

        await new CloseBiddingPolicy(scheduler).Handle(Published(round: 3), CancellationToken.None);

        var job = scheduler.Scheduled.ShouldHaveSingleItem();
        job.Command.ShouldBe(new CloseBidding(TaskId, 3));
        job.RunAtUtc.ShouldBe(Now.AddDays(3));
    }

    [Fact]
    public async Task P7_every_agreement_event_sends_HireContractor_with_the_agreed_terms()
    {
        var sender = new RecordingSender();
        var policy = new HireContractorPolicy(sender);

        await policy.Handle(new DirectOfferAccepted(OfferId, TaskId, CustomerId, ProfileId, ContractorId, 100m, Proposed), CancellationToken.None);
        await policy.Handle(new CounterOfferAccepted(OfferId, TaskId, CustomerId, ProfileId, ContractorId, 110m, Proposed), CancellationToken.None);
        await policy.Handle(new BidAccepted(BidId, TaskId, 1, CustomerId, ProfileId, ContractorId, 120m, Proposed), CancellationToken.None);
        await policy.Handle(new CounterBidAccepted(BidId, TaskId, 1, CustomerId, ProfileId, ContractorId, 130m, Proposed), CancellationToken.None);

        sender.Sent.ShouldBe(
        [
            new HireContractor(TaskId, CustomerId, ProfileId, ContractorId, 100m, Proposed, HireSource.DirectOffer, OfferId),
            new HireContractor(TaskId, CustomerId, ProfileId, ContractorId, 110m, Proposed, HireSource.DirectOffer, OfferId),
            new HireContractor(TaskId, CustomerId, ProfileId, ContractorId, 120m, Proposed, HireSource.Bid, BidId),
            new HireContractor(TaskId, CustomerId, ProfileId, ContractorId, 130m, Proposed, HireSource.Bid, BidId),
        ]);
    }

    [Fact]
    public async Task P8_BidAccepted_and_CounterBidAccepted_send_RejectOtherBids_and_CloseBidding()
    {
        var sender = new RecordingSender();
        var policy = new RejectOtherBidsPolicy(sender);

        await policy.Handle(new BidAccepted(BidId, TaskId, 2, CustomerId, ProfileId, ContractorId, 120m, Proposed), CancellationToken.None);
        await policy.Handle(new CounterBidAccepted(BidId, TaskId, 2, CustomerId, ProfileId, ContractorId, 130m, Proposed), CancellationToken.None);

        object[] pair = [new RejectOtherBids(TaskId, BidId), new CloseBidding(TaskId, 2)];
        sender.Sent.ShouldBe([.. pair, .. pair]);
    }

    [Fact]
    public async Task P9_offer_declined_expired_or_ended_sends_ReturnTaskToDraft_for_that_offer()
    {
        var sender = new RecordingSender();
        var policy = new ReturnTaskToDraftPolicy(sender);

        await policy.Handle(new DirectOfferDeclined(OfferId, TaskId), CancellationToken.None);
        await policy.Handle(new DirectOfferExpired(OfferId, TaskId), CancellationToken.None);
        await policy.Handle(new DirectOfferNegotiationEnded(OfferId, TaskId, NegotiationSide.Customer), CancellationToken.None);

        var expected = new ReturnTaskToDraft(TaskId, OfferId, null);
        sender.Sent.ShouldBe([expected, expected, expected]);
    }

    [Fact]
    public async Task P9_BiddingClosed_sends_ReturnTaskToDraft_only_if_nobody_was_hired()
    {
        var sender = new RecordingSender();
        var policy = new ReturnTaskToDraftPolicy(sender);

        await policy.Handle(new BiddingClosed(TaskId, 4, AcceptedBidId: BidId), CancellationToken.None);
        sender.Sent.ShouldBeEmpty();

        await policy.Handle(new BiddingClosed(TaskId, 4, AcceptedBidId: null), CancellationToken.None);
        sender.Sent.ShouldHaveSingleItem().ShouldBe(new ReturnTaskToDraft(TaskId, null, 4));
    }

    [Fact]
    public async Task P9_HireCancelled_sends_ReturnTaskToDraft_for_that_contract()
    {
        var sender = new RecordingSender();
        var contractId = Guid.NewGuid();

        await new ReturnTaskToDraftPolicy(sender).Handle(
            new HireCancelled(contractId, TaskId, CustomerId, ProfileId, ContractorId), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new ReturnTaskToDraft(TaskId, null, null, contractId));
    }

    [Fact]
    public async Task P10_ContractorHired_schedules_CancelHire_at_the_payment_deadline()
    {
        var scheduler = new FakeJobScheduler();
        var contractId = Guid.NewGuid();
        var paymentDue = Now.AddHours(24);
        var hired = new ContractorHired(contractId, TaskId, CustomerId, ProfileId, ContractorId, 100m, Proposed, paymentDue)
        {
            OccurredOnUtc = Now,
        };

        await new CancelHirePolicy(scheduler).Handle(hired, CancellationToken.None);

        var job = scheduler.Scheduled.ShouldHaveSingleItem();
        job.Command.ShouldBe(new CancelHire(contractId));
        job.RunAtUtc.ShouldBe(paymentDue);
    }

    [Fact]
    public async Task P11_PaymentMethodAuthorized_sends_CaptureEscrowFunds_for_that_attempt()
    {
        var sender = new RecordingSender();
        var paymentId = Guid.NewGuid();
        var contractId = Guid.NewGuid();

        await new CaptureEscrowFundsPolicy(sender).Handle(
            new PaymentMethodAuthorized(paymentId, contractId, CustomerId, 100m, 2), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new CaptureEscrowFunds(paymentId, contractId, 2));
    }

    [Fact]
    public async Task P11_throws_when_the_capture_command_fails_so_the_outbox_retries()
    {
        var sender = new RecordingSender { Response = DomainErrors.EscrowPayment.NotFound };

        await Should.ThrowAsync<PolicyCommandFailedException>(() => new CaptureEscrowFundsPolicy(sender).Handle(
            new PaymentMethodAuthorized(Guid.NewGuid(), Guid.NewGuid(), CustomerId, 100m, 1), CancellationToken.None));
    }

    // D-079 (owner review): the only way a contract becomes Funded.
    [Fact]
    public async Task EscrowFunded_sends_MarkContractFunded_for_that_contract_and_escrow()
    {
        var sender = new RecordingSender();
        var paymentId = Guid.NewGuid();
        var contractId = Guid.NewGuid();
        var policy = new MarkContractFundedPolicy(sender);
        var funded = new EscrowFunded(paymentId, contractId, CustomerId, 100m);

        await policy.Handle(funded, CancellationToken.None);
        await policy.Handle(funded, CancellationToken.None); // running twice only sends the same no-op command again

        sender.Sent.ShouldBe([new MarkContractFunded(contractId, paymentId), new MarkContractFunded(contractId, paymentId)]);
    }

    [Fact]
    public async Task MarkContractFundedPolicy_throws_when_the_command_fails_so_the_outbox_retries()
    {
        var sender = new RecordingSender { Response = DomainErrors.JobContract.NotFound };

        await Should.ThrowAsync<PolicyCommandFailedException>(() => new MarkContractFundedPolicy(sender).Handle(
            new EscrowFunded(Guid.NewGuid(), Guid.NewGuid(), CustomerId, 100m), CancellationToken.None));
    }

    // D-083 (owner review): release the hold of a cancelled hire.
    [Fact]
    public async Task HireCancelled_sends_VoidAuthorization_for_that_contract()
    {
        var sender = new RecordingSender();
        var contractId = Guid.NewGuid();

        await new VoidAuthorizationPolicy(sender).Handle(
            new HireCancelled(contractId, TaskId, CustomerId, ProfileId, ContractorId), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new VoidAuthorization(contractId));
    }

    // D-086: a capture confirmed as failed after the hire was cancelled must release the hold too.
    [Fact]
    public async Task EscrowFundingFailed_sends_VoidAuthorization_for_that_contract()
    {
        var sender = new RecordingSender();
        var contractId = Guid.NewGuid();

        await new VoidAuthorizationPolicy(sender).Handle(
            new EscrowFundingFailed(Guid.NewGuid(), contractId, CustomerId, 1, "declined"), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new VoidAuthorization(contractId));
    }

    // D-086: the hire is checked again when a payment waits for confirmation or definitely fails.
    [Fact]
    public async Task EscrowAwaitingConfirmation_and_EscrowFundingFailed_send_CancelHire_for_that_contract()
    {
        var sender = new RecordingSender();
        var contractId = Guid.NewGuid();
        var policy = new RecheckHireAfterPaymentChangePolicy(sender);

        await policy.Handle(new EscrowAwaitingConfirmation(Guid.NewGuid(), contractId, CustomerId, 1), CancellationToken.None);
        await policy.Handle(new EscrowFundingFailed(Guid.NewGuid(), contractId, CustomerId, 1, "declined"), CancellationToken.None);

        sender.Sent.ShouldBe([new CancelHire(contractId), new CancelHire(contractId)]);
    }

    // D-094: only a failure found later by the background check needs the hire checked again.
    [Fact]
    public async Task PaymentAuthorizationFailed_sends_CancelHire_only_when_confirmed_later()
    {
        var sender = new RecordingSender();
        var contractId = Guid.NewGuid();
        var policy = new RecheckHireAfterPaymentChangePolicy(sender);

        await policy.Handle(new PaymentAuthorizationFailed(Guid.NewGuid(), contractId, CustomerId, 1, "declined"), CancellationToken.None);
        sender.Sent.ShouldBeEmpty();

        await policy.Handle(new PaymentAuthorizationFailed(Guid.NewGuid(), contractId, CustomerId, 1, "fake_not_found", ConfirmedLater: true),
            CancellationToken.None);
        sender.Sent.ShouldHaveSingleItem().ShouldBe(new CancelHire(contractId));
    }

    [Fact]
    public async Task RecheckHireAfterPaymentChangePolicy_throws_when_the_command_fails_so_the_outbox_retries()
    {
        var sender = new RecordingSender { Response = DomainErrors.JobContract.NotFound };

        await Should.ThrowAsync<PolicyCommandFailedException>(() => new RecheckHireAfterPaymentChangePolicy(sender).Handle(
            new EscrowAwaitingConfirmation(Guid.NewGuid(), Guid.NewGuid(), CustomerId, 1), CancellationToken.None));
    }

    [Fact]
    public async Task VoidAuthorizationPolicy_throws_when_the_command_fails_so_the_outbox_retries()
    {
        var sender = new RecordingSender { Response = DomainErrors.JobContract.NotFound };

        await Should.ThrowAsync<PolicyCommandFailedException>(() => new VoidAuthorizationPolicy(sender).Handle(
            new HireCancelled(Guid.NewGuid(), TaskId, CustomerId, ProfileId, ContractorId), CancellationToken.None));
    }

    private static TaskPublished Published(int round) =>
        new(TaskId, CustomerId, 1, "Springfield", round, Now.AddDays(3)) { OccurredOnUtc = Now };
}

using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Application.Execution.Policies;

/// <summary>
/// P7: When both sides agree, hire the contractor and create the contract.
/// DirectOfferAccepted, CounterOfferAccepted, BidAccepted, CounterBidAccepted -> HireContractor.
/// </summary>
public sealed class HireContractorPolicy(ISender sender)
    : IDomainEventHandler<DirectOfferAccepted>,
      IDomainEventHandler<CounterOfferAccepted>,
      IDomainEventHandler<BidAccepted>,
      IDomainEventHandler<CounterBidAccepted>
{
    public Task Handle(DirectOfferAccepted e, CancellationToken cancellationToken) =>
        Hire(new HireContractor(e.TaskId, e.CustomerAccountId, e.ContractorProfileId, e.ContractorAccountId, e.Price,
            e.ProposedDateUtc, HireSource.DirectOffer, e.DirectOfferId), cancellationToken);

    public Task Handle(CounterOfferAccepted e, CancellationToken cancellationToken) =>
        Hire(new HireContractor(e.TaskId, e.CustomerAccountId, e.ContractorProfileId, e.ContractorAccountId, e.Price,
            e.ProposedDateUtc, HireSource.DirectOffer, e.DirectOfferId), cancellationToken);

    public Task Handle(BidAccepted e, CancellationToken cancellationToken) =>
        Hire(new HireContractor(e.TaskId, e.CustomerAccountId, e.ContractorProfileId, e.ContractorAccountId, e.Price,
            e.ProposedDateUtc, HireSource.Bid, e.BidId), cancellationToken);

    public Task Handle(CounterBidAccepted e, CancellationToken cancellationToken) =>
        Hire(new HireContractor(e.TaskId, e.CustomerAccountId, e.ContractorProfileId, e.ContractorAccountId, e.Price,
            e.ProposedDateUtc, HireSource.Bid, e.BidId), cancellationToken);

    private async Task Hire(HireContractor command, CancellationToken cancellationToken)
    {
        var result = await sender.Send(command, cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(HireContractorPolicy));
    }
}

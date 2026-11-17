using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Communication.Commands;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Application.Communication.Policies;

/// <summary>
/// P3: When a direct offer is sent or a bid is submitted, open a chat between the two parties.
/// DirectOfferSent, BidSubmitted -> OpenChatChannel.
/// </summary>
public sealed class OpenChatChannelPolicy(ISender sender)
    : IDomainEventHandler<DirectOfferSent>, IDomainEventHandler<BidSubmitted>
{
    public Task Handle(DirectOfferSent domainEvent, CancellationToken cancellationToken) =>
        Open(domainEvent.TaskId, domainEvent.CustomerAccountId, domainEvent.ContractorProfileId,
            domainEvent.ContractorAccountId, cancellationToken);

    public Task Handle(BidSubmitted domainEvent, CancellationToken cancellationToken) =>
        Open(domainEvent.TaskId, domainEvent.CustomerAccountId, domainEvent.ContractorProfileId,
            domainEvent.ContractorAccountId, cancellationToken);

    private async Task Open(
        Guid taskId, Guid customerAccountId, Guid contractorProfileId, Guid contractorAccountId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new OpenChatChannel(taskId, customerAccountId, contractorProfileId, contractorAccountId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(OpenChatChannelPolicy));
    }
}

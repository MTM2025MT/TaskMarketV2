using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Finance.Policies;

/// <summary>P15: when the contractor does not show up, give the customer a discount credit. ContractorNoShow -> IssueDiscountCredit.</summary>
public sealed class IssueDiscountCreditPolicy(ISender sender) : IDomainEventHandler<ContractorNoShow>
{
    public async Task Handle(ContractorNoShow domainEvent, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new IssueDiscountCredit(domainEvent.CustomerAccountId, domainEvent.JobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(IssueDiscountCreditPolicy));
    }
}

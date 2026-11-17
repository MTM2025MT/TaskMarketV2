using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Identity.Commands;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Application.Identity.Policies;

/// <summary>P1: When an account is registered, send the verification token. AccountRegistered -> SendVerificationToken.</summary>
public sealed class SendVerificationTokenPolicy(ISender sender) : IDomainEventHandler<AccountRegistered>
{
    public async Task Handle(AccountRegistered domainEvent, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new SendVerificationToken(domainEvent.UserAccountId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(SendVerificationTokenPolicy));
    }
}

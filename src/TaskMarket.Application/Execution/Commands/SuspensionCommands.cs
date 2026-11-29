using ErrorOr;
using FluentValidation;
using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Execution.Commands;

/// <summary>
/// System CancelContractsForSuspension (D-125, owner answer; not in spec section 7), sent on ContractorSuspended and on every
/// ContractMarkedFunded. While the contractor is suspended, each of his Funded contracts whose ScheduledDate is later than the
/// suspension time + SuspensionKeepWindow is cancelled (full refund, no fee, no penalty, task back to Draft). Started work and
/// jobs inside the keep window stay. A StartWork at the same moment is ordered by the contract's rowversion (item Q).
/// </summary>
public sealed record CancelContractsForSuspension(Guid ContractorProfileId) : ICommand<ErrorOr<Success>>;

/// <summary>
/// Admin cancels a contract of a suspended contractor by hand (D-125), with the same full refund. Any contract after funding and
/// before approval that is not in a rejection or dispute.
/// </summary>
public sealed record AdminCancelContract(Guid AdminAccountId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class AdminCancelContractValidator : AbstractValidator<AdminCancelContract>
{
    public AdminCancelContractValidator()
    {
        RuleFor(x => x.AdminAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
    }
}

public sealed class CancelContractsForSuspensionHandler(
    IContractorProfileRepository profiles,
    IJobContractRepository contracts,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options) : ICommandHandler<CancelContractsForSuspension, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(CancelContractsForSuspension command, CancellationToken cancellationToken)
    {
        var profile = await profiles.GetByIdAsync(command.ContractorProfileId, cancellationToken);
        if (profile is not { IsSuspended: true, SuspendedAtUtc: { } suspendedAt })
        {
            return Result.Success; // not suspended (any more)
        }

        var keepUntil = suspendedAt + options.Value.SuspensionKeepWindow;
        var now = clock.UtcNow;
        var cancelled = 0;
        foreach (var contract in await contracts.GetFundedOfContractorAsync(profile.Id, cancellationToken))
        {
            if (contract.ScheduledDateUtc > keepUntil && !contract.CancelForSuspension(null, now).IsError)
            {
                cancelled++;
            }
        }

        if (cancelled > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return Result.Success;
    }
}

public sealed class AdminCancelContractHandler(
    IJobContractRepository contracts,
    IContractorProfileRepository profiles,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<AdminCancelContract, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(AdminCancelContract command, CancellationToken cancellationToken)
    {
        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        var profile = await profiles.GetByIdAsync(contract.ContractorProfileId, cancellationToken);
        if (profile is not { IsSuspended: true })
        {
            return DomainErrors.JobContract.ContractorNotSuspended;
        }

        var result = contract.CancelForSuspension(command.AdminAccountId, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

using ErrorOr;
using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>
/// 2.9 System PenalizeContractor (sent by P14) -> ContractorWarned / ContractorFined / ContractorSuspended. Carries its cause
/// (D-041): it reads the contract, and penalizes only a withdrawal, a no-show or a dispute lost by the contractor. One penalty per
/// contract (owner rule 6, D-123): checked on the profile and by a unique index; two penalties of one contractor at the same moment
/// are ordered by the profile's rowversion, so the count stays right (item O).
/// </summary>
public sealed record PenalizeContractor(Guid ContractorProfileId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

/// <summary>Admin LiftContractorSuspension -> ContractorSuspensionLifted (D-125; not in spec section 7).</summary>
public sealed record LiftContractorSuspension(Guid AdminAccountId, Guid ContractorProfileId) : ICommand<ErrorOr<Success>>;

public sealed class PenalizeContractorHandler(
    IContractorProfileRepository profiles,
    IJobContractRepository contracts,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options) : ICommandHandler<PenalizeContractor, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(PenalizeContractor command, CancellationToken cancellationToken)
    {
        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        PenaltyReason? reason = contract?.Status switch
        {
            JobContractStatus.CancelledByContractor => PenaltyReason.WithdrewFromTask,
            JobContractStatus.ContractorNoShow => PenaltyReason.NoShow,
            JobContractStatus.DisputeResolved when contract.DisputeOutcome == DisputeOutcome.ForCustomer => PenaltyReason.LostDispute,
            _ => null,
        };
        if (reason is null || contract!.ContractorProfileId != command.ContractorProfileId)
        {
            return Result.Success; // no fault of this contractor on this contract
        }

        var profile = await profiles.GetByIdAsync(command.ContractorProfileId, cancellationToken);
        if (profile is null)
        {
            return DomainErrors.ContractorProfile.NotFound;
        }

        var ladder = options.Value.PenaltyLadder;
        if (profile.Penalize(contract.Id, reason.Value,
                new PenaltyLadder(ladder.WarningAt, ladder.FineFrom, ladder.FineTo, ladder.SuspensionAt),
                options.Value.ContractorFineAmount, clock.UtcNow))
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return Result.Success;
    }
}

public sealed class LiftContractorSuspensionHandler(IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : ICommandHandler<LiftContractorSuspension, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(LiftContractorSuspension command, CancellationToken cancellationToken)
    {
        var profile = await profiles.GetByIdAsync(command.ContractorProfileId, cancellationToken);
        if (profile is null)
        {
            return DomainErrors.ContractorProfile.NotFound;
        }

        var lifted = profile.LiftSuspension(command.AdminAccountId, clock.UtcNow);
        if (lifted.IsError)
        {
            return lifted.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

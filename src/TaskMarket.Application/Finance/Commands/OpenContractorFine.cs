using ErrorOr;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Finance.Abstractions;

namespace TaskMarket.Application.Finance.Commands;

/// <summary>
/// System OpenContractorFine (sent by the policy on ContractorFined; owner rule 7, D-124; not in spec section 7) ->
/// ContractorFineOpened. One fine per contract: a repeated event adds nothing (also a unique index). An amount of 0 opens nothing.
/// </summary>
public sealed record OpenContractorFine(Guid ContractorProfileId, Guid JobContractId, decimal Amount) : ICommand<ErrorOr<Success>>;

public sealed class OpenContractorFineHandler(IContractorFineRepository fines, IUnitOfWork unitOfWork, IClock clock)
    : ICommandHandler<OpenContractorFine, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(OpenContractorFine command, CancellationToken cancellationToken)
    {
        if (command.Amount <= 0 || await fines.ExistsForContractAsync(command.JobContractId, cancellationToken))
        {
            return Result.Success;
        }

        var opened = Domain.Finance.ContractorFine.Open(command.ContractorProfileId, command.JobContractId, command.Amount, clock.UtcNow);
        if (opened.IsError)
        {
            return opened.Errors;
        }

        fines.Add(opened.Value);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

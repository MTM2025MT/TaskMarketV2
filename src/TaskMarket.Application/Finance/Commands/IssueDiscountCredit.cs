using ErrorOr;
using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Commands;

/// <summary>
/// 2.10 System IssueDiscountCredit (sent by P15 on ContractorNoShow) -> DiscountCreditIssued. Gives the customer
/// NoShowDiscountCreditAmount, once per contract (D-115): it acts only for a contract marked ContractorNoShow (D-041), the
/// wallet keeps one credit per contract, and a unique index catches two runs at the same moment. A configured amount of 0
/// gives no credit.
/// </summary>
public sealed record IssueDiscountCredit(Guid CustomerAccountId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class IssueDiscountCreditHandler(
    IJobContractRepository contracts,
    ICustomerWalletRepository wallets,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options) : ICommandHandler<IssueDiscountCredit, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(IssueDiscountCredit command, CancellationToken cancellationToken)
    {
        var amount = options.Value.NoShowDiscountCreditAmount;
        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        if (amount <= 0 || contract is null || contract.Status != JobContractStatus.ContractorNoShow
            || contract.CustomerAccountId != command.CustomerAccountId)
        {
            return Result.Success;
        }

        var now = clock.UtcNow;
        var wallet = await wallets.GetByCustomerAsync(command.CustomerAccountId, cancellationToken);
        if (wallet is null)
        {
            wallet = CustomerWallet.Open(command.CustomerAccountId, now);
            wallets.Add(wallet);
        }

        var issued = wallet.IssueDiscountCredit(contract.Id, amount, now);
        if (issued.IsError)
        {
            return issued.Errors;
        }

        if (issued.Value)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return Result.Success;
    }
}

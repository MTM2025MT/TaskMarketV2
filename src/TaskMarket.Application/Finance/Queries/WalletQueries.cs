using ErrorOr;
using Mediator;

namespace TaskMarket.Application.Finance.Queries;

public sealed record DiscountCreditDto(Guid JobContractId, decimal Amount, DateTime IssuedAtUtc);

/// <summary>Read model "Discount credit balance" (spec section 11). Spending the credit is not built yet (D-115).</summary>
public sealed record WalletDto(decimal Balance, IReadOnlyList<DiscountCreditDto> Credits);

public interface IWalletReadService
{
    /// <summary>The customer's wallet; a customer without one has a balance of 0 and no credits.</summary>
    Task<WalletDto> GetAsync(Guid customerAccountId, CancellationToken cancellationToken);
}

public sealed record GetMyWallet(Guid CustomerAccountId) : IQuery<ErrorOr<WalletDto>>;

public sealed class GetMyWalletHandler(IWalletReadService readService) : IQueryHandler<GetMyWallet, ErrorOr<WalletDto>>
{
    public async ValueTask<ErrorOr<WalletDto>> Handle(GetMyWallet query, CancellationToken cancellationToken) =>
        await readService.GetAsync(query.CustomerAccountId, cancellationToken);
}

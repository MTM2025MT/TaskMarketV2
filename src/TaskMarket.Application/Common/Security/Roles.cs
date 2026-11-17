namespace TaskMarket.Application.Common.Security;

public static class Roles
{
    public const string Customer = "Customer";
    public const string Contractor = "Contractor";
    public const string Admin = "Admin";

    public static readonly IReadOnlyList<string> All = [Customer, Contractor, Admin];
}

public static class AppClaims
{
    /// <summary>The UserAccount (domain) id.</summary>
    public const string AccountId = "account_id";

    /// <summary>"true" when the account may use the API; "false" for suspended contractors or inactive accounts.</summary>
    public const string AccountValid = "account_valid";
}

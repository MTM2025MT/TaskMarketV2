using FluentValidation;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>Input rules shared by RegisterAccount and UpdateMyAccount.</summary>
internal static class AccountRules
{
    public static IRuleBuilderOptions<T, string> ValidPersonName<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().MaximumLength(100);

    public static IRuleBuilderOptions<T, string> ValidPhoneNumber<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().MaximumLength(30).Matches(@"^\+?[0-9 ()\-]{5,30}$")
            .WithMessage("Phone number may contain digits, spaces, parentheses, dashes and a leading +.");
}

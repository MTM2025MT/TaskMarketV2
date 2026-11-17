using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Identity.Commands;

// Login, refresh and logout are technical (Identity + JWT), not rows of the event model.

public sealed record Login(string Email, string Password) : ICommand<ErrorOr<AuthTokens>>;

public sealed class LoginValidator : AbstractValidator<Login>
{
    public LoginValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.Password).NotEmpty();
    }
}

public sealed class LoginHandler(IIdentityService identityService, IAuthTokenService tokens)
    : ICommandHandler<Login, ErrorOr<AuthTokens>>
{
    public async ValueTask<ErrorOr<AuthTokens>> Handle(Login command, CancellationToken cancellationToken)
    {
        var user = await identityService.CheckCredentialsAsync(command.Email.Trim().ToLowerInvariant(), command.Password);
        if (user.IsError)
        {
            return user.Errors;
        }

        if (!user.Value.EmailConfirmed)
        {
            return DomainErrors.UserAccount.NotConfirmed;
        }

        return await tokens.IssueAsync(user.Value.IdentityUserId, cancellationToken);
    }
}

public sealed record RefreshAccessToken(string RefreshToken) : ICommand<ErrorOr<AuthTokens>>;

public sealed class RefreshAccessTokenHandler(IAuthTokenService tokens)
    : ICommandHandler<RefreshAccessToken, ErrorOr<AuthTokens>>
{
    public async ValueTask<ErrorOr<AuthTokens>> Handle(RefreshAccessToken command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.RefreshToken))
        {
            return Error.Unauthorized("Auth.RefreshTokenMissing", "Refresh token is missing.");
        }

        return await tokens.RefreshAsync(command.RefreshToken, cancellationToken);
    }
}

public sealed record Logout(string? RefreshToken) : ICommand<ErrorOr<Success>>;

public sealed class LogoutHandler(IAuthTokenService tokens) : ICommandHandler<Logout, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(Logout command, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(command.RefreshToken))
        {
            await tokens.RevokeAsync(command.RefreshToken, cancellationToken);
        }

        return Result.Success;
    }
}

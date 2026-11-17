using ErrorOr;

namespace TaskMarket.Application.Common.Abstractions;

public sealed record AuthTokens(
    string AccessToken,
    DateTime AccessTokenExpiresAtUtc,
    string RefreshToken,
    DateTime RefreshTokenExpiresAtUtc);

/// <summary>JWT access token (15 min) + rotating refresh token (stored hashed).</summary>
public interface IAuthTokenService
{
    Task<AuthTokens> IssueAsync(int identityUserId, CancellationToken cancellationToken);

    /// <summary>Rotates the refresh token: the old one is revoked and a new pair is issued.</summary>
    Task<ErrorOr<AuthTokens>> RefreshAsync(string refreshToken, CancellationToken cancellationToken);

    Task RevokeAsync(string refreshToken, CancellationToken cancellationToken);
}

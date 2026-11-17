using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Security;
using TaskMarket.Infrastructure.Persistence;

namespace TaskMarket.Infrastructure.Identity;

/// <summary>
/// Issues the JWT access token and the rotating refresh token. Token times use the real system time
/// (TimeProvider) because the JWT bearer middleware validates lifetimes against it.
/// </summary>
internal sealed class AuthTokenService(
    AppDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    IOptions<JwtOptions> jwtOptions,
    TimeProvider timeProvider) : IAuthTokenService
{
    private static readonly Error InvalidRefreshToken =
        Error.Unauthorized("Auth.InvalidRefreshToken", "The refresh token is invalid or expired.");

    public async Task<AuthTokens> IssueAsync(int identityUserId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var refreshToken = CreateRefreshTokenValue();
        var refreshExpiresAt = now.AddDays(jwtOptions.Value.RefreshTokenDays);

        dbContext.RefreshTokens.Add(new RefreshToken(identityUserId, Hash(refreshToken), now, refreshExpiresAt));
        await dbContext.SaveChangesAsync(cancellationToken);

        var (accessToken, accessExpiresAt) = await CreateAccessTokenAsync(identityUserId, now, cancellationToken);
        return new AuthTokens(accessToken, accessExpiresAt, refreshToken, refreshExpiresAt);
    }

    public async Task<ErrorOr<AuthTokens>> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var stored = await dbContext.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == Hash(refreshToken), cancellationToken);
        if (stored is null)
        {
            return InvalidRefreshToken;
        }

        if (stored.RevokedAtUtc is not null)
        {
            // Reuse of a rotated token: revoke every active token of this user.
            var active = await dbContext.RefreshTokens
                .Where(t => t.UserId == stored.UserId && t.RevokedAtUtc == null)
                .ToListAsync(cancellationToken);
            active.ForEach(t => t.Revoke(now));
            await dbContext.SaveChangesAsync(cancellationToken);
            return InvalidRefreshToken;
        }

        if (!stored.IsActive(now))
        {
            return InvalidRefreshToken;
        }

        var newRefreshToken = CreateRefreshTokenValue();
        var newHash = Hash(newRefreshToken);
        var refreshExpiresAt = now.AddDays(jwtOptions.Value.RefreshTokenDays);
        stored.Revoke(now, newHash);
        dbContext.RefreshTokens.Add(new RefreshToken(stored.UserId, newHash, now, refreshExpiresAt));
        await dbContext.SaveChangesAsync(cancellationToken);

        var (accessToken, accessExpiresAt) = await CreateAccessTokenAsync(stored.UserId, now, cancellationToken);
        return new AuthTokens(accessToken, accessExpiresAt, newRefreshToken, refreshExpiresAt);
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var stored = await dbContext.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == Hash(refreshToken), cancellationToken);
        if (stored is not null)
        {
            stored.Revoke(timeProvider.GetUtcNow().UtcDateTime);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<(string Token, DateTime ExpiresAtUtc)> CreateAccessTokenAsync(
        int identityUserId, DateTime now, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(identityUserId.ToString())
            ?? throw new InvalidOperationException($"Identity user {identityUserId} not found.");
        var roles = await userManager.GetRolesAsync(user);

        var account = await dbContext.UserAccounts.AsNoTracking()
            .Where(a => a.IdentityUserId == identityUserId)
            .Select(a => new { a.Id, a.IsConfirmed })
            .FirstOrDefaultAsync(cancellationToken);
        var contractorSuspended = account is not null && await dbContext.ContractorProfiles.AsNoTracking()
            .AnyAsync(p => p.UserAccountId == account.Id && p.IsSuspended, cancellationToken);

        // A suspended contractor or an inactive (unconfirmed / missing) account gets account_valid = false.
        var accountValid = account is { IsConfirmed: true } && !contractorSuspended;

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(AppClaims.AccountValid, accountValid ? "true" : "false"),
        };
        if (account is not null)
        {
            claims.Add(new Claim(AppClaims.AccountId, account.Id.ToString()));
        }

        claims.AddRange(roles.Select(r => new Claim("role", r)));

        var options = jwtOptions.Value;
        var expiresAt = now.AddMinutes(options.AccessTokenMinutes);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            Audience = options.Audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now,
            NotBefore = now,
            Expires = expiresAt,
            SigningCredentials = new SigningCredentials(CreateSigningKey(options), SecurityAlgorithms.HmacSha256),
        };

        return (new JsonWebTokenHandler().CreateToken(descriptor), expiresAt);
    }

    internal static SymmetricSecurityKey CreateSigningKey(JwtOptions options) =>
        new(Encoding.UTF8.GetBytes(options.SigningKey));

    private static string CreateRefreshTokenValue() =>
        Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64));

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

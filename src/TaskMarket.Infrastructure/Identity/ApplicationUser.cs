using Microsoft.AspNetCore.Identity;

namespace TaskMarket.Infrastructure.Identity;

/// <summary>Identity user (int key). Handles password and login only; domain state lives in UserAccount.</summary>
public sealed class ApplicationUser : IdentityUser<int>
{
}

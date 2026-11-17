using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Security;
using TaskMarket.Domain.Identity;
using TaskMarket.Infrastructure.Identity;

namespace TaskMarket.Infrastructure.Persistence;

/// <summary>
/// Applies migrations (when enabled), creates the roles and seeds the Admin account from configuration
/// "Seed:Admin:Email" / "Seed:Admin:Password" (user-secrets or environment variables, never appsettings).
/// In Development, optionally seeds demo data (D-047). Service categories are seeded by the migration.
/// </summary>
public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        var configuration = provider.GetRequiredService<IConfiguration>();
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseInitializer));
        var dbContext = provider.GetRequiredService<AppDbContext>();

        if (configuration.GetValue("Database:MigrateOnStartup", false))
        {
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        var roleManager = provider.GetRequiredService<RoleManager<IdentityRole<int>>>();
        foreach (var role in Roles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole<int>(role));
            }
        }

        // D-047: Development-only demo data.
        if (configuration.GetValue("Seed:DemoData:Enabled", false)
            && provider.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            await DemoDataSeeder.SeedAsync(provider, cancellationToken);
        }

        var adminEmail = configuration["Seed:Admin:Email"]?.Trim().ToLowerInvariant();
        var adminPassword = configuration["Seed:Admin:Password"];
        if (string.IsNullOrWhiteSpace(adminEmail) || string.IsNullOrWhiteSpace(adminPassword))
        {
            logger.LogInformation("Seed:Admin not configured; no Admin account seeded.");
            return;
        }

        var userManager = provider.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = await userManager.FindByEmailAsync(adminEmail);
        if (admin is null)
        {
            admin = new ApplicationUser { UserName = adminEmail, Email = adminEmail, EmailConfirmed = true };
            var created = await userManager.CreateAsync(admin, adminPassword);
            if (!created.Succeeded)
            {
                throw new InvalidOperationException(
                    "Could not seed Admin: " + string.Join(", ", created.Errors.Select(e => e.Description)));
            }
        }

        if (!await userManager.IsInRoleAsync(admin, Roles.Admin))
        {
            await userManager.AddToRoleAsync(admin, Roles.Admin);
        }

        if (!await dbContext.UserAccounts.AnyAsync(a => a.IdentityUserId == admin.Id, cancellationToken))
        {
            var clock = provider.GetRequiredService<IClock>();
            dbContext.UserAccounts.Add(UserAccount.CreatePreconfirmed(admin.Id, adminEmail, "TaskMarket", "Admin", null, clock.UtcNow));
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }
}

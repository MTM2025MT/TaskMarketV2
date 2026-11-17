using Bogus;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Common.Security;
using TaskMarket.Domain.Identity;
using TaskMarket.Domain.Marketplace;
using TaskMarket.Infrastructure.Identity;
using TaskMarket.Infrastructure.Persistence.ReferenceData;

namespace TaskMarket.Infrastructure.Persistence;

/// <summary>
/// Development demo data with Bogus (D-047), enabled by "Seed:DemoData:Enabled". The demo password comes from
/// "Seed:DemoData:Password" (user-secrets), never from appsettings. Runs once: skipped if demo accounts exist.
/// Accounts and contractor profiles are created without events (like the Admin seed, D-017); published tasks keep
/// their events so matching (P5) and the bidding timer (P6) run as usual.
/// </summary>
internal static class DemoDataSeeder
{
    public const string EmailDomain = "demo.taskmarket.local";
    private static readonly string[] Cities = ["Springfield", "Shelbyville", "Capital City"];

    public static async Task SeedAsync(IServiceProvider provider, CancellationToken cancellationToken)
    {
        var configuration = provider.GetRequiredService<IConfiguration>();
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoDataSeeder));
        var password = configuration["Seed:DemoData:Password"];
        if (string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning("Seed:DemoData:Enabled is true but Seed:DemoData:Password is not set; demo data skipped.");
            return;
        }

        var dbContext = provider.GetRequiredService<AppDbContext>();
        if (await dbContext.UserAccounts.AnyAsync(a => a.Email.EndsWith("@" + EmailDomain), cancellationToken))
        {
            return;
        }

        var userManager = provider.GetRequiredService<UserManager<ApplicationUser>>();
        var clock = provider.GetRequiredService<IClock>();
        var options = provider.GetRequiredService<IOptions<MarketplaceOptions>>().Value;
        var now = clock.UtcNow;
        var faker = new Faker { Random = new Randomizer(2026) };
        var categoryIds = ServiceCategory.Seed.Select(c => c.Id).ToArray();

        var customers = new List<UserAccount>();
        for (var i = 1; i <= 5; i++)
        {
            customers.Add(await CreateAccountAsync(
                userManager, dbContext, faker, $"customer{i}@{EmailDomain}", password, [Roles.Customer], now));
        }

        for (var i = 1; i <= 8; i++)
        {
            var account = await CreateAccountAsync(
                userManager, dbContext, faker, $"contractor{i}@{EmailDomain}", password, [Roles.Customer, Roles.Contractor], now);
            var skills = faker.PickRandom(categoryIds, faker.Random.Int(1, 3)).ToList();
            var profile = ContractorProfile.Submit(account.Id, faker.Name.FullName(), faker.Phone.PhoneNumber("+1 555 ####"),
                faker.Lorem.Sentence(12), Cities[i % Cities.Length], skills,
                [$"https://docs.example/demo/id-{i}.pdf"], now).Value;
            profile.VerifyIdentity(now);
            profile.Activate(now);
            profile.ClearDomainEvents();
            dbContext.ContractorProfiles.Add(profile);
        }

        foreach (var customer in customers)
        {
            for (var t = 0; t < 3; t++)
            {
                var details = new TaskDetails(
                    faker.Commerce.ProductName() + " job",
                    faker.Lorem.Paragraph(),
                    faker.PickRandom(categoryIds),
                    faker.PickRandom(Cities),
                    faker.Address.StreetAddress(),
                    faker.Address.BuildingNumber(),
                    faker.Random.Bool() ? faker.Address.SecondaryAddress() : null,
                    now.AddDays(faker.Random.Int(5, 30)).Date.AddHours(9),
                    faker.Random.Bool() ? Math.Round(faker.Random.Decimal(50, 800), 2) : null,
                    [$"https://picsum.photos/seed/{faker.Random.AlphaNumeric(8)}/640/480"]);
                var task = TaskItem.CreateDraft(customer.Id, details, now).Value;
                if (t == 0)
                {
                    task.Publish(options.BiddingWindow, now);
                }

                dbContext.Tasks.Add(task);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Demo data seeded: 5 customers, 8 contractors (customerN@ / contractorN@{Domain}).", EmailDomain);
    }

    private static async Task<UserAccount> CreateAccountAsync(
        UserManager<ApplicationUser> userManager,
        AppDbContext dbContext,
        Faker faker,
        string email,
        string password,
        string[] roles,
        DateTime now)
    {
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        var created = await userManager.CreateAsync(user, password);
        if (!created.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not seed {email}: " + string.Join(", ", created.Errors.Select(e => e.Description)));
        }

        await userManager.AddToRolesAsync(user, roles);
        var account = UserAccount.CreatePreconfirmed(
            user.Id, email, faker.Name.FirstName(), faker.Name.LastName(), faker.Phone.PhoneNumber("+1 555 ####"), now);
        dbContext.UserAccounts.Add(account);
        return account;
    }
}

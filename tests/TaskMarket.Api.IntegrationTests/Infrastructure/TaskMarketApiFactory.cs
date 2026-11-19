using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ErrorOr;
using Mediator;
using TaskMarket.Api.Controllers;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Infrastructure.Jobs;
using TaskMarket.Infrastructure.Payments;
using TaskMarket.Infrastructure.Persistence;

namespace TaskMarket.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the real API against a LocalDB test database (dropped and migrated per run). Hangfire is off:
/// tests drive the OutboxProcessor directly and capture emails with a fake sender.
/// </summary>
public sealed class TaskMarketApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminEmail = "admin@taskmarket.test";
    public const string DefaultPassword = "Passw0rd!";

    /// <summary>Generated per test run, so no credential-like literal lives in the repository.</summary>
    public static readonly string AdminPassword = $"Adm1n-{Guid.NewGuid():N}!";

    /// <summary>Generated per test run (>= 32 bytes, as JwtOptions requires).</summary>
    private static readonly string JwtSigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

    /// <summary>
    /// LocalDB by default. CI sets TASKMARKET_TEST_CONNECTION to the SQL Server 2022 service container.
    /// </summary>
    private static readonly string ConnectionString =
        Environment.GetEnvironmentVariable("TASKMARKET_TEST_CONNECTION") is { Length: > 0 } fromEnvironment
            ? fromEnvironment
            : "Server=(localdb)\\MSSQLLocalDB;Database=TaskMarket_IntegrationTests;Trusted_Connection=True;TrustServerCertificate=True";

    public FakeClock Clock { get; } = new();
    public FakeEmailSender Emails { get; } = new();
    public FakeJobScheduler Jobs { get; } = new();

    /// <summary>What the real FakePaymentGateway answers; tests change this and put it back.</summary>
    public TestOptionsMonitor<FakePaymentGatewayOptions> PaymentOptions { get; } = new(new FakePaymentGatewayOptions());

    public FakePaymentGateway PaymentGateway => Services.GetRequiredService<FakePaymentGateway>();

    /// <summary>The IPaymentGateway the app uses: the fake, with a test override for void failures.</summary>
    public TestPaymentGateway TestGateway => Services.GetRequiredService<TestPaymentGateway>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Hangfire:Enabled", "false");
        builder.UseSetting("Jwt:SigningKey", JwtSigningKey);
        builder.UseSetting("Seed:Admin:Email", AdminEmail);
        builder.UseSetting("Seed:Admin:Password", AdminPassword);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);
            services.RemoveAll<IJobScheduler>();
            services.AddSingleton<IJobScheduler>(Jobs);
            services.RemoveAll<IOptionsMonitor<FakePaymentGatewayOptions>>();
            services.AddSingleton<IOptionsMonitor<FakePaymentGatewayOptions>>(PaymentOptions);
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<TestPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(sp => sp.GetRequiredService<TestPaymentGateway>());
        });
    }

    public async Task InitializeAsync()
    {
        await using var db = CreateStandaloneDbContext();
        await db.Database.EnsureDeletedAsync();

        // Building the host runs migrations and seeding.
        _ = Server;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await using var db = CreateStandaloneDbContext();
        await db.Database.EnsureDeletedAsync();
    }

    public HttpClient CreateHttpsClient(bool handleCookies = true) =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = handleCookies,
            AllowAutoRedirect = false,
        });

    /// <summary>Runs the outbox processor until nothing is pending (what the Hangfire job does every few seconds).</summary>
    public async Task<int> DrainOutboxAsync()
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessAllAsync(CancellationToken.None);
    }

    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public async Task<T> WithScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    /// <summary>Registers, receives the verification email via P1, and confirms. Returns the account id.</summary>
    public async Task<Guid> RegisterAndConfirmAsync(HttpClient client, string email, string password = DefaultPassword)
    {
        var register = await client.PostAsJsonAsync("/api/auth/register", TaskMarketApiFactory.Registration(email, password));
        register.EnsureSuccessStatusCode();
        await DrainOutboxAsync();

        var (accountId, token) = Emails.LastVerificationLink(email);
        var confirm = await client.PostAsJsonAsync("/api/auth/confirm-email", new ConfirmEmailRequest(accountId, token));
        confirm.EnsureSuccessStatusCode();
        return accountId;
    }

    public async Task<string> LoginAsync(HttpClient client, string email, string password = DefaultPassword)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<AccessTokenResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.AccessToken);
        return body.AccessToken;
    }

    public static string NewEmail(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.test";

    /// <summary>Verification documents for test contractor profiles (D-054).</summary>
    public static readonly string[] TestDocuments = ["https://docs.example/test-id.pdf"];

    /// <summary>A registration with the required names and phone (D-052, D-053).</summary>
    public static RegisterRequest Registration(string email, string password) =>
        new(email, password, "Test", "Customer", "+1 555 0100");

    /// <summary>A city no other test uses, so matching only sees this test's contractors.</summary>
    public static string NewCity() => $"City-{Guid.NewGuid():N}"[..20];

    /// <summary>
    /// Sends every scheduled System command whose time has come (by <see cref="Clock"/>), as the Hangfire
    /// ScheduledCommandJob would. Commands not yet due stay scheduled. Returns the results.
    /// </summary>
    public async Task<IReadOnlyList<(object Command, ErrorOr<Success> Result)>> RunDueJobsAsync()
    {
        var pending = new List<(object Command, DateTime RunAtUtc)>();
        while (Jobs.Scheduled.TryDequeue(out var job))
        {
            pending.Add(job);
        }

        var results = new List<(object, ErrorOr<Success>)>();
        foreach (var job in pending)
        {
            if (job.RunAtUtc > Clock.UtcNow)
            {
                Jobs.Scheduled.Enqueue(job);
                continue;
            }

            using var scope = Services.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send((ICommand<ErrorOr<Success>>)job.Command);
            results.Add((job.Command, result));
        }

        return results;
    }

    /// <summary>A confirmed, logged-in account (every account has the Customer role).</summary>
    public async Task<(HttpClient Client, Guid AccountId)> CreateCustomerAsync(string prefix = "customer")
    {
        var client = CreateHttpsClient();
        var email = NewEmail(prefix);
        var accountId = await RegisterAndConfirmAsync(client, email);
        await LoginAsync(client, email);
        return (client, accountId);
    }

    /// <summary>
    /// A contractor taken through 0.5 -> 0.6 -> P2/0.8, logged in again so the token has the Contractor role.
    /// </summary>
    public async Task<(HttpClient Client, Guid AccountId, Guid ProfileId)> CreateActiveContractorAsync(
        string city, int[] categoryIds, string prefix = "contractor")
    {
        var client = CreateHttpsClient();
        var email = NewEmail(prefix);
        var accountId = await RegisterAndConfirmAsync(client, email);
        await LoginAsync(client, email);

        var submit = await client.PostAsJsonAsync("/api/contractor-profiles",
            new SubmitContractorProfileRequest(prefix, "+1 555 0100", null, city, categoryIds, TaskMarketApiFactory.TestDocuments));
        submit.EnsureSuccessStatusCode();
        var profileId = (await submit.Content.ReadFromJsonAsync<SubmitContractorProfileResponse>())!.ContractorProfileId;

        var admin = CreateHttpsClient();
        await LoginAsync(admin, AdminEmail, AdminPassword);
        (await admin.PostAsync($"/api/admin/contractor-profiles/{profileId}/verify", null)).EnsureSuccessStatusCode();
        await DrainOutboxAsync();

        await LoginAsync(client, email); // new token with the Contractor role
        return (client, accountId, profileId);
    }

    private static AppDbContext CreateStandaloneDbContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).Options);
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<TaskMarketApiFactory>
{
    public const string Name = "Api";
}

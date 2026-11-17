using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaskMarket.Api.Controllers;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Infrastructure.Jobs;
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
        var register = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, password));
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

    private static AppDbContext CreateStandaloneDbContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).Options);
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<TaskMarketApiFactory>
{
    public const string Name = "Api";
}

using Hangfire;
using Hangfire.SqlServer;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Communication.Abstractions;
using TaskMarket.Application.Communication.Queries;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Execution.Queries;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Application.Finance.Queries;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Application.Identity.Queries;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Application.Marketplace.Queries;
using TaskMarket.Infrastructure.Email;
using TaskMarket.Infrastructure.Identity;
using TaskMarket.Infrastructure.Jobs;
using TaskMarket.Infrastructure.Payments;
using TaskMarket.Infrastructure.Persistence;
using TaskMarket.Infrastructure.Persistence.Outbox;
using TaskMarket.Infrastructure.Persistence.ReadServices;
using TaskMarket.Infrastructure.Persistence.Repositories;

namespace TaskMarket.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");
        }

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, SystemClock>();

        AddPersistence(services, connectionString);
        AddIdentityAndJwt(services, configuration);
        AddEmail(services, configuration);
        AddPayments(services, configuration);
        AddJobs(services, configuration, connectionString);

        return services;
    }

    private static void AddPayments(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<FakePaymentGatewayOptions>()
            .Bind(configuration.GetSection(FakePaymentGatewayOptions.SectionName))
            .Validate(o => o.IsValid(), "Payments:Fake outcomes must be Succeed, Decline or Unavailable.")
            .ValidateOnStart();

        // A singleton, because it remembers the result of each idempotency key.
        services.AddSingleton<FakePaymentGateway>();
        services.AddSingleton<IPaymentGateway>(sp => sp.GetRequiredService<FakePaymentGateway>());
    }

    private static void AddPersistence(IServiceCollection services, string connectionString)
    {
        services.AddSingleton<DomainEventsToOutboxInterceptor>();
        services.AddDbContext<AppDbContext>((sp, options) => options
            .UseSqlServer(connectionString)
            .AddInterceptors(sp.GetRequiredService<DomainEventsToOutboxInterceptor>()));

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IUserAccountRepository, UserAccountRepository>();
        services.AddScoped<IContractorProfileRepository, ContractorProfileRepository>();
        services.AddScoped<IContractorProfileReadService, ContractorProfileReadService>();
        services.AddScoped<IAccountReadService, AccountReadService>();

        services.AddScoped<ITaskRepository, TaskRepository>();
        services.AddScoped<IDirectOfferRepository, DirectOfferRepository>();
        services.AddScoped<IBidRepository, BidRepository>();
        services.AddScoped<IJobContractRepository, JobContractRepository>();
        services.AddScoped<IJobContractReadService, JobContractReadService>();
        services.AddScoped<IEscrowPaymentRepository, EscrowPaymentRepository>();
        services.AddScoped<IPayoutRepository, PayoutRepository>();
        services.AddScoped<IPaymentAuditLog, PaymentAuditLog>();
        services.AddScoped<IAdminPaymentReadService, AdminPaymentReadService>();
        services.AddScoped<ICustomerWalletRepository, CustomerWalletRepository>();
        services.AddScoped<IWalletReadService, WalletReadService>();
        services.AddScoped<IContractorFineRepository, ContractorFineRepository>();
        services.AddScoped<IDisputeTicketRepository, DisputeTicketRepository>();
        services.AddScoped<IDisputeReadService, DisputeReadService>();
        services.AddScoped<IReviewRepository, ReviewRepository>();
        services.AddScoped<IEscrowReconciliationReader, EscrowReconciliationReader>();
        services.AddScoped<IChatChannelRepository, ChatChannelRepository>();
        services.AddScoped<IServiceCategoryLookup, ServiceCategoryLookup>();
        services.AddScoped<IContractorMatcher, ContractorMatcher>();
        services.AddScoped<IMarketplaceReadService, MarketplaceReadService>();
        services.AddScoped<IChatReadService, ChatReadService>();
    }

    private static void AddIdentityAndJwt(IServiceCollection services, IConfiguration configuration)
    {
        services.AddDataProtection();
        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.SignIn.RequireConfirmedEmail = true;
                options.Password.RequiredLength = 8;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<IdentityRole<int>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();

        // Identity's email confirmation token lives exactly as long as the domain's verification token.
        services.AddOptions<DataProtectionTokenProviderOptions>()
            .Configure<IOptions<AccountOptions>>((o, account) => o.TokenLifespan = account.Value.EmailConfirmationTokenLifetime);

        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(o => o.IsValid(),
                "Jwt configuration is invalid. Jwt:SigningKey (>= 32 bytes) must come from user-secrets or the Jwt__SigningKey environment variable.")
            .ValidateOnStart();

        services.AddScoped<IIdentityService, IdentityService>();
        services.AddScoped<IAuthTokenService, AuthTokenService>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        // Issuer, audience and key are read from the same JwtOptions used to generate tokens.
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((options, jwt) =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Value.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwt.Value.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = AuthTokenService.CreateSigningKey(jwt.Value),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = "sub",
                    RoleClaimType = "role",
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        if (context.Principal?.FindFirst(AppClaims.AccountValid)?.Value != "true")
                        {
                            context.Fail("The account is not valid (inactive or suspended).");
                        }

                        return Task.CompletedTask;
                    },
                };
            });
    }

    private static void AddEmail(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<EmailOptions>(configuration.GetSection(EmailOptions.SectionName));
        services.AddScoped<IEmailSender, MailKitEmailSender>();
        services.AddScoped<INotificationService, EmailNotificationService>();
    }

    private static void AddJobs(IServiceCollection services, IConfiguration configuration, string connectionString)
    {
        services.Configure<OutboxOptions>(configuration.GetSection(OutboxOptions.SectionName));
        services.AddScoped<OutboxProcessor>();
        services.AddScoped<OutboxProcessorJob>();
        services.AddScoped<ScheduledCommandJob>();
        services.AddScoped<PaymentReconciliationJob>();
        services.AddScoped<PaymentConfirmationJob>();

        if (!configuration.GetValue("Hangfire:Enabled", true))
        {
            return; // tests replace IJobScheduler and drive the OutboxProcessor directly
        }

        services.AddHangfire(config => config
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UseSqlServerStorage(connectionString, new SqlServerStorageOptions
            {
                SchemaName = "hangfire",
                PrepareSchemaIfNecessary = true,
            }));
        services.AddHangfireServer(options => options.SchedulePollingInterval = TimeSpan.FromSeconds(5));
        services.AddScoped<IJobScheduler, HangfireJobScheduler>();
    }
}

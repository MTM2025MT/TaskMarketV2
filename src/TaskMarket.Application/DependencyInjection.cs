using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Identity;

namespace TaskMarket.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers validators, options, policies and application services.
    /// The mediator itself is registered by the host (the Mediator source generator runs there).
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);

        services.AddOptions<MarketplaceOptions>()
            .Bind(configuration.GetSection(MarketplaceOptions.SectionName))
            .Validate(o => o.IsValid(), "The 'Marketplace' configuration section is missing or invalid (spec section 10).")
            .ValidateOnStart();

        services.AddOptions<PaymentReconciliationOptions>()
            .Bind(configuration.GetSection(PaymentReconciliationOptions.SectionName))
            .Validate(o => o.IsValid(), "Payments:Reconciliation needs a Cron expression and a positive GracePeriod.")
            .ValidateOnStart();

        services.AddOptions<PaymentConfirmationOptions>()
            .Bind(configuration.GetSection(PaymentConfirmationOptions.SectionName))
            .Validate(o => o.IsValid(), "Payments:Confirmation needs a Cron expression.")
            .ValidateOnStart();

        services.AddOptions<AccountOptions>()
            .Bind(configuration.GetSection(AccountOptions.SectionName))
            .Validate(o => o.EmailConfirmationTokenLifetime > TimeSpan.Zero, "Account:EmailConfirmationTokenLifetime must be positive.")
            .ValidateOnStart();

        services.AddScoped<VerificationTokenIssuer>();
        services.AddScoped<TaskMarket.Application.Finance.Commands.EscrowRefundStep>();

        AddDomainEventHandlers(services);
        return services;
    }

    /// <summary>Every policy (IDomainEventHandler&lt;T&gt;) in this assembly is registered as scoped.</summary>
    private static void AddDomainEventHandlers(IServiceCollection services)
    {
        var handlerTypes = typeof(DependencyInjection).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false });

        foreach (var type in handlerTypes)
        {
            foreach (var contract in type.GetInterfaces()
                         .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDomainEventHandler<>)))
            {
                services.AddScoped(contract, type);
            }
        }
    }
}

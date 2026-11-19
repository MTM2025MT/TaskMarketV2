using Hangfire;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Options;
using TaskMarket.Infrastructure.Jobs;
using TaskMarket.Infrastructure.Payments;
using TaskMarket.Infrastructure.Persistence;

namespace TaskMarket.Infrastructure;

public static class InfrastructureStartup
{
    /// <summary>
    /// Runs after the app is built and before it starts: database migration/seed first, then Hangfire
    /// (so Hangfire's schema is created in an existing database).
    /// </summary>
    public static async Task UseInfrastructureAsync(this WebApplication app)
    {
        app.Services.GetRequiredService<IOptions<FakePaymentGatewayOptions>>().Value
            .EnsureAllowedIn(app.Environment.EnvironmentName);

        await DatabaseInitializer.InitializeAsync(app.Services);

        if (!app.Configuration.GetValue("Hangfire:Enabled", true))
        {
            return;
        }

        var outbox = app.Services.GetRequiredService<IOptions<OutboxOptions>>().Value;
        app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<OutboxProcessorJob>(
            OutboxProcessorJob.RecurringJobId,
            job => job.RunAsync(CancellationToken.None),
            outbox.Cron);

        var reconciliation = app.Services.GetRequiredService<IOptions<PaymentReconciliationOptions>>().Value;
        app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<PaymentReconciliationJob>(
            PaymentReconciliationJob.RecurringJobId,
            job => job.RunAsync(CancellationToken.None),
            reconciliation.Cron); // UTC

        var confirmation = app.Services.GetRequiredService<IOptions<PaymentConfirmationOptions>>().Value;
        app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<PaymentConfirmationJob>(
            PaymentConfirmationJob.RecurringJobId,
            job => job.RunAsync(CancellationToken.None),
            confirmation.Cron); // UTC

        if (app.Environment.IsDevelopment())
        {
            app.UseHangfireDashboard("/hangfire"); // local requests only (default filter)
        }
    }
}

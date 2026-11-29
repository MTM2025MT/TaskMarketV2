using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Domain.Communication;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Identity;
using TaskMarket.Domain.Marketplace;
using TaskMarket.Infrastructure.Identity;
using TaskMarket.Infrastructure.Persistence.Outbox;
using TaskMarket.Infrastructure.Persistence.ReferenceData;

namespace TaskMarket.Infrastructure.Persistence;

/// <summary>The single DbContext for all modules (spec section 4).</summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<int>, int>(options)
{
    public DbSet<UserAccount> UserAccounts => Set<UserAccount>();
    public DbSet<ContractorProfile> ContractorProfiles => Set<ContractorProfile>();
    public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();
    public DbSet<TaskItem> Tasks => Set<TaskItem>();
    public DbSet<DirectOffer> DirectOffers => Set<DirectOffer>();
    public DbSet<Bid> Bids => Set<Bid>();
    public DbSet<ChatChannel> ChatChannels => Set<ChatChannel>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<JobContract> JobContracts => Set<JobContract>();
    public DbSet<EscrowPayment> EscrowPayments => Set<EscrowPayment>();
    public DbSet<Payout> Payouts => Set<Payout>();
    public DbSet<PaymentAuditEntry> PaymentAuditEntries => Set<PaymentAuditEntry>();
    public DbSet<CustomerWallet> CustomerWallets => Set<CustomerWallet>();
    public DbSet<ContractorFine> ContractorFines => Set<ContractorFine>();
    public DbSet<DisputeTicket> DisputeTickets => Set<DisputeTicket>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<OutboxMessageConsumer> OutboxMessageConsumers => Set<OutboxMessageConsumer>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // DeleteBehavior.Restrict for every relationship owned by our own entities (Identity tables keep their defaults).
        foreach (var foreignKey in builder.Model.GetEntityTypes()
                     .Where(e => e.ClrType.Namespace?.StartsWith("TaskMarket", StringComparison.Ordinal) == true)
                     .SelectMany(e => e.GetForeignKeys())
                     .Where(fk => !fk.IsOwnership))
        {
            foreignKey.DeleteBehavior = DeleteBehavior.Restrict;
        }
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Money is decimal(18,2) everywhere.
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
    }
}

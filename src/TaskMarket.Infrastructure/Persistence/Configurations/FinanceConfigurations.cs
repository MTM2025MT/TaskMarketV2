using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Infrastructure.Persistence.Configurations;

internal sealed class EscrowPaymentConfiguration : IEntityTypeConfiguration<EscrowPayment>
{
    private const int GatewayValueLength = 200;

    public void Configure(EntityTypeBuilder<EscrowPayment> builder)
    {
        builder.ToTable("EscrowPayments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.GatewayAuthorizationReference).HasMaxLength(GatewayValueLength);
        builder.Property(x => x.GatewayCaptureReference).HasMaxLength(GatewayValueLength);
        builder.Property(x => x.GatewayVoidReference).HasMaxLength(GatewayValueLength);
        builder.Property(x => x.GatewayRefundReference).HasMaxLength(GatewayValueLength);
        builder.Property(x => x.LastFailureCode).HasMaxLength(GatewayValueLength);
        builder.HasOne<JobContract>().WithMany().HasForeignKey(x => x.JobContractId);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CustomerAccountId);

        // One escrow payment per contract (D-070).
        builder.HasIndex(x => x.JobContractId).IsUnique();
        builder.AddRowVersion();
        builder.Ignore(x => x.DomainEvents);
    }
}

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
        builder.Property(x => x.RefundKind).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.LastFailureCode).HasMaxLength(GatewayValueLength);
        builder.HasOne<JobContract>().WithMany().HasForeignKey(x => x.JobContractId);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CustomerAccountId);

        // One escrow payment per contract (D-070).
        builder.HasIndex(x => x.JobContractId).IsUnique();
        builder.Ignore(x => x.RefundAmountDue);
        builder.Ignore(x => x.ContractorPayoutAmount);
        builder.AddRowVersion();
        builder.Ignore(x => x.DomainEvents);
    }
}

internal sealed class PayoutConfiguration : IEntityTypeConfiguration<Payout>
{
    private const int GatewayValueLength = 200;

    public void Configure(EntityTypeBuilder<Payout> builder)
    {
        builder.ToTable("Payouts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.PlatformFeePercent).HasPrecision(5, 2);
        builder.Property(x => x.GatewayReference).HasMaxLength(GatewayValueLength);
        builder.Property(x => x.LastFailureCode).HasMaxLength(GatewayValueLength);
        builder.HasOne<EscrowPayment>().WithMany().HasForeignKey(x => x.EscrowPaymentId);
        builder.HasOne<JobContract>().WithMany().HasForeignKey(x => x.JobContractId);
        builder.HasOne<ContractorProfile>().WithMany().HasForeignKey(x => x.ContractorProfileId);

        // One payout per escrow payment (D-099): a repeated EscrowReleased can never create a second payout.
        builder.HasIndex(x => x.EscrowPaymentId).IsUnique();
        builder.HasIndex(x => x.JobContractId);
        builder.AddRowVersion();
        builder.Ignore(x => x.DomainEvents);
    }
}

internal sealed class PaymentAuditEntryConfiguration : IEntityTypeConfiguration<PaymentAuditEntry>
{
    public void Configure(EntityTypeBuilder<PaymentAuditEntry> builder)
    {
        // D-110: append-only, no foreign keys, so a row can be written at once outside the operation's own transaction.
        builder.ToTable("PaymentAuditEntries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Operation).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(PaymentAuditEntry.ValueLength).IsRequired();
        builder.Property(x => x.Outcome).HasMaxLength(PaymentAuditEntry.ValueLength).IsRequired();
        builder.Property(x => x.Reference).HasMaxLength(PaymentAuditEntry.ValueLength);
        builder.Property(x => x.FailureCode).HasMaxLength(PaymentAuditEntry.ValueLength);
        builder.Property(x => x.Note).HasMaxLength(PaymentAuditEntry.NoteLength);
        builder.HasIndex(x => new { x.EscrowPaymentId, x.AtUtc });
        builder.HasIndex(x => new { x.PayoutId, x.AtUtc });
    }
}

internal sealed class CustomerWalletConfiguration : IEntityTypeConfiguration<CustomerWallet>
{
    public void Configure(EntityTypeBuilder<CustomerWallet> builder)
    {
        builder.ToTable("CustomerWallets");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CustomerAccountId);
        builder.HasIndex(x => x.CustomerAccountId).IsUnique(); // one wallet per customer
        builder.OwnsMany(x => x.Credits, credits =>
        {
            credits.ToTable("DiscountCredits");
            credits.WithOwner().HasForeignKey(c => c.CustomerWalletId);
            credits.HasKey(c => c.Id);
            credits.Property(c => c.Id).ValueGeneratedNever();
            credits.HasOne<JobContract>().WithMany().HasForeignKey(c => c.JobContractId);

            // D-115, item G: one credit per contract, also for two runs at the same moment.
            credits.HasIndex(c => c.JobContractId).IsUnique();
        });
        builder.Navigation(x => x.Credits).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.AddRowVersion();
        builder.Ignore(x => x.DomainEvents);
    }
}

internal sealed class ContractorFineConfiguration : IEntityTypeConfiguration<ContractorFine>
{
    public void Configure(EntityTypeBuilder<ContractorFine> builder)
    {
        builder.ToTable("ContractorFines");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.HasOne<ContractorProfile>().WithMany().HasForeignKey(x => x.ContractorProfileId);
        builder.HasOne<JobContract>().WithMany().HasForeignKey(x => x.JobContractId);

        // Owner rule 6: one fine per contract, also when ContractorFined is delivered twice.
        builder.HasIndex(x => x.JobContractId).IsUnique();
        builder.HasIndex(x => new { x.ContractorProfileId, x.Status, x.CreatedAtUtc });
        builder.AddRowVersion();
        builder.Ignore(x => x.OpenAmount);
        builder.Ignore(x => x.DomainEvents);
    }
}

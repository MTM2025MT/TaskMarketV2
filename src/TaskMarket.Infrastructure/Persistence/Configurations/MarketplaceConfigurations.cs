using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskMarket.Domain.Identity;
using TaskMarket.Domain.Marketplace;
using TaskMarket.Infrastructure.Persistence.ReferenceData;

namespace TaskMarket.Infrastructure.Persistence.Configurations;

internal static class ConcurrencyToken
{
    /// <summary>Optimistic concurrency (D-043): a shadow rowversion column; a lost race fails with 409.</summary>
    public static void AddRowVersion<T>(this EntityTypeBuilder<T> builder)
        where T : class =>
        builder.Property<byte[]>("RowVersion").IsRowVersion();
}

internal sealed class ServiceCategoryConfiguration : IEntityTypeConfiguration<ServiceCategory>
{
    public void Configure(EntityTypeBuilder<ServiceCategory> builder)
    {
        builder.ToTable("ServiceCategories");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.HasIndex(x => x.Name).IsUnique();
        builder.HasData(ServiceCategory.Seed);
    }
}

internal sealed class TaskItemConfiguration : IEntityTypeConfiguration<TaskItem>
{
    public void Configure(EntityTypeBuilder<TaskItem> builder)
    {
        builder.ToTable("Tasks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(4000);
        builder.Property(x => x.City).HasMaxLength(100);
        builder.Property(x => x.Street).HasMaxLength(200);
        builder.Property(x => x.Building).HasMaxLength(100);
        builder.Property(x => x.AddressDetails).HasMaxLength(500);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.PrimitiveCollection(x => x.PhotoUrls)
            .HasField("_photoUrls")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .IsRequired();
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CustomerAccountId);
        builder.HasOne<ServiceCategory>().WithMany().HasForeignKey(x => x.CategoryId);
        builder.HasIndex(x => new { x.Status, x.CategoryId, x.City });
        builder.HasIndex(x => new { x.CustomerAccountId, x.CreatedAtUtc });
        builder.AddRowVersion();
        builder.Ignore(x => x.DomainEvents);
    }
}

internal sealed class DirectOfferConfiguration : IEntityTypeConfiguration<DirectOffer>
{
    public void Configure(EntityTypeBuilder<DirectOffer> builder)
    {
        builder.ToTable("DirectOffers");
        NegotiationMapping.Configure(builder, "DirectOfferRounds", "DirectOfferId");
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);

        // D-035: at most one open direct offer per task.
        builder.HasIndex(x => x.TaskId).IsUnique().HasFilter("[Status] IN ('Sent', 'Countered')")
            .HasDatabaseName("UX_DirectOffers_OpenPerTask");
        builder.HasIndex(x => new { x.ContractorAccountId, x.CreatedAtUtc });
    }
}

internal sealed class BidConfiguration : IEntityTypeConfiguration<Bid>
{
    public void Configure(EntityTypeBuilder<Bid> builder)
    {
        builder.ToTable("Bids");
        NegotiationMapping.Configure(builder, "BidRounds", "BidId");
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);

        // D-038: one open bid per contractor per task.
        builder.HasIndex(x => new { x.TaskId, x.ContractorProfileId }).IsUnique()
            .HasFilter("[Status] IN ('Submitted', 'Countered')")
            .HasDatabaseName("UX_Bids_OpenPerContractorAndTask");

        // One accepted bid per bidding round.
        builder.HasIndex(x => new { x.TaskId, x.BiddingRound }).IsUnique()
            .HasFilter("[Status] = 'Accepted'")
            .HasDatabaseName("UX_Bids_AcceptedPerRound");
        builder.HasIndex(x => new { x.ContractorAccountId, x.CreatedAtUtc });
    }
}

internal static class NegotiationMapping
{
    public static void Configure<T>(EntityTypeBuilder<T> builder, string roundsTable, string ownerKey)
        where T : Negotiation
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.LastOfferBy).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Note).HasMaxLength(Negotiation.MaxNoteLength);
        builder.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskId);
        builder.HasOne<ContractorProfile>().WithMany().HasForeignKey(x => x.ContractorProfileId);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CustomerAccountId);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ContractorAccountId);

        builder.OwnsMany(x => x.Rounds, rounds =>
        {
            rounds.ToTable(roundsTable);
            rounds.WithOwner().HasForeignKey(ownerKey);
            rounds.Property(r => r.Number).ValueGeneratedNever();
            rounds.HasKey(ownerKey, nameof(NegotiationRound.Number));
            rounds.Property(r => r.Side).HasConversion<string>().HasMaxLength(20);
            rounds.Property(r => r.Note).HasMaxLength(Negotiation.MaxNoteLength);
        });
        builder.Navigation(x => x.Rounds).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.AddRowVersion();
        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.IsClosed);
    }
}

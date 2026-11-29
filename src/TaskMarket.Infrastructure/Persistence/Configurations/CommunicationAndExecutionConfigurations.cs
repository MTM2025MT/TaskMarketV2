using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskMarket.Domain.Communication;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Identity;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Infrastructure.Persistence.Configurations;

internal sealed class ChatChannelConfiguration : IEntityTypeConfiguration<ChatChannel>
{
    public void Configure(EntityTypeBuilder<ChatChannel> builder)
    {
        builder.ToTable("ChatChannels");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskId);
        builder.HasOne<ContractorProfile>().WithMany().HasForeignKey(x => x.ContractorProfileId);

        // One channel per customer-contractor-task (spec section 15).
        builder.HasIndex(x => new { x.TaskId, x.CustomerAccountId, x.ContractorProfileId }).IsUnique();
        builder.HasIndex(x => x.CustomerAccountId);
        builder.HasIndex(x => x.ContractorAccountId);

        builder.HasMany(x => x.Messages).WithOne().HasForeignKey(m => m.ChatChannelId);
        builder.Navigation(x => x.Messages).UsePropertyAccessMode(PropertyAccessMode.Field);

        // No rowversion (D-064): messages are independent rows, so concurrent senders must not conflict.
        builder.Ignore(x => x.DomainEvents);
    }
}

internal sealed class ChatMessageConfiguration : IEntityTypeConfiguration<ChatMessage>
{
    public void Configure(EntityTypeBuilder<ChatMessage> builder)
    {
        builder.ToTable("ChatMessages");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever(); // set by the domain; new messages are inserts
        builder.Property(x => x.Text).HasMaxLength(ChatChannel.MaxMessageLength).IsRequired();
        builder.HasIndex(x => new { x.ChatChannelId, x.SentAtUtc });
    }
}

internal sealed class JobContractConfiguration : IEntityTypeConfiguration<JobContract>
{
    public void Configure(EntityTypeBuilder<JobContract> builder)
    {
        builder.ToTable("JobContracts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.DisputeOutcome).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(x => new { x.ContractorProfileId, x.Status });
        builder.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskId);
        builder.HasOne<ContractorProfile>().WithMany().HasForeignKey(x => x.ContractorProfileId);

        // HireContractor idempotency: one contract per accepted offer or bid.
        builder.HasIndex(x => x.SourceId).IsUnique();
        builder.HasIndex(x => x.TaskId);
        builder.HasIndex(x => new { x.CustomerAccountId, x.CreatedAtUtc });
        builder.HasIndex(x => new { x.ContractorAccountId, x.CreatedAtUtc });
        builder.AddRowVersion();
        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.IsActive);
        builder.Ignore(x => x.IsFundedOrLater);
        builder.Ignore(x => x.IsReleaseDue);
        builder.Ignore(x => x.IsDisputeRuling);
    }
}

internal sealed class ReviewConfiguration : IEntityTypeConfiguration<Review>
{
    public void Configure(EntityTypeBuilder<Review> builder)
    {
        builder.ToTable("Reviews");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Side).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Comment).HasMaxLength(Review.MaxCommentLength);
        builder.HasOne<JobContract>().WithMany().HasForeignKey(x => x.JobContractId);
        builder.HasOne<ContractorProfile>().WithMany().HasForeignKey(x => x.ContractorProfileId);

        // One review per side per contract (D-102): two requests at the same moment -> the second gets 409 (D-043).
        builder.HasIndex(x => new { x.JobContractId, x.Side }).IsUnique();

        // The contractor's rating and review count (D-103).
        builder.HasIndex(x => new { x.ContractorProfileId, x.Side }).IncludeProperties(x => x.Rating);
        builder.Ignore(x => x.DomainEvents);
    }
}

internal sealed class DisputeTicketConfiguration : IEntityTypeConfiguration<DisputeTicket>
{
    public void Configure(EntityTypeBuilder<DisputeTicket> builder)
    {
        builder.ToTable("DisputeTickets");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RaisedBy).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ResolutionNote).HasMaxLength(DisputeTicket.MaxNoteLength);
        builder.HasOne<JobContract>().WithMany().HasForeignKey(x => x.JobContractId);

        // Owner rule 4 (D-121), item L: one dispute per contract ever; a second one at the same moment fails here (409).
        builder.HasIndex(x => x.JobContractId).IsUnique();
        builder.HasIndex(x => new { x.Status, x.CreatedAtUtc });
        builder.OwnsMany(x => x.Evidence, evidence =>
        {
            evidence.ToTable("DisputeEvidence");
            evidence.WithOwner().HasForeignKey(e => e.DisputeTicketId);
            evidence.HasKey(e => e.Id);
            evidence.Property(e => e.Id).ValueGeneratedNever();
            evidence.Property(e => e.Side).HasConversion<string>().HasMaxLength(20);
            evidence.Property(e => e.Text).HasMaxLength(DisputeTicket.MaxTextLength).IsRequired();
            evidence.PrimitiveCollection(e => e.Urls).HasField("_urls").UsePropertyAccessMode(PropertyAccessMode.Field).IsRequired();
        });
        builder.Navigation(x => x.Evidence).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.AddRowVersion();
        builder.Ignore(x => x.DomainEvents);
    }
}

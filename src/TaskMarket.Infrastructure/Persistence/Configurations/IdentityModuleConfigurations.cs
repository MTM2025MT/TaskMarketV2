using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskMarket.Domain.Identity;
using TaskMarket.Infrastructure.Identity;
using TaskMarket.Infrastructure.Persistence.ReferenceData;

namespace TaskMarket.Infrastructure.Persistence.Configurations;

internal sealed class UserAccountConfiguration : IEntityTypeConfiguration<UserAccount>
{
    public void Configure(EntityTypeBuilder<UserAccount> builder)
    {
        builder.ToTable("UserAccounts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Email).HasMaxLength(256).IsRequired();
        builder.Property(x => x.FirstName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.LastName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.PhoneNumber).HasMaxLength(30);
        builder.HasIndex(x => x.Email).IsUnique();
        builder.HasIndex(x => x.IdentityUserId).IsUnique();
        builder.HasOne<ApplicationUser>().WithOne().HasForeignKey<UserAccount>(x => x.IdentityUserId);
        builder.Ignore(x => x.DomainEvents);
    }
}

internal sealed class ContractorProfileConfiguration : IEntityTypeConfiguration<ContractorProfile>
{
    public void Configure(EntityTypeBuilder<ContractorProfile> builder)
    {
        builder.ToTable("ContractorProfiles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.DisplayName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.PhoneNumber).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Bio).HasMaxLength(1000);
        builder.Property(x => x.RejectionReason).HasMaxLength(500);
        builder.Property(x => x.City).HasMaxLength(100).IsRequired();
        builder.OwnsMany(x => x.Skills, skills =>
        {
            skills.ToTable("ContractorSkills");
            skills.WithOwner().HasForeignKey(s => s.ContractorProfileId);
            skills.HasKey(s => new { s.ContractorProfileId, s.CategoryId });
            skills.Property(s => s.CategoryId).ValueGeneratedNever();
            skills.HasOne<ServiceCategory>().WithMany().HasForeignKey(s => s.CategoryId);

            // Matching by category starts from this index (D-063).
            skills.HasIndex(s => new { s.CategoryId, s.ContractorProfileId });
        });
        builder.Navigation(x => x.Skills).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.OwnsMany(x => x.Penalties, penalties =>
        {
            penalties.ToTable("ContractorPenalties");
            penalties.WithOwner().HasForeignKey(p => p.ContractorProfileId);
            penalties.HasKey(p => p.Id);
            penalties.Property(p => p.Id).ValueGeneratedNever();
            penalties.Property(p => p.Level).HasConversion<string>().HasMaxLength(20);
            penalties.Property(p => p.Reason).HasConversion<string>().HasMaxLength(30);

            // Owner rule 6 (D-123), item O: the same contract never creates two penalties.
            penalties.HasIndex(p => p.JobContractId).IsUnique();
        });
        builder.Navigation(x => x.Penalties).UsePropertyAccessMode(PropertyAccessMode.Field);

        // Item O: two penalties of one contractor at the same moment would both count from the same PenaltyCount.
        builder.AddRowVersion();
        builder.Ignore(x => x.CategoryIds);
        builder.PrimitiveCollection(x => x.VerificationDocumentUrls)
            .HasField("_verificationDocumentUrls")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(x => x.UserAccountId).IsUnique();
        builder.HasIndex(x => new { x.Status, x.City });
        builder.HasOne<UserAccount>().WithOne().HasForeignKey<ContractorProfile>(x => x.UserAccountId);
        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.IsAvailableForMatching);
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("RefreshTokens");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
        builder.Property(x => x.ReplacedByTokenHash).HasMaxLength(64);
        builder.HasIndex(x => x.TokenHash).IsUnique();
        builder.HasIndex(x => x.UserId);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId);
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class NameNicknameConfiguration : IEntityTypeConfiguration<NameNickname>
{
    public void Configure(EntityTypeBuilder<NameNickname> builder)
    {
        builder.ToTable("NameNicknames");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.GivenName).HasMaxLength(NameNickname.MaxNameLength).IsRequired();
        builder.Property(x => x.Nickname).HasMaxLength(NameNickname.MaxNameLength).IsRequired();
        builder.Property(x => x.GivenNameKey).HasMaxLength(NameNickname.MaxNameLength).IsRequired();
        builder.Property(x => x.NicknameKey).HasMaxLength(NameNickname.MaxNameLength).IsRequired();
        builder.Property(x => x.IsActive).IsRequired();
        builder.Property(x => x.IsStandard).IsRequired();

        // One row per pair in its matching form, so a repeated load or two admins cannot add it twice.
        builder.HasIndex(x => new { x.JurisdictionId, x.GivenNameKey, x.NicknameKey }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.NicknameKey });
    }
}

internal sealed class NameDuplicateCandidateConfiguration : IEntityTypeConfiguration<NameDuplicateCandidate>
{
    public void Configure(EntityTypeBuilder<NameDuplicateCandidate> builder)
    {
        builder.ToTable("NameDuplicateCandidates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.ClosedReason).HasMaxLength(30).IsRequired(false);
        builder.Property(x => x.Strength).HasConversion<int>().IsRequired();
        builder.Property(x => x.EvidenceCodes).HasMaxLength(NameDuplicateCandidate.EvidenceCodesMaxLength).IsRequired();

        // The names are rows of the shared index; a deleted name closes the pair rather than
        // removing it, so there is no cascade.
        builder.HasOne<Name>().WithMany().HasForeignKey(x => x.FirstNameId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Name>().WithMany().HasForeignKey(x => x.SecondNameId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.JurisdictionId, x.FirstNameId, x.SecondNameId }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.SecondNameId });
        builder.HasIndex(x => new { x.JurisdictionId, x.Status, x.Score });
    }
}

internal sealed class NameDuplicateScanStateConfiguration : IEntityTypeConfiguration<NameDuplicateScanState>
{
    public void Configure(EntityTypeBuilder<NameDuplicateScanState> builder)
    {
        builder.ToTable("NameDuplicateScanStates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasIndex(x => x.JurisdictionId).IsUnique();
    }
}

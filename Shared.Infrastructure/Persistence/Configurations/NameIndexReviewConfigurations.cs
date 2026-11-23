using System.Text.Json;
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

internal sealed class NameProposedUpdateConfiguration : IEntityTypeConfiguration<NameProposedUpdate>
{
    public void Configure(EntityTypeBuilder<NameProposedUpdate> builder)
    {
        builder.ToTable("NameProposedUpdates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Source).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.FieldNames).HasMaxLength(NameProposedUpdate.FieldNamesMaxLength).IsRequired();
        builder.Ignore(x => x.Fields);

        // The values are stored as one JSON document: they are only ever read back whole, to
        // show and copy into the name's edit form. The record type compares by value, so EF
        // sees a change only when the values change (they never do once proposed).
        builder.Property(x => x.Values)
            .HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                s => JsonSerializer.Deserialize<NameProposedValues>(s, (JsonSerializerOptions?)null) ?? new NameProposedValues())
            .IsRequired();

        // A deleted name keeps its proposals, as it keeps its other rows.
        builder.HasOne<Name>().WithMany().HasForeignKey(x => x.NameId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.JurisdictionId, x.NameId, x.Status });
    }
}

internal sealed class NameMergeConfiguration : IEntityTypeConfiguration<NameMerge>
{
    public void Configure(EntityTypeBuilder<NameMerge> builder)
    {
        builder.ToTable("NameMerges");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Reason).HasMaxLength(NameMerge.ReasonMaxLength).IsRequired();
        builder.Property(x => x.EvidenceCodes).HasMaxLength(NameMerge.EvidenceCodesMaxLength).IsRequired();
        builder.Property(x => x.UnmergeReason).HasMaxLength(NameMerge.ReasonMaxLength).IsRequired(false);
        builder.Ignore(x => x.IsUndone);

        // Both names are kept (the retired one read only), so neither reference can dangle.
        builder.HasOne<Name>().WithMany().HasForeignKey(x => x.SurvivorNameId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Name>().WithMany().HasForeignKey(x => x.RetiredNameId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Entries).WithOne().HasForeignKey(x => x.MergeId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Entries).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => new { x.JurisdictionId, x.SurvivorNameId });
        builder.HasIndex(x => new { x.JurisdictionId, x.RetiredNameId });
    }
}

internal sealed class NameMergeEntryConfiguration : IEntityTypeConfiguration<NameMergeEntry>
{
    public void Configure(EntityTypeBuilder<NameMergeEntry> builder)
    {
        builder.ToTable("NameMergeEntries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        builder.Property(x => x.FieldKey).HasMaxLength(NameMergeEntry.FieldKeyMaxLength).IsRequired(false);
        builder.Property(x => x.Detail).HasMaxLength(NameMergeEntry.DetailMaxLength).IsRequired(false);
        // Field values from before and after the merge, kept only so an unmerge can put them back.
        builder.Property(x => x.PreviousValue).HasMaxLength(NameMergeEntry.ValueMaxLength).IsRequired(false);
        builder.Property(x => x.MergedValue).HasMaxLength(NameMergeEntry.ValueMaxLength).IsRequired(false);

        builder.HasIndex(x => new { x.MergeId, x.Kind });
    }
}

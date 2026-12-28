using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// An agency's "What happened?" list (roadmap 4.13, entry by type): one row per type, its optional parts and its charges'
/// ids space-separated. A key is one type's in the agency, which a configuration file matches by.
/// </summary>
internal sealed class ReportEntryTypeConfiguration : IEntityTypeConfiguration<ReportEntryType>
{
    public void Configure(EntityTypeBuilder<ReportEntryType> builder)
    {
        builder.ToTable("ReportEntryTypes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Key).HasMaxLength(ReportEntryTypes.KeyMaxLength).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(ReportEntryTypes.NameMaxLength).IsRequired();
        builder.Property(x => x.Hint).HasMaxLength(ReportEntryTypes.HintMaxLength).IsRequired();
        builder.Property(x => x.Group).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Pattern).HasMaxLength(EntryPatterns.NameMaxLength).IsRequired();
        builder.Property(x => x.Kind).HasMaxLength(EntryPatterns.KindMaxLength);
        builder.Property(x => x.OpenParts).HasMaxLength(ReportEntryTypes.PartsMaxLength).IsRequired();
        builder.Property(x => x.ChargeIds).HasMaxLength(ReportEntryTypes.ChargeIdsMaxLength);
        builder.Property(x => x.IsActive).IsRequired();
        builder.Ignore(x => x.OpenPartList);
        builder.Ignore(x => x.ChargeIdList);
        builder.Ignore(x => x.FollowsStateCharges);

        builder.HasIndex(x => new { x.AgencyId, x.Key }).IsUnique();
        builder.HasIndex(x => new { x.AgencyId, x.IsActive, x.SortOrder });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

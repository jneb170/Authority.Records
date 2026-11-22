using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common.History;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The columns and index every dated-history table shares. A history table (name addresses,
/// vehicle plates, ...) maps its entry with this, then adds its own value columns. Entries are
/// child rows, not aggregates, so they have no global filters: load them through their
/// subject, which carries the jurisdiction and soft-delete filters.
/// </summary>
internal static class DatedHistoryEntryConfigurationExtensions
{
    public static void ConfigureDatedHistoryEntry<T>(this EntityTypeBuilder<T> builder, string tableName)
        where T : DatedHistoryEntry
    {
        builder.ToTable(tableName);
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Ignore(x => x.Source);
        builder.Property(x => x.EffectiveDate).IsRequired();
        builder.Property(x => x.SourceOwnerType).HasMaxLength(20).IsRequired(false);
        builder.Property(x => x.SourceOwnerId).IsRequired(false);

        builder.HasIndex(x => new { x.JurisdictionId, x.SubjectId, x.EffectiveDate });
    }
}

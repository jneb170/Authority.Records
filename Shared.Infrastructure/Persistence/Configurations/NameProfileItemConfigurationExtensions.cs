using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The columns every table of repeating name detail shares (who and when, the source report,
/// removal). The relationship to <see cref="Name"/> is configured on the name.
/// </summary>
internal static class NameProfileItemConfigurationExtensions
{
    public static void ConfigureNameProfileItem<T>(this EntityTypeBuilder<T> builder, string tableName)
        where T : NameProfileItem
    {
        builder.ToTable(tableName);
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Ignore(x => x.Kind);
        builder.Ignore(x => x.Source);
        builder.Ignore(x => x.IsRemoved);

        builder.Property(x => x.JurisdictionId).IsRequired();
        builder.Property(x => x.RecordedAtUtc).IsRequired();
        builder.Property(x => x.RecordedByUserId).IsRequired();
        builder.Property(x => x.SourceOwnerType).HasMaxLength(20).IsRequired(false);
        builder.Property(x => x.SourceOwnerId).IsRequired(false);
        builder.Property(x => x.RemovedAtUtc).IsRequired(false);
        builder.Property(x => x.RemovedByUserId).IsRequired(false);

        builder.HasIndex(x => x.NameId);
    }
}

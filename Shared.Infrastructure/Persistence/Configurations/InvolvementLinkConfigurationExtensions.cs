using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common.Primitives;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The columns and indexes every involvement table shares. Each index's involvement has its
/// own table (NameInvolvements, LocationInvolvements, and later VehicleInvolvements, ...);
/// a new one calls this, then maps its entry id with a foreign key to its index.
/// </summary>
internal static class InvolvementLinkConfigurationExtensions
{
    public static void ConfigureInvolvementLink<T>(
        this EntityTypeBuilder<T> builder,
        string tableName,
        string indexEntryIdProperty)
        where T : InvolvementLink
    {
        builder.ToTable(tableName);
        builder.HasKey(x => x.Id);

        // Computed from the subclass; the table itself is the index type.
        builder.Ignore(x => x.IndexType);
        builder.Ignore(x => x.IndexEntryId);

        builder.Property(x => x.OwnerType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.InvolvedOn).IsRequired(false);
        builder.Property(x => x.UnlinkedAtUtc).IsRequired(false);
        builder.Property(x => x.UnlinkedByUserId).IsRequired(false);

        // Every involvement on a report, and the next sequence number for a role.
        builder.HasIndex(x => new { x.JurisdictionId, x.OwnerType, x.OwnerId, x.RoleId });
        // Every report an entry appears in.
        builder.HasIndex(indexEntryIdProperty);

        // A sequence number is given once per role on a report, unlinked rows included, so two
        // links racing for "Victim 2" cannot both be saved (the handlers report the loser).
        builder.HasIndex(nameof(InvolvementLink.OwnerType), nameof(InvolvementLink.OwnerId),
                nameof(InvolvementLink.RoleId), nameof(InvolvementLink.SequenceNumber))
               .IsUnique();

        // An entry is linked to a report in a role at most once at a time. Unlinked rows stay as
        // history, so the index covers linked rows only. SQL Server and SQLite both read this
        // filter (SQLite accepts bracketed names and stores the flag as 0/1).
        builder.HasIndex(nameof(InvolvementLink.OwnerType), nameof(InvolvementLink.OwnerId),
                indexEntryIdProperty, nameof(InvolvementLink.RoleId))
               .IsUnique()
               .HasFilter("[IsDeleted] = 0");
    }
}

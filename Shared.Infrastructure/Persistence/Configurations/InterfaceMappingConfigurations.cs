using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// A connection's mapping versions (roadmap 1G.0 PR 4, "Mapping and crosswalks"): one row per version, numbered per
/// connection and message type (unique), the lines as JSON text the mapping writes and reads itself. That at most one
/// version is live and one a draft is kept by the handlers, which touch the connection's row version on every change, so two
/// changes at once are a conflict; a unique index cannot hold it, since putting one live moves two rows in one save.
/// </summary>
public sealed class InterfaceMappingConfiguration : IEntityTypeConfiguration<InterfaceMapping>
{
    public void Configure(EntityTypeBuilder<InterfaceMapping> builder)
    {
        builder.ToTable("InterfaceMappings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.MessageTypeKey).HasMaxLength(InterfaceMessage.MessageTypeKeyMaxLength).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(InterfaceMapping.StatusMaxLength).IsRequired();
        builder.Property(x => x.LinesJson).IsRequired();
        builder.Ignore(x => x.Lines);

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.ConnectionId, x.MessageTypeKey, x.MessageTypeVersion, x.Number })
               .IsUnique()
               .HasDatabaseName("IX_InterfaceMappings_Connection_Type_Number");
        builder.HasIndex(x => new { x.AgencyId, x.ConnectionId, x.Status });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>
/// The crosswalk store (1G.0 PR 4, D9; 3.2 D9): one row per owner, code list and value of theirs (by its match key, unique),
/// its answer stored by name. The owner is a plain id with its kind (a connection now, an import project later), not a
/// foreign key, so one table serves both.
/// </summary>
public sealed class InterfaceCrosswalkEntryConfiguration : IEntityTypeConfiguration<InterfaceCrosswalkEntry>
{
    public void Configure(EntityTypeBuilder<InterfaceCrosswalkEntry> builder)
    {
        builder.ToTable("InterfaceCrosswalkEntries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.OwnerKind).HasConversion<string>().HasMaxLength(InterfaceCrosswalkEntry.OwnerKindMaxLength).IsRequired();
        builder.Property(x => x.ListKey).HasMaxLength(InterfaceCrosswalkEntry.ListKeyMaxLength).IsRequired();
        builder.Property(x => x.TheirValue).HasMaxLength(InterfaceCrosswalkEntry.TheirValueMaxLength).IsRequired();
        builder.Property(x => x.MatchKey).HasMaxLength(InterfaceCrosswalkEntry.TheirValueMaxLength).IsRequired();
        builder.Property(x => x.Disposition).HasConversion<string>().HasMaxLength(InterfaceCrosswalkEntry.DispositionMaxLength).IsRequired();
        builder.Property(x => x.OurValue).HasMaxLength(InterfaceCrosswalkEntry.OurValueMaxLength);

        builder.HasIndex(x => new { x.OwnerKind, x.ConnectionOrProjectId, x.ListKey, x.MatchKey })
               .IsUnique()
               .HasDatabaseName("IX_InterfaceCrosswalkEntries_Owner_List_Match");
        builder.HasIndex(x => new { x.AgencyId, x.ConnectionOrProjectId, x.Disposition });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>A mapping's sample (1G.0 PR 4, D32): one per connection and message type (unique), encrypted, expiring.</summary>
public sealed class InterfaceMappingSampleConfiguration : IEntityTypeConfiguration<InterfaceMappingSample>
{
    public void Configure(EntityTypeBuilder<InterfaceMappingSample> builder)
    {
        builder.ToTable("InterfaceMappingSamples");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.MessageTypeKey).HasMaxLength(InterfaceMessage.MessageTypeKeyMaxLength).IsRequired();
        builder.Property(x => x.Protected).IsRequired();

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.ConnectionId, x.MessageTypeKey, x.MessageTypeVersion })
               .IsUnique()
               .HasDatabaseName("IX_InterfaceMappingSamples_Connection_Type");
        builder.HasIndex(x => x.ExpiresUtc);
    }
}

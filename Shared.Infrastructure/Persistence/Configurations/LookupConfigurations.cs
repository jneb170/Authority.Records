using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Lookups;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The operators of the state's system (roadmap 1G.1, D7): never deleted, ended instead. Two filtered unique indexes hold what the handlers check first: one record in force
/// for a state-issued ID, so two people never ask under one, and one for a person.
/// </summary>
public sealed class LookupOperatorConfiguration : IEntityTypeConfiguration<LookupOperator>
{
    public const string OneIdIndex = "UX_LookupOperators_OneStateUserId";
    public const string OnePersonIndex = "UX_LookupOperators_OnePerson";

    public void Configure(EntityTypeBuilder<LookupOperator> builder)
    {
        builder.ToTable("LookupOperators");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.StateUserId).HasMaxLength(LookupOperator.StateUserIdMaxLength).IsRequired();
        builder.Property(x => x.AccessLevel).HasConversion<string>().HasMaxLength(LookupOperator.AccessLevelMaxLength).IsRequired();
        builder.Ignore(x => x.Details);
        builder.Ignore(x => x.TrainingCoversThrough);

        builder.HasMany(x => x.Changes)
               .WithOne()
               .HasForeignKey(c => c.OperatorId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Changes).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => new { x.AgencyId, x.StateUserId }).IsUnique().HasFilter("\"EndedAtUtc\" IS NULL").HasDatabaseName(OneIdIndex);
        builder.HasIndex(x => new { x.AgencyId, x.UserId }).IsUnique().HasFilter("\"EndedAtUtc\" IS NULL").HasDatabaseName(OnePersonIndex);

        builder.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
    }
}

public sealed class LookupOperatorChangeConfiguration : IEntityTypeConfiguration<LookupOperatorChange>
{
    public void Configure(EntityTypeBuilder<LookupOperatorChange> builder)
    {
        builder.ToTable("LookupOperatorChanges");
        builder.HasKey(x => x.Id);
        // Set by the operator record, so a row reached through its collection is added, never taken for an existing one.
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Summary).HasMaxLength(LookupOperatorChange.SummaryMaxLength).IsRequired();
        builder.HasIndex(x => new { x.OperatorId, x.ChangedAtUtc });
    }
}

/// <summary>
/// The lookup log (roadmap 1G.1, D4, D11). The id is the browser's, unique across the table whoever used it (D10). It names its connection, its record and the lookup it ran
/// again by plain ids: a row is what was done, and stands whatever becomes of them. Nothing of an answer has a column here.
/// </summary>
public sealed class LookupConfiguration : IEntityTypeConfiguration<Lookup>
{
    public void Configure(EntityTypeBuilder<Lookup> builder)
    {
        builder.ToTable("Lookups");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(Lookup.KindMaxLength).IsRequired();
        builder.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(Lookup.OutcomeMaxLength).IsRequired();
        builder.Property(x => x.Refusal).HasConversion<string>().HasMaxLength(Lookup.RefusalMaxLength).IsRequired();
        builder.Property(x => x.ConnectorKey).HasMaxLength(InterfaceConnection.ConnectorKeyMaxLength);
        builder.Property(x => x.Ori).HasMaxLength(Lookup.OriMaxLength);
        builder.Property(x => x.StateUserId).HasMaxLength(LookupOperator.StateUserIdMaxLength);
        builder.Property(x => x.DeviceName).HasMaxLength(Lookup.DeviceNameMaxLength);
        builder.Property(x => x.RecordType).HasMaxLength(Lookup.RecordTypeMaxLength);
        builder.Property(x => x.PurposeCode).HasMaxLength(Lookup.PurposeCodeMaxLength);

        builder.HasMany(x => x.Sources).WithOne().HasForeignKey(s => s.LookupId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Sources).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasMany(x => x.Tokens).WithOne().HasForeignKey(t => t.LookupId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Tokens).UsePropertyAccessMode(PropertyAccessMode.Field);

        // One person's in the last hour (D10) and their own list; the whole log by time; a record's.
        builder.HasIndex(x => new { x.AgencyId, x.AskedByUserId, x.AskedAtUtc });
        builder.HasIndex(x => new { x.AgencyId, x.AskedAtUtc });
        builder.HasIndex(x => new { x.RecordType, x.RecordId });
        // Those that have not ended: what the sweep looks for (D28).
        builder.HasIndex(x => x.AskedAtUtc).HasFilter("\"Outcome\" = 'Asked'").HasDatabaseName("IX_Lookups_NotEnded");

        builder.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
    }
}

public sealed class LookupSourceConfiguration : IEntityTypeConfiguration<LookupSource>
{
    public void Configure(EntityTypeBuilder<LookupSource> builder)
    {
        builder.ToTable("LookupSources");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.SourceKey).HasMaxLength(LookupSource.KeyMaxLength).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(LookupSource.NameMaxLength).IsRequired();
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(LookupSource.StateMaxLength).IsRequired();
        builder.HasIndex(x => new { x.LookupId, x.SourceKey }).IsUnique();
    }
}

public sealed class LookupTokenConfiguration : IEntityTypeConfiguration<LookupToken>
{
    public void Configure(EntityTypeBuilder<LookupToken> builder)
    {
        builder.ToTable("LookupTokens");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Token).HasMaxLength(LookupToken.TokenMaxLength).IsRequired();
        builder.HasIndex(x => new { x.AgencyId, x.Token });
        builder.HasIndex(x => x.LookupId);
    }
}

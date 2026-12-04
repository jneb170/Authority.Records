using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// A media blotter or a statistics table prepared for issue (roadmap 1.21, D40): what will print as JSON, its fingerprint,
/// its preparer, and the preparer's decisions about held rows (<c>PreparedPublicOutputDecisions</c>).
/// </summary>
public sealed class PreparedPublicOutputConfiguration : IEntityTypeConfiguration<PreparedPublicOutput>
{
    public void Configure(EntityTypeBuilder<PreparedPublicOutput> builder)
    {
        builder.ToTable("PreparedPublicOutputs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Kind).HasMaxLength(PublicOutputs.KindMaxLength).IsRequired();
        builder.Property(x => x.Table).HasMaxLength(PublicOutputs.TableMaxLength);
        builder.Property(x => x.Period).HasMaxLength(PublicOutputs.PeriodMaxLength);
        builder.Property(x => x.ContentJson).HasColumnName("Content").IsRequired();
        builder.Property(x => x.Fingerprint).HasMaxLength(PublicOutputs.Sha256Length).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(PublicOutputs.KindMaxLength).IsRequired();
        builder.Ignore(x => x.IsIssued);
        builder.Ignore(x => x.ConfirmedAges);
        builder.Ignore(x => x.LeftOutRows);

        builder.HasIndex(x => new { x.AgencyId, x.Status, x.PreparedAtUtc });

        builder.OwnsMany(x => x.Decisions, d =>
        {
            d.ToTable("PreparedPublicOutputDecisions");
            d.WithOwner().HasForeignKey(x => x.PreparedOutputId);
            d.HasKey(x => x.Id);
            d.Property(x => x.Id).ValueGeneratedNever();
            d.Property(x => x.Decision).HasMaxLength(PublicOutputs.KindMaxLength).IsRequired();
            d.Property(x => x.Key).HasMaxLength(PublicOutputs.KeyMaxLength).IsRequired();
        });
        builder.Navigation(x => x.Decisions).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>
/// A media blotter or a statistics table as issued (roadmap 1.21, D40): never changed. A blotter's records
/// (<c>IssuedPublicOutputRecords</c>) and a table's figures (<c>IssuedPublicOutputCells</c>) are kept with it; its file is
/// <see cref="IssuedPublicOutputFile"/>, apart, so the list never reads the bytes.
/// </summary>
public sealed class IssuedPublicOutputConfiguration : IEntityTypeConfiguration<IssuedPublicOutput>
{
    public void Configure(EntityTypeBuilder<IssuedPublicOutput> builder)
    {
        builder.ToTable("IssuedPublicOutputs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Kind).HasMaxLength(PublicOutputs.KindMaxLength).IsRequired();
        builder.Property(x => x.Table).HasMaxLength(PublicOutputs.TableMaxLength);
        builder.Property(x => x.Period).HasMaxLength(PublicOutputs.PeriodMaxLength);
        builder.Property(x => x.Fingerprint).HasMaxLength(PublicOutputs.Sha256Length).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(PublicOutputs.Sha256Length).IsRequired();
        builder.Property(x => x.OutputNumber).HasMaxLength(20).IsRequired();

        builder.HasIndex(x => new { x.AgencyId, x.IssuedAtUtc });
        builder.HasIndex(x => x.PreparedOutputId).IsUnique();

        builder.OwnsMany(x => x.Records, r =>
        {
            r.ToTable("IssuedPublicOutputRecords");
            r.WithOwner().HasForeignKey(x => x.IssuedOutputId);
            r.HasKey(x => x.Id);
            r.Property(x => x.Id).ValueGeneratedNever();
            r.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
            // 3.3 D30: an order finds the copies that left holding its record.
            r.HasIndex(x => x.RecordId);
        });
        builder.Navigation(x => x.Records).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Cells, c =>
        {
            c.ToTable("IssuedPublicOutputCells");
            c.WithOwner().HasForeignKey(x => x.IssuedOutputId);
            c.HasKey(x => x.Id);
            c.Property(x => x.Id).ValueGeneratedNever();
            c.Property(x => x.RowKey).HasMaxLength(PublicOutputs.CellKeyMaxLength).IsRequired();
            c.Property(x => x.ColumnKey).HasMaxLength(PublicOutputs.CellKeyMaxLength).IsRequired();
        });
        builder.Navigation(x => x.Cells).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>The issued file of a public output (roadmap 1.21, D40): written once, never changed.</summary>
public sealed class IssuedPublicOutputFileConfiguration : IEntityTypeConfiguration<IssuedPublicOutputFile>
{
    public void Configure(EntityTypeBuilder<IssuedPublicOutputFile> builder)
    {
        builder.ToTable("IssuedPublicOutputFiles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(PublicOutputs.Sha256Length).IsRequired();
        builder.HasIndex(x => x.IssuedOutputId).IsUnique();
    }
}

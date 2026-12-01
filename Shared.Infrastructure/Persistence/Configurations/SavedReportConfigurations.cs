using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// Custom reports' saved definitions (roadmap 1.28, D25): one row per report, its definition as JSON, its owner and
/// sharing. Indexed by owner within the agency (the spec's "Indexes"), which the reports list reads.
/// </summary>
public sealed class SavedReportConfiguration : IEntityTypeConfiguration<SavedReport>
{
    public void Configure(EntityTypeBuilder<SavedReport> builder)
    {
        builder.ToTable("SavedReports");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Name).HasMaxLength(SavedReports.NameMaxLength).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(SavedReports.DescriptionMaxLength);
        builder.Property(x => x.Source).HasMaxLength(SavedReports.KeyMaxLength).IsRequired();
        builder.Property(x => x.DefinitionJson).HasColumnName("Definition").HasMaxLength(SavedReports.DefinitionMaxLength).IsRequired();
        builder.Property(x => x.Sharing).HasMaxLength(ReportSharings.MaxLength).IsRequired();
        builder.Property(x => x.SharedUnitIds).HasMaxLength(ReportSharings.UnitsMaxLength);
        builder.Ignore(x => x.Definition);
        builder.Ignore(x => x.SharedUnits);

        builder.HasIndex(x => new { x.AgencyId, x.OwnerUserId });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>Agency code groups (roadmap 1.28, D26): one row per group, its codes space-separated.</summary>
public sealed class ReportCodeGroupConfiguration : IEntityTypeConfiguration<ReportCodeGroup>
{
    public void Configure(EntityTypeBuilder<ReportCodeGroup> builder)
    {
        builder.ToTable("ReportCodeGroups");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Name).HasMaxLength(SavedReports.NameMaxLength).IsRequired();
        builder.Property(x => x.Kind).HasMaxLength(ReportCodeGroupKinds.MaxLength).IsRequired();
        builder.Property(x => x.Codes).HasMaxLength(ReportCodeGroupKinds.CodesMaxLength).IsRequired();
        builder.Property(x => x.Sharing).HasMaxLength(ReportSharings.MaxLength).IsRequired();
        builder.Property(x => x.SharedUnitIds).HasMaxLength(ReportSharings.UnitsMaxLength);
        builder.Ignore(x => x.CodeList);
        builder.Ignore(x => x.SharedUnits);

        builder.HasIndex(x => new { x.AgencyId, x.OwnerUserId });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

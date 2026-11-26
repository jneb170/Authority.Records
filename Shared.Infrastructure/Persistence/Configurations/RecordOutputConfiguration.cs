using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The output log (1.7): one row per print or export, numbered per agency and year.</summary>
public sealed class RecordOutputConfiguration : IEntityTypeConfiguration<RecordOutput>
{
    public void Configure(EntityTypeBuilder<RecordOutput> builder)
    {
        builder.ToTable("RecordOutputs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Outcome).HasMaxLength(20).IsRequired();
        builder.Property(x => x.OutputType).HasMaxLength(40).IsRequired();
        builder.Property(x => x.Format).HasMaxLength(20).IsRequired();
        builder.Property(x => x.SubjectRecordType).HasMaxLength(RecordOutputs.SubjectRecordTypeMaxLength);
        builder.Property(x => x.Sections).HasMaxLength(RecordOutputs.SectionsMaxLength);
        builder.Property(x => x.Recipient).HasMaxLength(RecordOutputs.RecipientMaxLength);
        builder.Property(x => x.FilterDescription).HasMaxLength(RecordOutputs.FilterDescriptionMaxLength);
        builder.Ignore(x => x.DisplayNumber);

        builder.HasIndex(x => new { x.AgencyId, x.Year, x.Number }).IsUnique();
        builder.HasIndex(x => new { x.AgencyId, x.SubjectId });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.AtUtc });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>The image each agency prints at the top of its reports (1.7): one row per agency.</summary>
public sealed class AgencyPrintLogoConfiguration : IEntityTypeConfiguration<AgencyPrintLogo>
{
    public void Configure(EntityTypeBuilder<AgencyPrintLogo> builder)
    {
        builder.ToTable("AgencyPrintLogos");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.StorageKey).HasMaxLength(500);
        builder.Property(x => x.ContentType).HasMaxLength(40);
        builder.Ignore(x => x.HasImage);
        builder.HasIndex(x => x.AgencyId).IsUnique();

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

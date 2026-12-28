using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>An agency's narrative templates (roadmap 2.4): one row per template, its offense codes space-separated.</summary>
internal sealed class NarrativeTemplateConfiguration : IEntityTypeConfiguration<NarrativeTemplate>
{
    public void Configure(EntityTypeBuilder<NarrativeTemplate> builder)
    {
        builder.ToTable("NarrativeTemplates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Name).HasMaxLength(NarrativeTemplates.NameMaxLength).IsRequired();
        builder.Property(x => x.Codes).HasMaxLength(NarrativeTemplates.CodesMaxLength).IsRequired();
        builder.Property(x => x.Text).HasMaxLength(NarrativeTemplates.TextMaxLength).IsRequired();
        builder.Property(x => x.KindValue).HasMaxLength(NarrativeKinds.ValueMaxLength);
        builder.Property(x => x.IsActive).IsRequired();
        builder.Ignore(x => x.CodeList);

        builder.HasIndex(x => new { x.AgencyId, x.IsActive });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

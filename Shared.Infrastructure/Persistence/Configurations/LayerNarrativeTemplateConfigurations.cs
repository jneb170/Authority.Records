using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The narrative templates of a region, a role or a person (roadmap 3.11, D32); an agency's own keep their table.</summary>
internal sealed class LayerNarrativeTemplateConfiguration : IEntityTypeConfiguration<LayerNarrativeTemplate>
{
    /// <summary>Longer than the longest name of a layer.</summary>
    internal const int LayerMaxLength = 20;

    public void Configure(EntityTypeBuilder<LayerNarrativeTemplate> builder)
    {
        builder.ToTable("LayerNarrativeTemplates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Layer).HasConversion<string>().HasMaxLength(LayerMaxLength).IsRequired();
        builder.Property(x => x.RoleName).HasMaxLength(AgencyRole.KeyMaxLength).IsRequired();
        // As wide as an agency's template (NarrativeTemplateConfiguration).
        builder.Property(x => x.Name).HasMaxLength(NarrativeTemplates.NameMaxLength).IsRequired();
        builder.Property(x => x.Codes).HasMaxLength(NarrativeTemplates.CodesMaxLength).IsRequired();
        builder.Property(x => x.Text).HasMaxLength(NarrativeTemplates.TextMaxLength).IsRequired();
        builder.Property(x => x.KindValue).HasMaxLength(NarrativeKinds.ValueMaxLength);
        builder.Property(x => x.Edition).IsConcurrencyToken();
        builder.Ignore(x => x.CodeList);

        builder.HasIndex(x => new { x.JurisdictionId, x.Layer, x.AgencyId, x.UserId });
    }
}

/// <summary>Which templates an agency, a role or a person hides from what they have from above (roadmap 3.11, D32).</summary>
internal sealed class HiddenNarrativeTemplateConfiguration : IEntityTypeConfiguration<HiddenNarrativeTemplate>
{
    public void Configure(EntityTypeBuilder<HiddenNarrativeTemplate> builder)
    {
        builder.ToTable("HiddenNarrativeTemplates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Layer).HasConversion<string>().HasMaxLength(LayerNarrativeTemplateConfiguration.LayerMaxLength).IsRequired();
        builder.Property(x => x.RoleName).HasMaxLength(AgencyRole.KeyMaxLength).IsRequired();

        // Hidden once by each: the parts a layer has none of are empty and not null, which the index would tell apart.
        builder.HasIndex(x => new { x.JurisdictionId, x.Layer, x.AgencyId, x.UserId, x.RoleName, x.TemplateId }).IsUnique();
    }
}

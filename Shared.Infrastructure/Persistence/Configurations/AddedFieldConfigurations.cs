using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The fields an agency added to its reports (roadmap 4.11): one row per field, its wordings in a table of their own.</summary>
internal sealed class AddedFieldConfiguration : IEntityTypeConfiguration<AddedField>
{
    public void Configure(EntityTypeBuilder<AddedField> builder)
    {
        builder.ToTable("AddedFields");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.FoldedName).HasMaxLength(AddedFieldLimits.FoldedNameMaxLength).IsRequired();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        // As long as a picklist item's value, which it is.
        builder.Property(x => x.AboutRole).HasMaxLength(100);

        // The refusal's guard against two people adding one name at a moment: switched-off fields hold their names too.
        builder.HasIndex(x => new { x.AgencyId, x.RecordType, x.FoldedName }).IsUnique();

        builder.HasMany(x => x.Versions).WithOne().HasForeignKey(v => v.AddedFieldId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Versions).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(x => x.Wording);
        builder.Ignore(x => x.Name);
        builder.Ignore(x => x.Rules);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

internal sealed class AddedFieldVersionConfiguration : IEntityTypeConfiguration<AddedFieldVersion>
{
    public void Configure(EntityTypeBuilder<AddedFieldVersion> builder)
    {
        builder.ToTable("AddedFieldVersions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Label).HasMaxLength(AddedFieldLimits.NameMaxLength).IsRequired();
        builder.Property(x => x.Help).HasMaxLength(AddedFieldLimits.HelpMaxLength);
        builder.HasIndex(x => x.AddedFieldId);
    }
}

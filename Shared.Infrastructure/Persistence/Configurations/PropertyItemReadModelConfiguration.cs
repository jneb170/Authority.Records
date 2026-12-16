using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The property list and search table (roadmap 1.10). Indexed on what matching narrows on: the
/// normalised serial, its look-alike key and the owner-applied number, each within the jurisdiction.
/// </summary>
internal sealed class PropertyItemReadModelConfiguration : IEntityTypeConfiguration<PropertyItemReadModel>
{
    public void Configure(EntityTypeBuilder<PropertyItemReadModel> builder)
    {
        builder.ToTable("PropertyItemReadModels");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.PropertyDescriptionCode).HasMaxLength(PropertyItem.CodeMaxLength).IsRequired();
        builder.Property(x => x.ArticleTypeCode).HasMaxLength(PropertyItem.CodeMaxLength);
        builder.Property(x => x.Make).HasMaxLength(PropertyItem.MakeMaxLength);
        builder.Property(x => x.MakeKey).HasMaxLength(PropertyItem.MakeMaxLength);
        builder.Property(x => x.Model).HasMaxLength(PropertyItem.ModelMaxLength);
        builder.Property(x => x.SerialNumberState).HasMaxLength(10).IsRequired();
        builder.Property(x => x.SerialNumber).HasMaxLength(PropertyItem.SerialNumberMaxLength);
        builder.Property(x => x.SerialNumberAsMarked).HasMaxLength(PropertyItem.SerialNumberAsMarkedMaxLength);
        builder.Property(x => x.SerialLookAlikeKey).HasMaxLength(PropertyItem.SerialNumberMaxLength);
        builder.Property(x => x.OwnerAppliedNumber).HasMaxLength(PropertyItem.SerialNumberMaxLength);
        builder.Property(x => x.GunTypeCode).HasMaxLength(PropertyItem.CodeMaxLength);
        builder.Property(x => x.GunMakeCode).HasMaxLength(PropertyItem.CodeMaxLength);
        builder.Property(x => x.Caliber).HasMaxLength(PropertyItem.CaliberMaxLength);
        builder.Property(x => x.Color).HasMaxLength(PropertyItem.ColorMaxLength);
        builder.Property(x => x.Description).HasMaxLength(PropertyItem.DescriptionMaxLength);

        builder.HasIndex(x => x.RecordNumber);
        builder.HasIndex(x => new { x.JurisdictionId, x.SerialNumber });
        builder.HasIndex(x => new { x.JurisdictionId, x.SerialLookAlikeKey });
        builder.HasIndex(x => new { x.JurisdictionId, x.OwnerAppliedNumber });
        builder.HasIndex(x => new { x.JurisdictionId, x.PropertyDescriptionCode, x.MakeKey });

        // Roadmap 1.14 (D11): a serial fragment is a contains on the stored serial and owner-applied number.
        builder.HasIndex(x => x.SerialNumber).HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(x => x.OwnerAppliedNumber).HasMethod("gin").HasOperators("gin_trgm_ops");
    }
}

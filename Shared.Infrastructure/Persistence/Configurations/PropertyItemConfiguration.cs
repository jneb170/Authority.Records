using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The Master Property Index (roadmap 1.10). Lookups are by the read model; this table is the record.</summary>
internal sealed class PropertyItemConfiguration : IEntityTypeConfiguration<PropertyItem>
{
    public void Configure(EntityTypeBuilder<PropertyItem> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RecordNumber)
               .ValueGeneratedOnAdd()
               .UseIdentityByDefaultColumn()
               .HasIdentityOptions(startValue: 40000);
        builder.HasIndex(x => x.RecordNumber).IsUnique();

        builder.Property(x => x.PropertyDescriptionCode).HasMaxLength(PropertyItem.CodeMaxLength).IsRequired();
        builder.Property(x => x.ArticleTypeCode).HasMaxLength(PropertyItem.CodeMaxLength);
        builder.Property(x => x.Make).HasMaxLength(PropertyItem.MakeMaxLength);
        builder.Property(x => x.Model).HasMaxLength(PropertyItem.ModelMaxLength);
        builder.Property(x => x.SerialNumberState).HasMaxLength(10).IsRequired();
        builder.Property(x => x.SerialNumber).HasMaxLength(PropertyItem.SerialNumberMaxLength);
        builder.Property(x => x.SerialNumberAsMarked).HasMaxLength(PropertyItem.SerialNumberAsMarkedMaxLength);
        builder.Property(x => x.OwnerAppliedNumber).HasMaxLength(PropertyItem.SerialNumberMaxLength);
        builder.Property(x => x.OwnerAppliedNumberAsMarked).HasMaxLength(PropertyItem.SerialNumberAsMarkedMaxLength);
        builder.Property(x => x.Color).HasMaxLength(PropertyItem.ColorMaxLength);
        builder.Property(x => x.Size).HasMaxLength(PropertyItem.SizeMaxLength);
        builder.Property(x => x.Description).HasMaxLength(PropertyItem.DescriptionMaxLength);
        builder.Property(x => x.GunTypeCode).HasMaxLength(PropertyItem.CodeMaxLength);
        builder.Property(x => x.GunMakeCode).HasMaxLength(PropertyItem.CodeMaxLength);
        builder.Property(x => x.Caliber).HasMaxLength(PropertyItem.CaliberMaxLength);
        builder.Property(x => x.BarrelLength).HasPrecision(4, 1);
        builder.Property(x => x.Finish).HasMaxLength(PropertyItem.FinishMaxLength);
        builder.Property(x => x.Importer).HasMaxLength(PropertyItem.ImporterMaxLength);

        builder.HasIndex(x => new { x.JurisdictionId, x.SerialNumber });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });

        // The vehicle index record a vehicle-coded item is (roadmap 1.9 D24). Vehicles are soft-deleted; a delete guard
        // refusing a vehicle an item names is to come with the vehicle track's PR 4 (until then a deleted vehicle's link
        // is kept, PropertyItemRules.ResolveVehicleAsync), and Restrict keeps a hard delete from orphaning the link.
        builder.HasOne<Vehicle>()
               .WithMany()
               .HasForeignKey(x => x.VehicleId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.VehicleId);
    }
}

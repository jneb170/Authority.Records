using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>Property on a report (roadmap 1.10): the involvement, the report's copy of the item, and drug lines.</summary>
internal sealed class PropertyInvolvementConfiguration : IEntityTypeConfiguration<PropertyInvolvement>
{
    public void Configure(EntityTypeBuilder<PropertyInvolvement> builder)
    {
        builder.ConfigureInvolvementLink("PropertyInvolvements", nameof(PropertyInvolvement.PropertyItemId));

        builder.HasOne<PropertyItem>()
               .WithMany()
               .HasForeignKey(x => x.PropertyItemId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.Property(x => x.Remarks).HasMaxLength(PropertyInvolvement.RemarksMaxLength);

        // D11: the owner this report records, a name link that merges move. Searched by owner.
        builder.HasOne<Name>()
               .WithMany()
               .HasForeignKey(x => x.OwnerNameId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.OwnerNameId);

        // One item number per item per report; looked up when an item gets another role.
        builder.HasIndex(x => new { x.OwnerType, x.OwnerId, x.PropertyItemId });

        // The report's copy of the item, in the involvement's own row (Snapshot_* columns).
        builder.OwnsOne(x => x.Snapshot, s =>
        {
            s.Property(p => p.PropertyDescriptionCode).HasMaxLength(PropertyItem.CodeMaxLength);
            s.Property(p => p.ArticleTypeCode).HasMaxLength(PropertyItem.CodeMaxLength);
            s.Property(p => p.Make).HasMaxLength(PropertyItem.MakeMaxLength);
            s.Property(p => p.Model).HasMaxLength(PropertyItem.ModelMaxLength);
            s.Property(p => p.SerialNumberState).HasMaxLength(10);
            s.Property(p => p.SerialNumber).HasMaxLength(PropertyItem.SerialNumberMaxLength);
            s.Property(p => p.SerialNumberAsMarked).HasMaxLength(PropertyItem.SerialNumberAsMarkedMaxLength);
            s.Property(p => p.OwnerAppliedNumber).HasMaxLength(PropertyItem.SerialNumberMaxLength);
            s.Property(p => p.OwnerAppliedNumberAsMarked).HasMaxLength(PropertyItem.SerialNumberAsMarkedMaxLength);
            s.Property(p => p.Color).HasMaxLength(PropertyItem.ColorMaxLength);
            s.Property(p => p.Size).HasMaxLength(PropertyItem.SizeMaxLength);
            s.Property(p => p.Description).HasMaxLength(PropertyItem.DescriptionMaxLength);
            s.Property(p => p.GunTypeCode).HasMaxLength(PropertyItem.CodeMaxLength);
            s.Property(p => p.GunMakeCode).HasMaxLength(PropertyItem.CodeMaxLength);
            s.Property(p => p.Caliber).HasMaxLength(PropertyItem.CaliberMaxLength);
            s.Property(p => p.BarrelLength).HasPrecision(4, 1);
        });
        builder.Navigation(x => x.Snapshot).IsRequired(false);

        builder.HasMany(x => x.DrugLines)
               .WithOne()
               .HasForeignKey(x => x.PropertyInvolvementId)
               .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.DrugLines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class PropertyInvolvementDrugConfiguration : IEntityTypeConfiguration<PropertyInvolvementDrug>
{
    public void Configure(EntityTypeBuilder<PropertyInvolvementDrug> builder)
    {
        builder.ToTable("PropertyInvolvementDrugs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.DrugTypeCode).HasMaxLength(2).IsRequired();
        builder.Property(x => x.MeasurementCode).HasMaxLength(2).IsRequired();
        builder.Property(x => x.Quantity).HasPrecision(12, 3);
        builder.HasIndex(x => new { x.PropertyInvolvementId, x.LineNumber }).IsUnique();
    }
}

internal sealed class PropertyReportItemNumberConfiguration : IEntityTypeConfiguration<PropertyReportItemNumber>
{
    public void Configure(EntityTypeBuilder<PropertyReportItemNumber> builder)
    {
        builder.ToTable("PropertyReportItemNumbers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.OwnerType).HasMaxLength(20).IsRequired();

        // One number per item on a report, and one item per number.
        builder.HasIndex(x => new { x.OwnerType, x.OwnerId, x.PropertyItemId }).IsUnique();
        builder.HasIndex(x => new { x.OwnerType, x.OwnerId, x.ItemNumber }).IsUnique();

        builder.HasOne<PropertyItem>()
               .WithMany()
               .HasForeignKey(x => x.PropertyItemId)
               .OnDelete(DeleteBehavior.Restrict);
    }
}

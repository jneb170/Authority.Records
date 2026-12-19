using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Organization;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class OrgUnitConfiguration : IEntityTypeConfiguration<OrgUnit>
{
    public void Configure(EntityTypeBuilder<OrgUnit> builder)
    {
        builder.ToTable("OrgUnits");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(OrgUnit.NameMaxLength).IsRequired();
        builder.Property(x => x.Code).HasMaxLength(OrgUnit.CodeMaxLength);
        builder.Property(x => x.TypeLabel).HasMaxLength(OrgUnit.TypeLabelMaxLength);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Path).HasMaxLength(OrgUnit.PathMaxLength).IsRequired();
        // The flag's integer, as RestrictedRecords stores flags; 0 (none) for every unit that predates it (1.3, PR 4c).
        builder.Property(x => x.DefaultRestriction).HasConversion<int>();
        builder.Property(x => x.DefaultRestrictionReason).HasMaxLength(OrgUnit.DefaultRestrictionReasonMaxLength);
        builder.Property(x => x.RowVersion).IsConcurrencyToken();

        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.ParentId });
        builder.HasIndex(x => x.Path);
    }
}

internal sealed class ShiftConfiguration : IEntityTypeConfiguration<Shift>
{
    public void Configure(EntityTypeBuilder<Shift> builder)
    {
        builder.ToTable("Shifts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(Shift.NameMaxLength).IsRequired();
        builder.Property(x => x.RowVersion).IsConcurrencyToken();
        builder.Ignore(x => x.CrossesMidnight);

        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

internal sealed class PersonnelConfiguration : IEntityTypeConfiguration<Personnel>
{
    public void Configure(EntityTypeBuilder<Personnel> builder)
    {
        builder.ToTable("Personnel");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RowVersion).IsConcurrencyToken();
        builder.Property(x => x.BadgeNumber).HasMaxLength(Personnel.BadgeNumberMaxLength);

        // One per user per agency.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.UserId }).IsUnique();
        // A badge or ID number is one person's in the agency (post-MVP item 1): SetBadgeNumberHandler checks first, and
        // this refuses two administrators giving it to two people at once.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.BadgeNumber })
            .IsUnique()
            .HasFilter("\"BadgeNumber\" IS NOT NULL")
            .HasDatabaseName("IX_Personnel_OneBadge");

        builder.OwnsMany(x => x.Assignments, a =>
        {
            a.ToTable("UnitAssignments");
            a.WithOwner().HasForeignKey(x => x.PersonnelId);
            a.HasKey(x => x.Id);
            a.Property(x => x.Id).ValueGeneratedNever();
            a.Property(x => x.Position).HasConversion<string>().HasMaxLength(20).IsRequired();
            a.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
            a.Ignore(x => x.IsCancelled);
            a.HasIndex(x => x.UnitId);
        });
        builder.Navigation(x => x.Assignments).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

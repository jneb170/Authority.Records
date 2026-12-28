using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// Field contacts (roadmap 1.17). The people, vehicles, actions and links are owned by the contact, each in its own table,
/// so none is read but through a contact and its filters. Enums are stored as their names.
/// </summary>
public sealed class FieldContactConfiguration : IEntityTypeConfiguration<FieldContact>
{
    public void Configure(EntityTypeBuilder<FieldContact> builder)
    {
        builder.ToTable("FieldContacts");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RecordNumber)
               .ValueGeneratedOnAdd()
               .UseIdentityByDefaultColumn()
               .HasIdentityOptions(startValue: 70000);
        builder.HasIndex(x => x.RecordNumber).IsUnique();

        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.ContactStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired();
        builder.Property(x => x.LocationDetail).HasMaxLength(FieldContact.LocationDetailMaxLength);
        builder.Property(x => x.LegalBasis).HasMaxLength(FieldContact.LegalBasisMaxLength);
        builder.Property(x => x.Narrative).HasMaxLength(FieldContact.NarrativeMaxLength);
        builder.Property(x => x.ReturnReason).HasMaxLength(FieldContact.ReasonMaxLength);
        builder.Property(x => x.DeleteReason).HasMaxLength(FieldContact.ReasonMaxLength);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();

        // Locations, names and vehicles are deleted softly, so no contact is ever left naming nothing.
        builder.HasOne<Location>()
               .WithMany()
               .HasForeignKey(x => x.LocationId)
               .OnDelete(DeleteBehavior.Restrict);

        // The agency's list and its retention both go by the date.
        builder.HasIndex(x => new { x.AgencyId, x.ContactedAtUtc });
        builder.HasIndex(x => x.LocationId);
        builder.HasIndex(x => x.OwningUnitId);

        builder.OwnsMany(x => x.Persons, p =>
        {
            p.ToTable("FieldContactPersons");
            p.WithOwner().HasForeignKey(x => x.FieldContactId);
            p.HasKey(x => x.Id);
            p.Property(x => x.Id).ValueGeneratedNever();
            p.Property(x => x.Role).HasConversion<string>().HasMaxLength(20).IsRequired();
            p.Property(x => x.DescriptionAtTime).HasMaxLength(FieldContact.DescriptionMaxLength);
            p.HasOne<Name>()
             .WithMany()
             .HasForeignKey(x => x.NameId)
             .OnDelete(DeleteBehavior.Restrict);
            p.HasIndex(x => x.NameId);
            p.OwnsOne(x => x.Snapshot, s => s.ConfigureColumns());
            p.Navigation(x => x.Snapshot).IsRequired(false);
        });
        builder.Navigation(x => x.Persons).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Vehicles, v =>
        {
            v.ToTable("FieldContactVehicles");
            v.WithOwner().HasForeignKey(x => x.FieldContactId);
            v.HasKey(x => x.Id);
            v.Property(x => x.Id).ValueGeneratedNever();
            v.Property(x => x.PlateNumber).HasMaxLength(VehicleNumbers.PlateMaxLength);
            v.Property(x => x.PlateStateCode).HasMaxLength(VehiclePlate.CodeMaxLength);
            v.Property(x => x.Description).HasMaxLength(FieldContact.DescriptionMaxLength);
            v.HasOne<Vehicle>()
             .WithMany()
             .HasForeignKey(x => x.VehicleId)
             .OnDelete(DeleteBehavior.Restrict);
            v.HasIndex(x => x.VehicleId);
            v.OwnsOne(x => x.Snapshot, s => s.ConfigureColumns());
            v.Navigation(x => x.Snapshot).IsRequired(false);
        });
        builder.Navigation(x => x.Vehicles).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Actions, a =>
        {
            a.ToTable("FieldContactActions");
            a.WithOwner().HasForeignKey(x => x.FieldContactId);
            a.HasKey(x => x.Id);
            a.Property(x => x.Id).ValueGeneratedNever();
            a.Property(x => x.Basis).HasMaxLength(FieldContact.LegalBasisMaxLength);
        });
        builder.Navigation(x => x.Actions).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Links, l =>
        {
            l.ToTable("FieldContactLinks");
            l.WithOwner().HasForeignKey(x => x.FieldContactId);
            l.HasKey(x => x.Id);
            l.Property(x => x.Id).ValueGeneratedNever();
            l.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
            // One tie per record; and a record's own page asks for its contacts.
            l.HasIndex(x => new { x.FieldContactId, x.RecordType, x.RecordId }).IsUnique();
            l.HasIndex(x => new { x.RecordType, x.RecordId });
        });
        builder.Navigation(x => x.Links).UsePropertyAccessMode(PropertyAccessMode.Field);

        // One stop block per contact at most (amendment A2): the contact's id is its key.
        builder.OwnsOne(x => x.StopData, s =>
        {
            s.ToTable("FieldContactStopData");
            s.WithOwner().HasForeignKey("FieldContactId");
            s.Property<Guid>("FieldContactId");
            s.HasKey("FieldContactId");
            foreach (var code in new[]
                     {
                         nameof(FieldContactStopData.PlaceKind), nameof(FieldContactStopData.RaceOrEthnicity), nameof(FieldContactStopData.RaceOrEthnicitySource),
                         nameof(FieldContactStopData.Gender), nameof(FieldContactStopData.Reason), nameof(FieldContactStopData.SearchReason),
                         nameof(FieldContactStopData.ContrabandKind), nameof(FieldContactStopData.Result), nameof(FieldContactStopData.ArrestBasis),
                         nameof(FieldContactStopData.InjuryTo),
                     })
                s.Property<string?>(code).HasMaxLength(FieldContactStopData.CodeMaxLength);
            s.Property(x => x.ContrabandDescription).HasMaxLength(FieldContactStopData.DescriptionMaxLength);
            s.Property(x => x.OffenseText).HasMaxLength(FieldContactStopData.DescriptionMaxLength);
        });
    }
}

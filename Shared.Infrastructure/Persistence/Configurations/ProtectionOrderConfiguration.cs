using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// Protection orders (roadmap 1.18). Calendar dates are <see cref="DateOnly"/> and the stated expiry time is
/// <see cref="TimeOnly"/> (D4), so none of them enters <c>DateTimeKindConvention</c>; the only instants are the audit
/// stamps and <see cref="ProtectionOrder.DeletedAtUtc"/>. The protected people's contact details live in their own table
/// (D11). Enums are stored as their names.
/// </summary>
public sealed class ProtectionOrderConfiguration : IEntityTypeConfiguration<ProtectionOrder>
{
    public void Configure(EntityTypeBuilder<ProtectionOrder> builder)
    {
        builder.ToTable("ProtectionOrders");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RecordNumber)
               .ValueGeneratedOnAdd()
               .UseIdentityColumn(seed: 50000, increment: 1);
        builder.HasIndex(x => x.RecordNumber).IsUnique();

        builder.Property(x => x.IssuingCourtName).HasMaxLength(ProtectionOrder.CourtNameMaxLength).IsRequired();
        builder.Property(x => x.IssuingCourtOri).HasMaxLength(ProtectionOrder.CourtOriLength);
        builder.Property(x => x.IssuingState).HasMaxLength(2);
        builder.Property(x => x.JudgeName).HasMaxLength(ProtectionOrder.JudgeNameMaxLength);
        builder.Property(x => x.CourtCaseNumber).HasMaxLength(ProtectionOrder.CourtCaseNumberMaxLength);
        builder.Property(x => x.ExpiryKind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.ReceivedFrom).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.BradyIndicator).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.RestrainedStreet).HasMaxLength(PostalAddress.StreetMaxLength);
        builder.Property(x => x.RestrainedCity).HasMaxLength(PostalAddress.CityMaxLength);
        builder.Property(x => x.RestrainedState).HasMaxLength(2);
        builder.Property(x => x.RestrainedZip).HasMaxLength(PostalAddress.ZipMaxLength);
        builder.Property(x => x.RestrainedCounty).HasMaxLength(PostalAddress.CountyMaxLength);
        builder.Property(x => x.RestrainedCountyCode).HasMaxLength(PostalAddress.CountyCodeMaxLength);
        builder.Property(x => x.OtherTerms).HasMaxLength(ProtectionOrder.OtherTermsMaxLength);
        builder.Property(x => x.DeleteReason).HasMaxLength(ProtectionOrder.DeleteReasonMaxLength);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();

        builder.Ignore(x => x.RestrainedAddress);
        builder.Ignore(x => x.RestrainedParty);
        builder.Ignore(x => x.ProtectedParties);
        builder.Ignore(x => x.HasConfidentialDetails);

        builder.HasIndex(x => new { x.AgencyId, x.ExpiresOn });
        builder.HasIndex(x => new { x.AgencyId, x.ReceivedOn });

        builder.OwnsMany(x => x.Parties, p =>
        {
            p.ToTable("ProtectionOrderParties");
            p.WithOwner().HasForeignKey(x => x.ProtectionOrderId);
            p.HasKey(x => x.Id);
            p.Property(x => x.Id).ValueGeneratedNever();
            p.Property(x => x.Role).HasConversion<string>().HasMaxLength(20).IsRequired();
            p.Property(x => x.NameAsOnOrder).HasMaxLength(ProtectionOrder.NameAsOnOrderMaxLength);
            p.HasIndex(x => x.NameId);
        });
        builder.Navigation(x => x.Parties).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.ProtectedContacts, c =>
        {
            c.ToTable("ProtectionOrderProtectedContacts");
            c.WithOwner().HasForeignKey(x => x.ProtectionOrderId);
            c.HasKey(x => x.Id);
            c.Property(x => x.Id).ValueGeneratedNever();
            c.HasIndex(x => x.PartyId).IsUnique();
            c.Property(x => x.Street).HasMaxLength(PostalAddress.StreetMaxLength);
            c.Property(x => x.City).HasMaxLength(PostalAddress.CityMaxLength);
            c.Property(x => x.State).HasMaxLength(2);
            c.Property(x => x.Zip).HasMaxLength(PostalAddress.ZipMaxLength);
            c.Property(x => x.County).HasMaxLength(PostalAddress.CountyMaxLength);
            c.Property(x => x.CountyCode).HasMaxLength(PostalAddress.CountyCodeMaxLength);
            c.Property(x => x.Phone).HasMaxLength(ProtectionOrder.PhoneMaxLength);
            c.Property(x => x.WorkplaceName).HasMaxLength(ProtectionOrder.WorkplaceNameMaxLength);
            c.Property(x => x.WorkplaceStreet).HasMaxLength(PostalAddress.StreetMaxLength);
            c.Property(x => x.WorkplaceCity).HasMaxLength(PostalAddress.CityMaxLength);
            c.Property(x => x.WorkplaceState).HasMaxLength(2);
            c.Property(x => x.WorkplaceZip).HasMaxLength(PostalAddress.ZipMaxLength);
            c.Property(x => x.WorkplaceCounty).HasMaxLength(PostalAddress.CountyMaxLength);
            c.Property(x => x.WorkplaceCountyCode).HasMaxLength(PostalAddress.CountyCodeMaxLength);
            c.Property(x => x.ChildCareOrSchool).HasMaxLength(ProtectionOrder.ChildCareOrSchoolMaxLength);
            c.Ignore(x => x.Address);
            c.Ignore(x => x.WorkplaceAddress);
            c.Ignore(x => x.IsEmpty);
        });
        builder.Navigation(x => x.ProtectedContacts).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Conditions, c =>
        {
            c.ToTable("ProtectionOrderConditionLines");
            c.WithOwner().HasForeignKey(x => x.ProtectionOrderId);
            c.HasKey(x => x.Id);
            c.Property(x => x.Id).ValueGeneratedNever();
            c.Property(x => x.AppliesTo).HasConversion<string>().HasMaxLength(20).IsRequired();
            c.Property(x => x.Details).HasMaxLength(ProtectionOrder.ConditionDetailsMaxLength);
        });
        builder.Navigation(x => x.Conditions).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Places, p =>
        {
            p.ToTable("ProtectionOrderPlaces");
            p.WithOwner().HasForeignKey(x => x.ProtectionOrderId);
            p.HasKey(x => x.Id);
            p.Property(x => x.Id).ValueGeneratedNever();
            p.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30).IsRequired();
            p.Property(x => x.MinimumDistance).HasPrecision(8, 2);
            p.Property(x => x.DistanceUnit).HasConversion<string>().HasMaxLength(10);
            p.Property(x => x.Description).HasMaxLength(ProtectionOrder.PlaceDescriptionMaxLength);
        });
        builder.Navigation(x => x.Places).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class NameAliasConfiguration : IEntityTypeConfiguration<NameAlias>
{
    public void Configure(EntityTypeBuilder<NameAlias> builder)
    {
        builder.ConfigureNameProfileItem("NameAliases");
        builder.Property(x => x.AliasTypeId).IsRequired(false);
        builder.Property(x => x.LastOrBusinessName).HasMaxLength(250).IsRequired();
        builder.Property(x => x.FirstName).HasMaxLength(100).IsRequired(false);
        builder.Property(x => x.MiddleName).HasMaxLength(100).IsRequired(false);
        // The dates the name was used (roadmap 1.13, D6): calendar dates, as an address's.
        builder.Property(x => x.FromDate).IsRequired(false);
        builder.Property(x => x.ToDate).IsRequired(false);
    }
}

internal sealed class NameAdditionalDateOfBirthConfiguration : IEntityTypeConfiguration<NameAdditionalDateOfBirth>
{
    public void Configure(EntityTypeBuilder<NameAdditionalDateOfBirth> builder)
    {
        builder.ConfigureNameProfileItem("NameAdditionalDatesOfBirth");
        builder.Property(x => x.DateOfBirth).IsRequired();
    }
}

internal sealed class NameIdentifierConfiguration : IEntityTypeConfiguration<NameIdentifier>
{
    public void Configure(EntityTypeBuilder<NameIdentifier> builder)
    {
        builder.ConfigureNameProfileItem("NameIdentifiers");
        builder.Property(x => x.IdentifierTypeId).IsRequired();
        builder.Property(x => x.Value).HasMaxLength(50).IsRequired();
        builder.Property(x => x.IssuingAuthority).HasMaxLength(50).IsRequired(false);
    }
}

internal sealed class NameScarMarkTattooConfiguration : IEntityTypeConfiguration<NameScarMarkTattoo>
{
    public void Configure(EntityTypeBuilder<NameScarMarkTattoo> builder)
    {
        builder.ConfigureNameProfileItem("NameScarsMarksTattoos");
        builder.Property(x => x.TypeId).IsRequired(false);
        builder.Property(x => x.BodyLocationId).IsRequired(false);
        builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
    }
}

internal sealed class NameAddressConfiguration : IEntityTypeConfiguration<NameAddress>
{
    public void Configure(EntityTypeBuilder<NameAddress> builder)
    {
        builder.ConfigureNameProfileItem("NameAddresses");
        builder.Property(x => x.AddressTypeId).IsRequired(false);
        builder.Property(x => x.FromDate).IsRequired(false);
        builder.Property(x => x.ToDate).IsRequired(false);

        builder.HasOne<Location>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.LocationId);
    }
}

internal sealed class NameEmailConfiguration : IEntityTypeConfiguration<NameEmail>
{
    public void Configure(EntityTypeBuilder<NameEmail> builder)
    {
        builder.ConfigureNameProfileItem("NameEmails");
        builder.Property(x => x.Address).HasMaxLength(254).IsRequired();
    }
}

internal sealed class NameEmployerConfiguration : IEntityTypeConfiguration<NameEmployer>
{
    public void Configure(EntityTypeBuilder<NameEmployer> builder)
    {
        builder.ConfigureNameProfileItem("NameEmployers");
        builder.Property(x => x.EmployerName).HasMaxLength(250).IsRequired();
        builder.Property(x => x.Occupation).HasMaxLength(100).IsRequired(false);
        builder.Property(x => x.FromDate).IsRequired(false);
        builder.Property(x => x.ToDate).IsRequired(false);

        builder.HasOne<Name>().WithMany().HasForeignKey(x => x.EmployerNameId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.EmployerNameId);
    }
}

/// <summary>An organization's contact (roadmap 1.13, D11): another name of the index in a fixed role.</summary>
internal sealed class NameOrganizationContactConfiguration : IEntityTypeConfiguration<NameOrganizationContact>
{
    public void Configure(EntityTypeBuilder<NameOrganizationContact> builder)
    {
        builder.ConfigureNameProfileItem("NameOrganizationContacts");
        builder.Property(x => x.ContactNameId).IsRequired();
        builder.Property(x => x.RoleCode).HasMaxLength(OrganizationContactRoles.MaxLength).IsRequired();
        builder.Property(x => x.FromDate).IsRequired(false);
        builder.Property(x => x.ToDate).IsRequired(false);
        builder.Property(x => x.Phone).HasMaxLength(NameOrganizationContact.PhoneMaxLength).IsRequired(false);
        builder.Property(x => x.ReviewedOn).IsRequired(false);
        builder.Property(x => x.RecordedByAgencyId).IsRequired();

        builder.HasOne<Name>().WithMany().HasForeignKey(x => x.ContactNameId).IsRequired().OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.ContactNameId);
    }
}

internal sealed class NameDescriptorEntryConfiguration : IEntityTypeConfiguration<NameDescriptorEntry>
{
    public void Configure(EntityTypeBuilder<NameDescriptorEntry> builder)
    {
        builder.ConfigureDatedHistoryEntry("NameDescriptorHistory");
        builder.Ignore(x => x.Descriptors);
        builder.Property(x => x.HeightInches).IsRequired(false);
        builder.Property(x => x.WeightLbs).IsRequired(false);
        builder.Property(x => x.HairColorId).IsRequired(false);
        builder.Property(x => x.EyeColorId).IsRequired(false);
        builder.Property(x => x.SkinToneId).IsRequired(false);
    }
}

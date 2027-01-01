using Modules.Records.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class NameConfiguration : IEntityTypeConfiguration<Name>
{
    public void Configure(EntityTypeBuilder<Name> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RecordNumber)
               .ValueGeneratedOnAdd()
               .UseIdentityByDefaultColumn()
               .HasIdentityOptions(startValue: 10000);

        builder.HasIndex(x => x.RecordNumber).IsUnique();

        builder.Property(x => x.NameType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.LastOrBusinessName).HasMaxLength(250).IsRequired();

        // Person-only — all nullable
        builder.Property(x => x.FirstName).HasMaxLength(100).IsRequired(false);
        builder.Property(x => x.MiddleName).HasMaxLength(100).IsRequired(false);
        builder.Property(x => x.SexId).IsRequired(false);
        builder.Property(x => x.RaceId).IsRequired(false);
        builder.Property(x => x.DateOfBirth).IsRequired(false);
        builder.Property(x => x.DriversLicenseNumber).HasMaxLength(50).IsRequired(false);
        builder.Property(x => x.DriversLicenseStateId).IsRequired(false);
        builder.Property(x => x.HeightInches).IsRequired(false);
        builder.Property(x => x.WeightLbs).IsRequired(false);
        builder.Property(x => x.HairColorId).IsRequired(false);
        builder.Property(x => x.EyeColorId).IsRequired(false);

        // Extended person-only fields
        builder.Property(x => x.SuffixId).IsRequired(false);
        builder.Property(x => x.PlaceOfBirth).HasMaxLength(100).IsRequired(false);
        builder.Property(x => x.FbiNumber).HasMaxLength(20).IsRequired(false);
        builder.Property(x => x.LocalNumber).HasMaxLength(20).IsRequired(false);
        builder.Property(x => x.PrimaryPhone).HasMaxLength(25).IsRequired(false);
        builder.Property(x => x.PrimaryPhoneExtension).HasMaxLength(10).IsRequired(false);
        builder.Property(x => x.WorkPhone).HasMaxLength(25).IsRequired(false);
        builder.Property(x => x.WorkPhoneExtension).HasMaxLength(10).IsRequired(false);
        builder.Property(x => x.OtherPhone).HasMaxLength(25).IsRequired(false);
        builder.Property(x => x.OtherPhoneExtension).HasMaxLength(10).IsRequired(false);
        builder.Property(x => x.SocialSecurityNumber).HasMaxLength(11).IsRequired(false);
        builder.Property(x => x.IsCitizen).HasDefaultValue(false);
        builder.Property(x => x.DeceasedDate).IsRequired(false);
        builder.Property(x => x.PrimaryLocationId).IsRequired(false);
        builder.Property(x => x.SecondaryLocationId).IsRequired(false);

        // Master name index detail (LEITSC section 2)
        builder.Property(x => x.EthnicityId).IsRequired(false);
        builder.Property(x => x.SkinToneId).IsRequired(false);
        builder.Property(x => x.IsUnidentified).HasDefaultValue(false);
        builder.Property(x => x.FingerprintClassification).HasMaxLength(Name.FingerprintClassificationMaxLength).IsRequired(false);
        builder.Property(x => x.ModusOperandi).HasMaxLength(Name.ModusOperandiMaxLength).IsRequired(false);

        // Organization-only (roadmap 1.13, D2, D5): a fixed code, null for "type not recorded", and a calendar date.
        builder.Property(x => x.OrganizationTypeCode).HasMaxLength(OrganizationTypes.MaxLength).IsRequired(false);
        builder.Property(x => x.ClosedOn).IsRequired(false);

        builder.Ignore(x => x.CurrentDescriptors);
        builder.Ignore(x => x.DescriptorTimeline);
        builder.Ignore(x => x.HistoryOrigins);

        // A name retired by a merge points at the record it was merged into (2c). A name is hard-deleted
        // only by a court order (1.20 PR 4b), with every name merged into it, so the reference cannot dangle. It has no foreign key: adding one to
        // the existing Names table would make SQLite rebuild the table on upgrade.
        builder.Property(x => x.MergedIntoNameId).IsRequired(false);
        builder.Property(x => x.MergedAtUtc).IsRequired(false);
        builder.Ignore(x => x.IsRetired);
        builder.HasIndex(x => x.MergedIntoNameId);

        // Repeating detail and descriptor history are child rows reached through the name, which
        // carries the jurisdiction and soft-delete filters; they have none of their own.
        builder.HasMany(x => x.Aliases).WithOne().HasForeignKey(x => x.NameId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.AdditionalDatesOfBirth).WithOne().HasForeignKey(x => x.NameId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Identifiers).WithOne().HasForeignKey(x => x.NameId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.ScarsMarksTattoos).WithOne().HasForeignKey(x => x.NameId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Addresses).WithOne().HasForeignKey(x => x.NameId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Emails).WithOne().HasForeignKey(x => x.NameId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Employers).WithOne().HasForeignKey(x => x.NameId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.OrganizationContacts).WithOne().HasForeignKey(x => x.NameId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.DescriptorHistory).WithOne().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Cascade);

        foreach (var navigation in new[]
                 {
                     nameof(Name.Aliases), nameof(Name.AdditionalDatesOfBirth), nameof(Name.Identifiers),
                     nameof(Name.ScarsMarksTattoos), nameof(Name.Addresses), nameof(Name.Emails),
                     nameof(Name.Employers), nameof(Name.OrganizationContacts), nameof(Name.DescriptorHistory)
                 })
        {
            builder.Navigation(navigation).UsePropertyAccessMode(PropertyAccessMode.Field);
        }
    }
}

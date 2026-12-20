using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class NameMatchKeyReadModelConfiguration : IEntityTypeConfiguration<NameMatchKeyReadModel>
{
    public void Configure(EntityTypeBuilder<NameMatchKeyReadModel> builder)
    {
        builder.ToTable("NameMatchKeyReadModels");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        // Same lengths as the Name columns the keys are derived from (see NameConfiguration).
        builder.Property(x => x.KeySource).HasMaxLength(20).IsRequired();
        builder.Property(x => x.NameType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.LastNameKey).HasMaxLength(250).IsRequired();
        builder.Property(x => x.LastNameSoundex).HasMaxLength(4).IsRequired();
        builder.Property(x => x.FirstNameKey).HasMaxLength(100).IsRequired(false);
        builder.Property(x => x.FirstNameSoundex).HasMaxLength(4).IsRequired(false);
        builder.Property(x => x.DriversLicenseKey).HasMaxLength(50).IsRequired(false);
        builder.Property(x => x.FbiNumberKey).HasMaxLength(20).IsRequired(false);
        // Same lengths as NameIdentifier.Value and IssuingAuthority.
        builder.Property(x => x.StateIdKey).HasMaxLength(50).IsRequired(false);
        builder.Property(x => x.StateIdIssuerKey).HasMaxLength(50).IsRequired(false);
        // Roadmap 1.13 (D10): an organization's identifier ("FEIN:" and the 50 letters and digits of NameIdentifier.Value at
        // most) and its issuer, and a premises location with the date the organization left it.
        builder.Property(x => x.OrganizationIdentifierKey).HasMaxLength(70).IsRequired(false);
        builder.Property(x => x.OrganizationIdentifierIssuerKey).HasMaxLength(50).IsRequired(false);
        builder.Property(x => x.PremisesLocationId).IsRequired(false);
        builder.Property(x => x.PremisesToDate).IsRequired(false);

        // An alias or another date of birth repeats surname forms, so the detail row is part of the key.
        builder.HasIndex(x => new { x.NameId, x.KeySource, x.SourceItemId, x.LastNameKey }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.NameType, x.LastNameKey, x.FirstNameKey });
        builder.HasIndex(x => new { x.JurisdictionId, x.NameType, x.LastNameSoundex, x.FirstNameSoundex });
        builder.HasIndex(x => new { x.JurisdictionId, x.NameType, x.FirstNameKey });
        builder.HasIndex(x => new { x.JurisdictionId, x.DriversLicenseKey });
        builder.HasIndex(x => new { x.JurisdictionId, x.FbiNumberKey });
        builder.HasIndex(x => new { x.JurisdictionId, x.StateIdKey });
        builder.HasIndex(x => new { x.JurisdictionId, x.OrganizationIdentifierKey });

        // Roadmap 1.14 (D11, A3): a name word is the start of a key, and the B-tree above serves a prefix only under the
        // C collation (production's is ICU en-US); a trigram index serves LIKE 'KEY%' and '%KEY%' alike. A date typed
        // alone, and a first name's Soundex without a last name's, each need an index of their own.
        builder.HasIndex(x => x.LastNameKey).HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(x => x.FirstNameKey).HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(x => new { x.JurisdictionId, x.DateOfBirth });
        builder.HasIndex(x => new { x.JurisdictionId, x.NameType, x.FirstNameSoundex });
    }
}

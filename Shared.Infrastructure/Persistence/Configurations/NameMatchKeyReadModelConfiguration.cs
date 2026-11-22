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

        builder.HasIndex(x => new { x.NameId, x.KeySource, x.LastNameKey }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.NameType, x.LastNameKey, x.FirstNameKey });
        builder.HasIndex(x => new { x.JurisdictionId, x.NameType, x.LastNameSoundex, x.FirstNameSoundex });
        builder.HasIndex(x => new { x.JurisdictionId, x.NameType, x.FirstNameKey });
        builder.HasIndex(x => new { x.JurisdictionId, x.DriversLicenseKey });
        builder.HasIndex(x => new { x.JurisdictionId, x.FbiNumberKey });
    }
}

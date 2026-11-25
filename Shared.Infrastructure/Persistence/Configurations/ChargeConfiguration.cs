using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class ChargeConfiguration : IEntityTypeConfiguration<Charge>
{
    public void Configure(EntityTypeBuilder<Charge> builder)
    {
        builder.HasKey(x => x.Id);

        // USPS code. Required, with no default in the model, so a row can never be saved without the state
        // whose law it follows (the migration that added it backfilled existing rows).
        builder.Property(x => x.State)
               .HasMaxLength(2)
               .IsRequired();

        builder.Property(x => x.OffenseName)
               .HasMaxLength(200)
               .IsRequired();

        builder.Property(x => x.UcrCategory)
               .HasMaxLength(50)
               .IsRequired();

        builder.Property(x => x.NibrsGroup)
               .HasMaxLength(50)
               .IsRequired();

        builder.Property(x => x.CrimeAgainst)
               .HasMaxLength(50)
               .IsRequired();

        builder.Property(x => x.UcrCode)
               .HasMaxLength(50)
               .IsRequired();

        builder.Property(x => x.ChargeLevel)
               .HasMaxLength(50)
               .IsRequired();

        builder.Property(x => x.StateClass)
               .HasMaxLength(50)
               .IsRequired(false);

        builder.Property(x => x.OffenseLevel)
               .HasConversion<string>()
               .HasMaxLength(30)
               .IsRequired(false);

        builder.Property(x => x.StatuteCode)
               .HasMaxLength(10)
               .IsRequired(false);

        builder.Property(x => x.StatuteCitation)
               .HasMaxLength(50)
               .IsRequired(false);

        builder.Property(x => x.DpsOffenseCode)
               .HasMaxLength(Charge.DpsOffenseCodeLength)
               .IsRequired(false);

        builder.Property(x => x.EffectiveFrom).IsRequired(false);
        builder.Property(x => x.EffectiveTo).IsRequired(false);
        builder.Property(x => x.DpsListVersion).IsRequired(false);

        builder.Property(x => x.NibrsMappingKind)
               .HasConversion<string>()
               .HasMaxLength(30)
               .IsRequired(false);

        builder.Property(x => x.NibrsCandidateCodes)
               .HasMaxLength(100)
               .IsRequired(false);

        builder.Property(x => x.NibrsMappingText)
               .HasMaxLength(200)
               .IsRequired(false);

        builder.Ignore(x => x.IsAgencyDefined);
        builder.Ignore(x => x.NibrsCandidates);

        builder.HasIndex(x => x.IsActive);

        // Agency-defined rows are unique on state, NIBRS code and name: an agency that changed state can add its new
        // state's row beside the old state's. DPS list rows repeat literals
        // (and often have several NIBRS candidates), so they are keyed on DPS code and effective date instead.
        // Both providers support partial indexes; the filters use bracket quoting, which SQLite accepts.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.State, x.UcrCode, x.OffenseName })
               .IsUnique()
               .HasFilter("[DpsListVersion] IS NULL");

        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.DpsOffenseCode, x.EffectiveFrom })
               .IsUnique()
               .HasFilter("[DpsListVersion] IS NOT NULL");

        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.StatuteCode, x.StatuteCitation });
    }
}

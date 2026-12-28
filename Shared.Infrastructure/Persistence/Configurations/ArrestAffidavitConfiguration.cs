using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// An arrest's probable cause affidavits (post-MVP item 12, PR 2): one row beside the narrative that holds the statement. It goes
/// when the arrest does.
/// </summary>
internal sealed class ArrestAffidavitConfiguration : IEntityTypeConfiguration<ArrestAffidavit>
{
    public void Configure(EntityTypeBuilder<ArrestAffidavit> builder)
    {
        builder.ToTable("ArrestAffidavits");
        builder.HasKey(x => x.Id);
        // 36 characters and a comma for each charge line: room for more lines than an arrest has.
        builder.Property(x => x.ChargeLineIds).HasMaxLength(4000).IsRequired();
        builder.Property(x => x.Form).HasMaxLength(AffidavitForms.MaxLength);
        builder.Property(x => x.SignedHow).HasMaxLength(AffidavitSignings.MaxLength);
        builder.Property(x => x.SwornForm).HasMaxLength(AffidavitForms.MaxLength);
        builder.Property(x => x.OathGiverName).HasMaxLength(ArrestAffidavit.MaxNameLength);
        builder.Property(x => x.OathGiverTitle).HasMaxLength(ArrestAffidavit.MaxTitleLength);
        builder.Property(x => x.DeclarationCounty).HasMaxLength(ArrestAffidavit.MaxCountyLength);
        builder.Property(x => x.FirstOathGiverName).HasMaxLength(ArrestAffidavit.MaxNameLength);
        builder.Property(x => x.FirstOathGiverTitle).HasMaxLength(ArrestAffidavit.MaxTitleLength);
        builder.Property(x => x.FirstDeclarationCounty).HasMaxLength(ArrestAffidavit.MaxCountyLength);
        builder.Property(x => x.AffiantName).HasMaxLength(ArrestAffidavit.MaxNameLength);
        builder.Property(x => x.AffiantBadge).HasMaxLength(ArrestAffidavit.MaxNameLength);
        builder.Property(x => x.CorrectionReason).HasMaxLength(ArrestAffidavit.MaxReasonLength);
        builder.Ignore(x => x.IsSworn);
        builder.Ignore(x => x.ChargeLines);

        builder.HasIndex(x => new { x.ArrestId, x.Number }).IsUnique();
        // One narrative is one affidavit, and stays it.
        builder.HasIndex(x => x.NarrativeId).IsUnique();

        builder.HasOne<Arrest>().WithMany().HasForeignKey(x => x.ArrestId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>The kept PDF of one print of an affidavit: written once, never changed, deleted when another print is the signed one.</summary>
internal sealed class ArrestAffidavitFileConfiguration : IEntityTypeConfiguration<ArrestAffidavitFile>
{
    public void Configure(EntityTypeBuilder<ArrestAffidavitFile> builder)
    {
        builder.ToTable("ArrestAffidavitFiles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.OutputNumber).HasMaxLength(ArrestAffidavitFile.MaxOutputNumberLength).IsRequired();
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired();
        builder.Property(x => x.StatementFingerprint).HasMaxLength(64).IsRequired();
        builder.Property(x => x.PlacesFingerprint).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Form).HasMaxLength(AffidavitForms.MaxLength).IsRequired();
        builder.Property(x => x.AffiantName).HasMaxLength(ArrestAffidavit.MaxNameLength).IsRequired();
        builder.Property(x => x.AffiantBadge).HasMaxLength(ArrestAffidavit.MaxNameLength);

        builder.HasIndex(x => x.AffidavitId);
        builder.HasIndex(x => x.OutputId).IsUnique();

        builder.HasOne<ArrestAffidavit>().WithMany().HasForeignKey(x => x.AffidavitId).OnDelete(DeleteBehavior.Cascade);
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>Letters to a records request's requester (roadmap 3.4): one row per letter, numbered within its request.</summary>
public sealed class ReleaseLetterConfiguration : IEntityTypeConfiguration<ReleaseLetter>
{
    public void Configure(EntityTypeBuilder<ReleaseLetter> builder)
    {
        builder.ToTable("ReleaseLetters");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.RecipientName).HasMaxLength(ReleaseLetters.RecipientMaxLength).IsRequired();
        builder.Property(x => x.Address).HasMaxLength(ReleaseLetters.AddressMaxLength);
        builder.Property(x => x.About).HasMaxLength(ReleaseLetters.AboutMaxLength);
        builder.Property(x => x.Body).HasMaxLength(ReleaseLetters.BodyMaxLength);
        builder.Property(x => x.Unavailability).HasMaxLength(20);
        builder.Property(x => x.Determination).HasMaxLength(ReleaseLetters.DeterminationMaxLength);
        builder.Property(x => x.SignerName).HasMaxLength(ReleaseLetters.SignerMaxLength);
        builder.Property(x => x.SignerTitle).HasMaxLength(ReleaseLetters.SignerMaxLength);
        builder.Property(x => x.Opening).HasMaxLength(ReleaseLetters.WordingMaxLength);
        builder.Property(x => x.Closing).HasMaxLength(ReleaseLetters.WordingMaxLength);
        builder.Property(x => x.OutputNumber).HasMaxLength(20);
        builder.Property(x => x.ContentSha256).HasMaxLength(64);
        builder.Property(x => x.TypedSha256).HasMaxLength(64);
        builder.Property(x => x.DrawnForState).HasMaxLength(2);
        builder.Property(x => x.SentMethod).HasMaxLength(20);
        builder.Property(x => x.CertifiedMailNumber).HasMaxLength(ReleaseLetters.CertifiedNumberMaxLength);
        builder.Property(x => x.DiscardReason).HasMaxLength(ReleaseLetters.ReasonMaxLength);
        builder.Ignore(x => x.IsDraft);
        builder.Ignore(x => x.IsFinal);
        builder.Ignore(x => x.IsSent);
        builder.Ignore(x => x.TypedParagraph);
        builder.Ignore(x => x.TextIsAsFinal);

        builder.HasIndex(x => new { x.RequestId, x.Sequence }).IsUnique();
        // The queue's "not sent" mark: an agency's final letters that have not gone out.
        builder.HasIndex(x => new { x.AgencyId, x.Status });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>The stored file of a final letter: written once, never changed.</summary>
public sealed class ReleaseLetterFileConfiguration : IEntityTypeConfiguration<ReleaseLetterFile>
{
    public void Configure(EntityTypeBuilder<ReleaseLetterFile> builder)
    {
        builder.ToTable("ReleaseLetterFiles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => x.LetterId).IsUnique();
    }
}

/// <summary>An agency's own wording of a kind of letter: at most one row per agency and kind.</summary>
public sealed class ReleaseLetterWordingConfiguration : IEntityTypeConfiguration<ReleaseLetterWording>
{
    public void Configure(EntityTypeBuilder<ReleaseLetterWording> builder)
    {
        builder.ToTable("ReleaseLetterWordings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Opening).HasMaxLength(ReleaseLetters.WordingMaxLength);
        builder.Property(x => x.Closing).HasMaxLength(ReleaseLetters.WordingMaxLength);
        builder.Property(x => x.ReviewedFingerprint).HasMaxLength(64);

        builder.HasIndex(x => new { x.AgencyId, x.Kind }).IsUnique();

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

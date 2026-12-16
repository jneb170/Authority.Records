using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// Files on records (roadmap 1.8, D4 and "Data and migrations"). The owner is polymorphic (<c>OwnerType</c>,
/// <c>OwnerId</c>), as a narrative link's or a mugshot link's is, so there is no foreign key to it. A sequence is unique per
/// agency and owner, removed attachments included, so a reference ("INC-A3") is never reused; a record's list reads the
/// filtered index of the attachments not removed.
/// </summary>
internal sealed class AttachmentConfiguration : IEntityTypeConfiguration<Attachment>
{
    public void Configure(EntityTypeBuilder<Attachment> builder)
    {
        builder.ToTable("Attachments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.OwnerType).HasMaxLength(Attachment.OwnerTypeMaxLength).IsRequired();
        builder.Property(x => x.TypeCode).HasMaxLength(Attachment.TypeCodeMaxLength);
        builder.Property(x => x.Title).HasMaxLength(Attachment.TitleMaxLength).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(Attachment.DescriptionMaxLength);
        builder.Property(x => x.OriginalFileName).HasMaxLength(Attachment.OriginalFileNameMaxLength).IsRequired();
        builder.Property(x => x.FileKind).HasMaxLength(Attachment.FileKindMaxLength).IsRequired();
        builder.Property(x => x.ContentType).HasMaxLength(Attachment.ContentTypeMaxLength).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(Attachment.Sha256Length).IsRequired();
        builder.Property(x => x.StorageKey).HasMaxLength(Attachment.StorageKeyMaxLength).IsRequired();
        builder.Property(x => x.ScanStatus).HasMaxLength(Attachment.ScanStatusMaxLength).IsRequired();
        builder.Property(x => x.PreviousReference).HasMaxLength(Attachment.PreviousReferenceMaxLength);
        builder.Property(x => x.RemovedReason).HasMaxLength(Attachment.RemovedReasonMaxLength);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();

        // The reference "INC-A3" is the agency's sequence on the owner: never two the same, never reused.
        builder.HasIndex(x => new { x.AgencyId, x.OwnerType, x.OwnerId, x.Sequence }).IsUnique();

        // A record's attachments, removed ones left out (PostgreSQL SQL, which SQLite, the tests' database, reads too).
        builder.HasIndex(x => new { x.AgencyId, x.OwnerType, x.OwnerId })
               .HasFilter("\"IsDeleted\" = false")
               .HasDatabaseName("IX_Attachments_AgencyId_OwnerType_OwnerId_NotRemoved");

        // One file, one row: the store key holds the attachment's id.
        builder.HasIndex(x => x.StorageKey).IsUnique();
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The agency's evidence storage locations (roadmap 1.11, D10): a tree, codes unique in the agency.</summary>
internal sealed class EvidenceStorageLocationConfiguration : IEntityTypeConfiguration<EvidenceStorageLocation>
{
    public void Configure(EntityTypeBuilder<EvidenceStorageLocation> builder)
    {
        builder.ToTable("EvidenceStorageLocations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Code).HasMaxLength(EvidenceStorageLocation.CodeMaxLength).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(EvidenceStorageLocation.NameMaxLength).IsRequired();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Address).HasMaxLength(EvidenceStorageLocation.AddressMaxLength);
        builder.Property(x => x.Path).HasMaxLength(EvidenceStorageLocation.PathMaxLength).IsRequired();
        builder.Property(x => x.RowVersion).IsConcurrencyToken();
        builder.Ignore(x => x.Depth);
        builder.Ignore(x => x.LabelBarcode);

        // A code names one location of the agency, active or not, so a label never scans as two places. Codes are stored
        // upper-cased, so the index is unique in any letter case.
        builder.HasIndex(x => new { x.AgencyId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.ParentId });
        builder.HasIndex(x => x.Path);
    }
}

/// <summary>
/// The agency's evidence items (roadmap 1.11, D1, D3, D25): enums by name, the tag unique in the agency for ever, at most one
/// active item per property item in the agency, the intake copy in the item's own row (<c>IntakeCopy_*</c> columns), and the row
/// version as concurrency token (D9). Never deleted (<c>EvidenceAppendOnlyGuard</c>).
/// </summary>
internal sealed class EvidenceItemConfiguration : IEntityTypeConfiguration<EvidenceItem>
{
    public void Configure(EntityTypeBuilder<EvidenceItem> builder)
    {
        builder.ToTable("EvidenceItems");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RowVersion).IsConcurrencyToken();

        builder.Property(x => x.TagNumber).HasMaxLength(EvidenceTags.MaxLength).IsRequired();
        builder.Property(x => x.OwnerType).HasMaxLength(EvidenceItem.OwnerTypeMaxLength).IsRequired();
        builder.Property(x => x.CustodyReason).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.CategoryCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength).IsRequired();
        builder.Property(x => x.RetentionClass).HasMaxLength(20).IsRequired();
        builder.Property(x => x.SeizureBasis).HasConversion<string>().HasMaxLength(20);

        builder.Property(x => x.PackagingCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.SealNumber).HasMaxLength(EvidencePackage.SealNumberMaxLength);
        builder.Property(x => x.CurrencyAmount).HasPrecision(10, EvidencePackage.CurrencyScale);
        builder.Property(x => x.GrossWeight).HasPrecision(12, EvidencePackage.WeightScale);
        builder.Property(x => x.WeightUnit).HasMaxLength(2);
        builder.Property(x => x.Notes).HasMaxLength(EvidenceItem.NotesMaxLength);

        builder.Property(x => x.SubmittedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();
        builder.Property(x => x.SubmittedByNumber).HasMaxLength(EvidenceCustodyEvent.NumberMaxLength);

        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.LocationPath).HasMaxLength(EvidenceCustodyEvent.PathMaxLength);
        builder.Property(x => x.HolderUserName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.HolderUserNumber).HasMaxLength(EvidenceCustodyEvent.NumberMaxLength);
        builder.Property(x => x.HolderPartyCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.HolderPartyPersonName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.HolderPartyPersonNumber).HasMaxLength(EvidenceCustodyEvent.NumberMaxLength);
        builder.Property(x => x.DisposedKind).HasMaxLength(30);

        builder.Ignore(x => x.State);
        builder.Ignore(x => x.Package);
        builder.Ignore(x => x.Classification);

        // The item as the report described it at intake (D4), in the item's own row.
        builder.OwnsOne(x => x.IntakeCopy, s =>
        {
            s.Property(p => p.PropertyDescriptionCode).HasMaxLength(PropertyItem.CodeMaxLength);
            s.Property(p => p.ArticleTypeCode).HasMaxLength(PropertyItem.CodeMaxLength);
            s.Property(p => p.Make).HasMaxLength(PropertyItem.MakeMaxLength);
            s.Property(p => p.Model).HasMaxLength(PropertyItem.ModelMaxLength);
            s.Property(p => p.SerialNumberState).HasMaxLength(10);
            s.Property(p => p.SerialNumber).HasMaxLength(PropertyItem.SerialNumberMaxLength);
            s.Property(p => p.SerialNumberAsMarked).HasMaxLength(PropertyItem.SerialNumberAsMarkedMaxLength);
            s.Property(p => p.OwnerAppliedNumber).HasMaxLength(PropertyItem.SerialNumberMaxLength);
            s.Property(p => p.OwnerAppliedNumberAsMarked).HasMaxLength(PropertyItem.SerialNumberAsMarkedMaxLength);
            s.Property(p => p.Color).HasMaxLength(PropertyItem.ColorMaxLength);
            s.Property(p => p.Size).HasMaxLength(PropertyItem.SizeMaxLength);
            s.Property(p => p.Description).HasMaxLength(PropertyItem.DescriptionMaxLength);
            s.Property(p => p.GunTypeCode).HasMaxLength(PropertyItem.CodeMaxLength);
            s.Property(p => p.GunMakeCode).HasMaxLength(PropertyItem.CodeMaxLength);
            s.Property(p => p.Caliber).HasMaxLength(PropertyItem.CaliberMaxLength);
            s.Property(p => p.BarrelLength).HasPrecision(4, 1);
        });
        builder.Navigation(x => x.IntakeCopy).IsRequired();

        builder.HasOne<PropertyItem>().WithMany().HasForeignKey(x => x.PropertyItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EvidenceStorageLocation>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);

        // D3: a tag names one item of the agency for ever, whichever source it came from; a disposed item's is never reused.
        builder.HasIndex(x => new { x.AgencyId, x.TagNumber }).IsUnique();
        // D1: at most one active evidence item of an agency per property item. Status is stored as text.
        builder.HasIndex(x => new { x.AgencyId, x.PropertyItemId })
            .IsUnique()
            .HasFilter("\"Status\" <> 'Disposed'")
            .HasDatabaseName("IX_EvidenceItems_AgencyId_PropertyItemId_Active");
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.Status });
        builder.HasIndex(x => new { x.OwnerType, x.OwnerId });
        builder.HasIndex(x => x.HolderUserId);
        builder.HasIndex(x => x.PendingReceiverUserId);
        builder.HasIndex(x => x.PendingWitnessUserId);
    }
}

/// <summary>
/// An evidence item's chain of custody (roadmap 1.11, D6): insert-only rows, one sequence per item, flat columns (no owned types,
/// so a row reads back exactly as written). Not an aggregate: the jurisdiction and agency filters are added by hand in the
/// context.
/// </summary>
internal sealed class EvidenceCustodyEventConfiguration : IEntityTypeConfiguration<EvidenceCustodyEvent>
{
    public void Configure(EntityTypeBuilder<EvidenceCustodyEvent> builder)
    {
        builder.ToTable("EvidenceCustodyEvents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30).IsRequired();

        builder.Property(x => x.RecordedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();
        builder.Property(x => x.RecordedByNumber).HasMaxLength(EvidenceCustodyEvent.NumberMaxLength);
        builder.Property(x => x.FromLocationPath).HasMaxLength(EvidenceCustodyEvent.PathMaxLength);
        builder.Property(x => x.FromUserName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.FromUserNumber).HasMaxLength(EvidenceCustodyEvent.NumberMaxLength);
        builder.Property(x => x.FromPartyCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.FromPartyPersonName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.FromPartyPersonNumber).HasMaxLength(EvidenceCustodyEvent.NumberMaxLength);
        builder.Property(x => x.ToLocationPath).HasMaxLength(EvidenceCustodyEvent.PathMaxLength);
        builder.Property(x => x.ToUserName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.ToUserNumber).HasMaxLength(EvidenceCustodyEvent.NumberMaxLength);
        builder.Property(x => x.ToPartyCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.ToPartyPersonName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.ToPartyPersonNumber).HasMaxLength(EvidenceCustodyEvent.NumberMaxLength);
        builder.Property(x => x.PurposeCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.ExternalReference).HasMaxLength(EvidenceCustodyEvent.ExternalReferenceMaxLength);

        builder.Property(x => x.OldPackagingCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.NewPackagingCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.OldSealNumber).HasMaxLength(EvidencePackage.SealNumberMaxLength);
        builder.Property(x => x.NewSealNumber).HasMaxLength(EvidencePackage.SealNumberMaxLength);
        builder.Property(x => x.OldCurrencyAmount).HasPrecision(10, EvidencePackage.CurrencyScale);
        builder.Property(x => x.NewCurrencyAmount).HasPrecision(10, EvidencePackage.CurrencyScale);
        builder.Property(x => x.OldGrossWeight).HasPrecision(12, EvidencePackage.WeightScale);
        builder.Property(x => x.NewGrossWeight).HasPrecision(12, EvidencePackage.WeightScale);
        builder.Property(x => x.OldWeightUnit).HasMaxLength(2);
        builder.Property(x => x.NewWeightUnit).HasMaxLength(2);

        builder.Property(x => x.OldCustodyReason).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.NewCustodyReason).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.OldCategoryCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.NewCategoryCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.OldRetentionClass).HasMaxLength(20);
        builder.Property(x => x.NewRetentionClass).HasMaxLength(20);
        builder.Property(x => x.OldSeizureBasis).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.NewSeizureBasis).HasConversion<string>().HasMaxLength(20);

        builder.Property(x => x.WitnessName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.WitnessNumber).HasMaxLength(EvidenceCustodyEvent.NumberMaxLength);
        builder.Property(x => x.Reason).HasMaxLength(EvidenceCustodyEvent.ReasonMaxLength);
        builder.Property(x => x.DestructionMethodCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.Attestations).HasMaxLength(EvidenceAttestations.MaxLength);
        builder.Ignore(x => x.Attested);
        builder.Property(x => x.RecipientName).HasMaxLength(EvidenceDispositionTermsVersion.RecipientNameMaxLength);
        builder.Property(x => x.ReceivedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.IdentificationSeen).HasConversion<string>().HasMaxLength(30);

        builder.Ignore(x => x.From);
        builder.Ignore(x => x.To);
        builder.Ignore(x => x.OldPackage);
        builder.Ignore(x => x.NewPackage);
        builder.Ignore(x => x.OldClassification);
        builder.Ignore(x => x.NewClassification);
        builder.Ignore(x => x.Witness);
        builder.Ignore(x => x.RecordedBy);

        builder.HasOne<EvidenceItem>().WithMany().HasForeignKey(x => x.EvidenceItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EvidenceDispositionRequest>().WithMany().HasForeignKey(x => x.DispositionRequestId).OnDelete(DeleteBehavior.Restrict);

        // D9: one event per sequence number of an item, so of two acts at once one fails.
        builder.HasIndex(x => new { x.EvidenceItemId, x.Sequence }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
        builder.HasIndex(x => x.RecordedByUserId);
    }
}

/// <summary>
/// The agency's inventories and audits (roadmap 1.11, D19): enums by name, a record number, and the row version as concurrency
/// token, which every scan, completion and cancellation moves. Never deleted (<c>EvidenceAppendOnlyGuard</c>).
/// </summary>
internal sealed class EvidenceInventoryConfiguration : IEntityTypeConfiguration<EvidenceInventory>
{
    public void Configure(EntityTypeBuilder<EvidenceInventory> builder)
    {
        builder.ToTable("EvidenceInventories");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RowVersion).IsConcurrencyToken();
        builder.Property(x => x.RecordNumber)
               .ValueGeneratedOnAdd()
               .UseIdentityByDefaultColumn()
               .HasIdentityOptions(startValue: 80000);
        builder.HasIndex(x => x.RecordNumber).IsUnique();

        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.LocationPath).HasMaxLength(EvidenceCustodyEvent.PathMaxLength).IsRequired();
        builder.Property(x => x.SubtreePath).HasMaxLength(EvidenceStorageLocation.PathMaxLength).IsRequired();
        builder.Property(x => x.OpenedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();
        builder.Property(x => x.ConductorName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();
        builder.Property(x => x.WitnessName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.ClosedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.CancelReason).HasMaxLength(EvidenceInventory.ReasonMaxLength);

        builder.HasOne<EvidenceStorageLocation>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.AgencyId, x.Status });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.OpenedAtUtc });
    }
}

/// <summary>
/// The lines of a count (roadmap 1.11, D19): insert-only rows, one sequence per count, flat columns. Not an aggregate: the
/// jurisdiction and agency filters are added by hand in the context.
/// </summary>
internal sealed class EvidenceInventoryLineConfiguration : IEntityTypeConfiguration<EvidenceInventoryLine>
{
    public void Configure(EntityTypeBuilder<EvidenceInventoryLine> builder)
    {
        builder.ToTable("EvidenceInventoryLines");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Result).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.TagNumber).HasMaxLength(EvidenceTags.MaxLength).IsRequired();
        builder.Property(x => x.ItemStatus).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ItemLocationPath).HasMaxLength(EvidenceCustodyEvent.PathMaxLength);
        builder.Property(x => x.ScannedLocationPath).HasMaxLength(EvidenceCustodyEvent.PathMaxLength);
        builder.Property(x => x.RecordedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();

        builder.HasOne<EvidenceInventory>().WithMany().HasForeignKey(x => x.EvidenceInventoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EvidenceItem>().WithMany().HasForeignKey(x => x.EvidenceItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EvidenceStorageLocation>().WithMany().HasForeignKey(x => x.ItemLocationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EvidenceStorageLocation>().WithMany().HasForeignKey(x => x.ScannedLocationId).OnDelete(DeleteBehavior.Restrict);

        // One line per sequence number of a count, so of two scans at once one fails.
        builder.HasIndex(x => new { x.EvidenceInventoryId, x.Sequence }).IsUnique();
        // A tag's outcome is its last line's.
        builder.HasIndex(x => new { x.EvidenceInventoryId, x.TagNumber, x.Sequence });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

/// <summary>
/// The recordings in other systems that incidents name (roadmap 1.11, D22): one row each, withdrawn with a reason, never edited. At
/// most one in force per incident, system and id, so a form sent twice records one.
/// </summary>
internal sealed class DigitalEvidenceReferenceConfiguration : IEntityTypeConfiguration<DigitalEvidenceReference>
{
    /// <summary>The filter of the one-in-force index, in PostgreSQL SQL, which SQLite (the tests) reads too.</summary>
    public const string InForceFilter = "\"WithdrawnAtUtc\" IS NULL";

    public void Configure(EntityTypeBuilder<DigitalEvidenceReference> builder)
    {
        builder.ToTable("DigitalEvidenceReferences");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
        builder.Property(x => x.SystemCode).HasMaxLength(DigitalEvidenceReference.CodeMaxLength).IsRequired();
        builder.Property(x => x.ExternalId).HasMaxLength(DigitalEvidenceReference.ExternalIdMaxLength).IsRequired();
        builder.Property(x => x.CategoryCode).HasMaxLength(DigitalEvidenceReference.CodeMaxLength).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(DigitalEvidenceReference.Sha256Length);
        builder.Property(x => x.WithdrawalReason).HasMaxLength(DigitalEvidenceReference.ReasonMaxLength);
        builder.Ignore(x => x.IsWithdrawn);

        builder.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.AgencyId, x.IncidentId });
        builder.HasIndex(x => new { x.IncidentId, x.SystemCode, x.ExternalId }).IsUnique().HasFilter(InForceFilter);
    }
}

/// <summary>
/// The holds people place on evidence (roadmap 1.11, D11): insert-only rows (D6), each on one item or on one report.
/// </summary>
internal sealed class EvidenceHoldConfiguration : IEntityTypeConfiguration<EvidenceHold>
{
    public void Configure(EntityTypeBuilder<EvidenceHold> builder)
    {
        builder.ToTable("EvidenceHolds", t => t.HasCheckConstraint("CK_EvidenceHolds_ItemOrReport",
            "(\"EvidenceItemId\" IS NOT NULL AND \"OwnerType\" IS NULL AND \"OwnerId\" IS NULL) OR "
            + "(\"EvidenceItemId\" IS NULL AND \"OwnerType\" IS NOT NULL AND \"OwnerId\" IS NOT NULL)"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
        builder.Property(x => x.OwnerType).HasMaxLength(20);
        builder.Property(x => x.Reason).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.Court).HasMaxLength(EvidenceHold.CourtMaxLength);
        builder.Property(x => x.OrderNumber).HasMaxLength(EvidenceHold.NumberMaxLength);
        builder.Property(x => x.Note).HasMaxLength(EvidenceHold.NoteMaxLength);
        builder.Property(x => x.PlacedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();

        builder.HasOne<EvidenceItem>().WithMany().HasForeignKey(x => x.EvidenceItemId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.AgencyId, x.OwnerId });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

/// <summary>
/// How holds ended (roadmap 1.11, D11): insert-only rows (D6). A hold is lifted at most once; a derived hold's release names its
/// report.
/// </summary>
internal sealed class EvidenceHoldReleaseConfiguration : IEntityTypeConfiguration<EvidenceHoldRelease>
{
    public void Configure(EntityTypeBuilder<EvidenceHoldRelease> builder)
    {
        builder.ToTable("EvidenceHoldReleases", t =>
        {
            t.HasCheckConstraint("CK_EvidenceHoldReleases_HoldOrReport",
                "(\"EvidenceHoldId\" IS NOT NULL AND \"OwnerType\" IS NULL AND \"OwnerId\" IS NULL) OR "
                + "(\"EvidenceHoldId\" IS NULL AND \"OwnerType\" IS NOT NULL AND \"OwnerId\" IS NOT NULL)");
            t.HasCheckConstraint("CK_EvidenceHoldReleases_ItemOfALink", "(\"EvidenceItemId\" IS NOT NULL) = (\"Kind\" = 'LinkEnded')");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.OwnerType).HasMaxLength(20);
        builder.Property(x => x.Court).HasMaxLength(EvidenceHold.CourtMaxLength);
        builder.Property(x => x.Reference).HasMaxLength(EvidenceHold.NumberMaxLength);
        builder.Property(x => x.Reason).HasMaxLength(EvidenceHold.NoteMaxLength);
        builder.Property(x => x.RecordedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();

        builder.HasOne<EvidenceHold>().WithMany().HasForeignKey(x => x.EvidenceHoldId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EvidenceItem>().WithMany().HasForeignKey(x => x.EvidenceItemId).OnDelete(DeleteBehavior.Restrict);

        // Of two people lifting one hold at once, the second is refused (AppDbContext.IsHoldLiftRace).
        builder.HasIndex(x => x.EvidenceHoldId).IsUnique();
        builder.HasIndex(x => new { x.AgencyId, x.OwnerId });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

/// <summary>
/// A request to dispose of evidence, or to keep it (roadmap 1.11, D14): never deleted. What is on it are rows of their own, written only
/// through it and never cascaded.
/// </summary>
internal sealed class EvidenceDispositionRequestConfiguration : IEntityTypeConfiguration<EvidenceDispositionRequest>
{
    public void Configure(EntityTypeBuilder<EvidenceDispositionRequest> builder)
    {
        builder.ToTable("EvidenceDispositionRequests");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
        builder.Property(x => x.RecordNumber)
               .ValueGeneratedOnAdd()
               .UseIdentityByDefaultColumn()
               .HasIdentityOptions(startValue: 90000);
        builder.HasIndex(x => x.RecordNumber).IsUnique();

        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.RequestedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();
        builder.Property(x => x.CancelledByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);
        builder.Property(x => x.CancelReason).HasMaxLength(EvidenceDispositionRequest.NoteMaxLength);
        builder.Ignore(x => x.Terms);
        builder.Ignore(x => x.IsClosed);
        builder.Ignore(x => x.OpenItemIds);

        builder.HasMany(x => x.TermsVersions).WithOne().HasForeignKey(x => x.EvidenceDispositionRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.EvidenceDispositionRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.SignOffs).WithOne().HasForeignKey(x => x.EvidenceDispositionRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Decisions).WithOne().HasForeignKey(x => x.EvidenceDispositionRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Outcomes).WithOne().HasForeignKey(x => x.EvidenceDispositionRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.TermsVersions).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(x => x.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(x => x.SignOffs).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(x => x.Decisions).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(x => x.Outcomes).UsePropertyAccessMode(PropertyAccessMode.Field);

        // Whom a return gives the items back to (D17): the name record a merge moves, in every agency.
        builder.HasOne<Name>().WithMany().HasForeignKey(x => x.RecipientNameId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.RecipientNameId);
        builder.HasIndex(x => new { x.AgencyId, x.Status });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.RequestedAtUtc });
    }
}

/// <summary>What a disposition request asks for, one insert-only row for each version (roadmap 1.11, D14).</summary>
internal sealed class EvidenceDispositionTermsVersionConfiguration : IEntityTypeConfiguration<EvidenceDispositionTermsVersion>
{
    public void Configure(EntityTypeBuilder<EvidenceDispositionTermsVersion> builder)
    {
        builder.ToTable("EvidenceDispositionTerms");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Reason).HasMaxLength(EvidenceDispositionTerms.ReasonMaxLength).IsRequired();
        builder.Property(x => x.PartyCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.PartyReference).HasMaxLength(EvidenceCustodyEvent.ExternalReferenceMaxLength);
        builder.Property(x => x.DestructionMethodCode).HasMaxLength(EvidenceCustodyEvent.CodeMaxLength);
        builder.Property(x => x.OrderCourt).HasMaxLength(EvidenceHold.CourtMaxLength);
        builder.Property(x => x.OrderNumber).HasMaxLength(EvidenceHold.NumberMaxLength);
        builder.Property(x => x.Ground).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.OwnerNotice).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.FairMarketValue).HasPrecision(10, EvidenceStateTerms.FairMarketValueScale);
        builder.Property(x => x.OrderCondition).HasMaxLength(EvidenceDispositionTerms.ReasonMaxLength);
        builder.Property(x => x.RecipientName).HasMaxLength(EvidenceDispositionTermsVersion.RecipientNameMaxLength);
        builder.Property(x => x.RelinkReason).HasMaxLength(EvidenceDispositionTerms.ReasonMaxLength);
        builder.Property(x => x.RecordedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();
        builder.Ignore(x => x.Terms);

        builder.HasOne<CourtOrder>().WithMany().HasForeignKey(x => x.CourtOrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Name>().WithMany().HasForeignKey(x => x.RecipientNameId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.EvidenceDispositionRequestId, x.Version }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

/// <summary>An item on a disposition request (roadmap 1.11, D14): never deleted, and open on one request at most.</summary>
internal sealed class EvidenceDispositionItemConfiguration : IEntityTypeConfiguration<EvidenceDispositionItem>
{
    /// <summary>The filter of the one-open-request index, in PostgreSQL SQL, which SQLite (the tests) reads too.</summary>
    public const string OpenFilter = "\"State\" = 'Open'";

    /// <summary>Of two people asking for one item at once, the second is refused by it (<c>AppDbContext.IsDispositionRace</c>).</summary>
    public const string OpenItemIndex = "IX_EvidenceDispositionItems_EvidenceItemId_Open";

    public void Configure(EntityTypeBuilder<EvidenceDispositionItem> builder)
    {
        builder.ToTable("EvidenceDispositionItems");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.EndedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);

        builder.HasOne<EvidenceItem>().WithMany().HasForeignKey(x => x.EvidenceItemId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.EvidenceItemId, OpenItemIndex).IsUnique().HasFilter(OpenFilter);
        builder.HasIndex(x => x.EvidenceItemId);
        builder.HasIndex(x => x.EvidenceDispositionRequestId);
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

/// <summary>The sign-offs on a disposition request (roadmap 1.11, D15): insert-only. One set aside is given again, so none is unique.</summary>
internal sealed class EvidenceDispositionSignOffConfiguration : IEntityTypeConfiguration<EvidenceDispositionSignOff>
{
    public void Configure(EntityTypeBuilder<EvidenceDispositionSignOff> builder)
    {
        builder.ToTable("EvidenceSignOffs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.ProsecutorName).HasMaxLength(EvidenceProsecutorSignOff.NameMaxLength);
        builder.Property(x => x.ProsecutorOffice).HasMaxLength(EvidenceProsecutorSignOff.NameMaxLength);
        builder.Property(x => x.DocumentReference).HasMaxLength(EvidenceProsecutorSignOff.DocumentReferenceMaxLength);
        builder.Property(x => x.RecordedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();

        builder.HasOne<EvidenceItem>().WithMany().HasForeignKey(x => x.EvidenceItemId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.EvidenceDispositionRequestId, x.EvidenceItemId, x.TermsVersion, x.Kind });
        builder.HasIndex(x => x.EvidenceItemId);
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

/// <summary>The decisions on a disposition request (roadmap 1.11, D14): insert-only. One set aside is made again, so none is unique.</summary>
internal sealed class EvidenceDispositionDecisionConfiguration : IEntityTypeConfiguration<EvidenceDispositionDecision>
{
    public void Configure(EntityTypeBuilder<EvidenceDispositionDecision> builder)
    {
        builder.ToTable("EvidenceDispositionDecisions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Note).HasMaxLength(EvidenceDispositionRequest.NoteMaxLength);
        builder.Property(x => x.DecidedByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();

        builder.HasOne<EvidenceItem>().WithMany().HasForeignKey(x => x.EvidenceItemId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.EvidenceDispositionRequestId, x.EvidenceItemId, x.TermsVersion });
        builder.HasIndex(x => x.EvidenceItemId);
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

/// <summary>What was carried out on a disposition request (roadmap 1.11, D14, D15): insert-only, once for each item, and once for each event.</summary>
internal sealed class EvidenceDispositionOutcomeConfiguration : IEntityTypeConfiguration<EvidenceDispositionOutcome>
{
    public void Configure(EntityTypeBuilder<EvidenceDispositionOutcome> builder)
    {
        builder.ToTable("EvidenceDispositionOutcomes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.CarriedOutByName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength).IsRequired();
        builder.Property(x => x.WitnessName).HasMaxLength(EvidenceCustodyEvent.NameMaxLength);

        builder.HasOne<EvidenceItem>().WithMany().HasForeignKey(x => x.EvidenceItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EvidenceCustodyEvent>().WithMany().HasForeignKey(x => x.EvidenceCustodyEventId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.EvidenceDispositionRequestId, x.EvidenceItemId }).IsUnique();
        builder.HasIndex(x => x.EvidenceCustodyEventId).IsUnique();
        builder.HasIndex(x => x.EvidenceItemId);
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

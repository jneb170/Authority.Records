using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// Warrants (roadmap 1.16). Calendar dates are <see cref="DateOnly"/> (D7), so none of them enters
/// <c>DateTimeKindConvention</c>; the instants (the audit stamps, <see cref="Warrant.DeletedAtUtc"/> and the history's
/// <c>…AtUtc</c> columns) are UTC by their names. Enums are
/// stored as their names. The row version guards the status as it guards every aggregate: two closings saved at once
/// both change the row, so the second is refused (D5).
/// </summary>
public sealed class WarrantConfiguration : IEntityTypeConfiguration<Warrant>
{
    public void Configure(EntityTypeBuilder<Warrant> builder)
    {
        builder.ToTable("Warrants");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RecordNumber)
               .ValueGeneratedOnAdd()
               .UseIdentityByDefaultColumn()
               .HasIdentityOptions(startValue: 60000);
        builder.HasIndex(x => x.RecordNumber).IsUnique();

        builder.Property(x => x.WarrantNumber).HasMaxLength(Warrant.WarrantNumberMaxLength).IsRequired();
        builder.Property(x => x.CourtCaseNumber).HasMaxLength(Warrant.CourtCaseNumberMaxLength);
        builder.Property(x => x.IssuingCourtName).HasMaxLength(Warrant.CourtNameMaxLength).IsRequired();
        builder.Property(x => x.IssuingCourtOri).HasMaxLength(Warrant.CourtOriLength);
        builder.Property(x => x.IssuingState).HasMaxLength(2);
        builder.Property(x => x.JudgeName).HasMaxLength(Warrant.JudgeNameMaxLength);
        builder.Property(x => x.SubjectNameAsOnWarrant).HasMaxLength(Warrant.SubjectNameMaxLength).IsRequired();
        builder.Property(x => x.Level).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.BondKind).HasConversion<string>().HasMaxLength(20).IsRequired();
        // Never compared or sorted in SQL: SQLite cannot do either with decimals (D11).
        builder.Property(x => x.BondAmount).HasPrecision(10, 2);
        builder.Property(x => x.BondNote).HasMaxLength(Warrant.BondNoteMaxLength);
        builder.Property(x => x.CautionNote).HasMaxLength(Warrant.CautionNoteMaxLength);
        builder.Property(x => x.Extradition).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.ExtraditionLimits).HasMaxLength(Warrant.ExtraditionLimitsMaxLength);
        builder.Property(x => x.StateFileOwner).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.OwnerAgencyName).HasMaxLength(Warrant.OwnerAgencyNameMaxLength);
        builder.Property(x => x.OwnerAgencyOri).HasMaxLength(Warrant.CourtOriLength);
        builder.Property(x => x.NotEnteredReason).HasMaxLength(Warrant.NotEnteredReasonMaxLength);
        builder.Property(x => x.PaperLocation).HasMaxLength(Warrant.PaperLocationMaxLength);
        builder.Property(x => x.Notes).HasMaxLength(Warrant.NotesMaxLength);
        builder.Property(x => x.WarrantStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.SealedReason).HasMaxLength(Warrant.ReasonMaxLength);
        builder.Property(x => x.DeleteReason).HasMaxLength(Warrant.ReasonMaxLength);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();

        builder.HasIndex(x => new { x.AgencyId, x.WarrantStatus });
        builder.HasIndex(x => new { x.AgencyId, x.ReceivedOn });
        builder.HasIndex(x => x.SubjectNameId);
        builder.HasIndex(x => new { x.AgencyId, x.ValidationBaseOn });

        builder.OwnsMany(x => x.Charges, c =>
        {
            c.ToTable("WarrantCharges");
            c.WithOwner().HasForeignKey(x => x.WarrantId);
            c.HasKey(x => x.Id);
            c.Property(x => x.Id).ValueGeneratedNever();
            c.Property(x => x.OffenseText).HasMaxLength(Warrant.OffenseTextMaxLength);
            c.Property(x => x.NcicOffenseCode).HasMaxLength(4);
            c.Property(x => x.OriginalCaseNumber).HasMaxLength(Warrant.OriginalCaseNumberMaxLength);
        });
        builder.Navigation(x => x.Charges).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Cautions, c =>
        {
            c.ToTable("WarrantCautionLines");
            c.WithOwner().HasForeignKey(x => x.WarrantId);
            c.HasKey(x => x.Id);
            c.Property(x => x.Id).ValueGeneratedNever();
        });
        builder.Navigation(x => x.Cautions).UsePropertyAccessMode(PropertyAccessMode.Field);

        // The history (PR 3): each kind in its own table; withdrawn entries kept. Enums as their names.
        builder.OwnsMany(x => x.Confirmations, c =>
        {
            History(c, "WarrantConfirmations");
            c.Property(x => x.With).HasConversion<string>().HasMaxLength(30).IsRequired();
            c.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20).IsRequired();
            c.Property(x => x.WithWhom).HasMaxLength(Warrant.WithWhomMaxLength);
            c.Property(x => x.Note).HasMaxLength(Warrant.ShortNoteMaxLength);
        });
        builder.Navigation(x => x.Confirmations).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.ServiceAttempts, c =>
        {
            History(c, "WarrantServiceAttempts");
            c.Property(x => x.ByText).HasMaxLength(Warrant.ByTextMaxLength);
            c.Property(x => x.AddressTried).HasMaxLength(Warrant.PlaceMaxLength);
            c.Property(x => x.Note).HasMaxLength(Warrant.HistoryNoteMaxLength);
        });
        builder.Navigation(x => x.ServiceAttempts).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Locates, c =>
        {
            History(c, "WarrantLocates");
            c.Property(x => x.HoldingAgency).HasMaxLength(Warrant.OwnerAgencyNameMaxLength).IsRequired();
            c.Property(x => x.HoldingReference).HasMaxLength(Warrant.HoldingReferenceMaxLength);
            c.Property(x => x.Pickup).HasMaxLength(Warrant.PickupMaxLength);
        });
        builder.Navigation(x => x.Locates).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Services, c =>
        {
            History(c, "WarrantServices");
            c.Property(x => x.Method).HasConversion<string>().HasMaxLength(20).IsRequired();
            c.Property(x => x.ByText).HasMaxLength(Warrant.ByTextMaxLength);
            c.Property(x => x.Place).HasMaxLength(Warrant.PlaceMaxLength);
            c.Property(x => x.Note).HasMaxLength(Warrant.HistoryNoteMaxLength);
            c.HasIndex(x => x.ArrestId);
        });
        builder.Navigation(x => x.Services).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.StatusEntries, c =>
        {
            History(c, "WarrantStatusEntries");
            c.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
            c.Property(x => x.LearnedFrom).HasConversion<string>().HasMaxLength(20).IsRequired();
            c.Property(x => x.CancelReason).HasConversion<string>().HasMaxLength(20);
            c.Property(x => x.Note).HasMaxLength(Warrant.HistoryNoteMaxLength);
        });
        builder.Navigation(x => x.StatusEntries).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.SecondPartyChecks, c =>
        {
            History(c, "WarrantSecondPartyChecks");
            c.Property(x => x.Note).HasMaxLength(Warrant.ShortNoteMaxLength);
        });
        builder.Navigation(x => x.SecondPartyChecks).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Validations, c =>
        {
            History(c, "WarrantValidations");
            c.Property(x => x.ContactKind).HasConversion<string>().HasMaxLength(20).IsRequired();
            c.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20).IsRequired();
            c.Property(x => x.Contact).HasMaxLength(Warrant.WithWhomMaxLength);
            c.Property(x => x.Note).HasMaxLength(Warrant.HistoryNoteMaxLength);
        });
        builder.Navigation(x => x.Validations).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.StateFileEntries, c =>
        {
            History(c, "WarrantStateFileEntries");
            c.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
            c.Property(x => x.ByText).HasMaxLength(Warrant.ByTextMaxLength);
            c.Property(x => x.Number).HasMaxLength(Warrant.StateFileNumberMaxLength);
            c.Property(x => x.Note).HasMaxLength(Warrant.ShortNoteMaxLength);
        });
        builder.Navigation(x => x.StateFileEntries).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.SubjectRelinks, c =>
        {
            History(c, "WarrantSubjectRelinks");
            c.Property(x => x.Reason).HasMaxLength(Warrant.ReasonMaxLength).IsRequired();
        });
        builder.Navigation(x => x.SubjectRelinks).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void History<T>(OwnedNavigationBuilder<Warrant, T> entry, string table) where T : WarrantHistoryEntry
    {
        entry.ToTable(table);
        entry.WithOwner().HasForeignKey(x => x.WarrantId);
        entry.HasKey(x => x.Id);
        entry.Property(x => x.Id).ValueGeneratedNever();
        entry.Property(x => x.WithdrawReason).HasMaxLength(Warrant.ReasonMaxLength);
    }
}

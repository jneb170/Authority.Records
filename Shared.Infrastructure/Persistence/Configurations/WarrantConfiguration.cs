using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// Warrants (roadmap 1.16). Calendar dates are <see cref="DateOnly"/> (D7), so none of them enters
/// <c>DateTimeKindConvention</c>; the only instants are the audit stamps and <see cref="Warrant.DeletedAtUtc"/>. Enums are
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
               .UseIdentityColumn(seed: 60000, increment: 1);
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
    }
}

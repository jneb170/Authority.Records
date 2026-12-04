using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations
{
    internal class CitationConfiguration : IEntityTypeConfiguration<Citation>
    {
        public void Configure(EntityTypeBuilder<Citation> builder)
        {
            builder.HasKey(x => x.Id);

            builder.Property(x => x.RecordNumber)
                   .ValueGeneratedOnAdd()
                   .UseIdentityByDefaultColumn()
                   .HasIdentityOptions(startValue: 10000);

            builder.HasIndex(x => x.RecordNumber)
                   .IsUnique();

            builder.Property(x => x.CourtId)
                   .IsRequired(false);

            builder.Property(x => x.DefendantNameId)
                   .IsRequired(false);

            builder.Property(x => x.CitationNum)
                   .HasMaxLength(50)
                   .IsRequired(false);

            builder.Property(x => x.LocationId).IsRequired(false);

            // #134 step 2: IssueDate as UTC plus offset and zone, and the court appearance's zone, dual-written.
            builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);
            builder.Property(x => x.CourtAppearanceTimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);

            // NIBRS arrestee fields (roadmap 1.2), codes only: DE 45 to DE 52.
            builder.Property(x => x.NibrsArrestOffenseCode).HasMaxLength(3);
            builder.Property(x => x.NibrsArmedWith).HasMaxLength(16);
            builder.Property(x => x.NibrsAge).HasMaxLength(4);
            builder.Property(x => x.NibrsSex).HasMaxLength(1);
            builder.Property(x => x.NibrsRace).HasMaxLength(1);
            builder.Property(x => x.NibrsEthnicity).HasMaxLength(1);
            builder.Property(x => x.NibrsResidentStatus).HasMaxLength(1);
            builder.Property(x => x.NibrsJuvenileDisposition).HasMaxLength(1);
            builder.Ignore(x => x.NibrsArrestee);

            builder.Property(x => x.Status)
                   .HasConversion<int>();

            // Corrections after issue (the owner's decision of 30 November 2026): who changed the issued citation, when and why.
            builder.OwnsMany(x => x.Corrections, c =>
            {
                c.ToTable("CitationCorrections");
                c.WithOwner().HasForeignKey(x => x.CitationId);
                c.HasKey(x => x.Id);
                c.Property(x => x.Id).ValueGeneratedNever();
                c.HasIndex(x => new { x.CitationId, x.CorrectedAtUtc });
                c.Property(x => x.Reason).HasMaxLength(CitationCorrectionRules.MaxReasonLength).IsRequired(false);
            });
            builder.Navigation(x => x.Corrections).HasField("_corrections").UsePropertyAccessMode(PropertyAccessMode.Field);
        }
    }
}

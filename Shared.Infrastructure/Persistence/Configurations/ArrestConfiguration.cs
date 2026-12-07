using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations
{
    internal class ArrestConfiguration : IEntityTypeConfiguration<Arrest>
    {
        public void Configure(EntityTypeBuilder<Arrest> builder)
        {
            builder.HasKey(x => x.Id);

            builder.Property(x => x.RecordNumber)
                   .ValueGeneratedOnAdd()
                   .UseIdentityByDefaultColumn()
                   .HasIdentityOptions(startValue: 10000);

            builder.HasIndex(x => x.RecordNumber)
                   .IsUnique();

            builder.Property(x => x.ArrestTypeId)
                   .IsRequired(false);

            builder.Property(x => x.ArrestNum)
                   .HasMaxLength(50)
                   .IsRequired(false);

            builder.Property(x => x.NameId).IsRequired(false);
            builder.Property(x => x.PrimaryIncidentId).IsRequired(false);
            builder.Property(x => x.LocationId).IsRequired(false);

            // #134 step 2: ArrestedAt as UTC plus offset and zone, dual-written beside it.
            builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);

            // NIBRS arrestee fields (roadmap 1.2), codes only: DE 43 and DE 45 to DE 52.
            builder.Property(x => x.NibrsTypeOfArrest).HasMaxLength(1);
            builder.Property(x => x.NibrsArrestOffenseCode).HasMaxLength(3);
            builder.Property(x => x.NibrsArmedWith).HasMaxLength(16);
            builder.Property(x => x.NibrsAge).HasMaxLength(4);
            builder.Property(x => x.NibrsSex).HasMaxLength(1);
            builder.Property(x => x.NibrsRace).HasMaxLength(1);
            builder.Property(x => x.NibrsEthnicity).HasMaxLength(1);
            builder.Property(x => x.NibrsResidentStatus).HasMaxLength(1);
            builder.Property(x => x.NibrsJuvenileDisposition).HasMaxLength(1);
            builder.Ignore(x => x.NibrsArrestee);

            builder.HasIndex(x => x.NameId);
            builder.HasIndex(x => x.PrimaryIncidentId);

            ConfigureReview(builder);

            builder.HasOne<Name>()
                   .WithMany()
                   .HasForeignKey(x => x.NameId)
                   .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne<Incident>()
                   .WithMany()
                   .HasForeignKey(x => x.PrimaryIncidentId)
                   .OnDelete(DeleteBehavior.Restrict);
        }

        /// <summary>
        /// Supervisor review of arrest reports (roadmap 1.1 PR 7). The column's default is NotSubmitted, so an arrest the
        /// previous image creates while this one is being deployed starts in review as a new one does here; the
        /// migration sets every arrest past Draft to NotRequired.
        /// </summary>
        private static void ConfigureReview(EntityTypeBuilder<Arrest> builder)
        {
            builder.Property(x => x.ReviewStatus)
                   .HasMaxLength(ReviewStatuses.MaxLength)
                   .IsRequired()
                   .HasDefaultValue(ReviewStatuses.NotSubmitted);
            builder.HasIndex(x => new { x.AgencyId, x.ReviewStatus });

            builder.Ignore(x => x.PendingReview);
            builder.Ignore(x => x.IsAwaitingReview);

            builder.OwnsMany(x => x.Reviews, r =>
            {
                r.ToTable("ArrestReviews");
                r.WithOwner().HasForeignKey(x => x.ArrestId);
                r.HasKey(x => x.Id);
                r.Property(x => x.Id).ValueGeneratedNever();
                r.HasIndex(x => new { x.ArrestId, x.SubmittedAtUtc });
                r.Property(x => x.Outcome).HasMaxLength(ReviewOutcomes.MaxLength).IsRequired();
                r.Property(x => x.Comments).HasMaxLength(ReportReviewRules.MaxCommentsLength);
                r.Ignore(x => x.IsPending);
            });
            builder.Navigation(x => x.Reviews).HasField("_reviews").UsePropertyAccessMode(PropertyAccessMode.Field);

            // Amendments of an approved arrest report (the owner's ruling on #501): who took it for editing, when and why.
            builder.Ignore(x => x.EditingNeedsAmendment);
            builder.Ignore(x => x.ChangedAfterApproval);
            builder.OwnsMany(x => x.Amendments, a =>
            {
                a.ToTable("ArrestAmendments");
                a.WithOwner().HasForeignKey(x => x.ArrestId);
                a.HasKey(x => x.Id);
                a.Property(x => x.Id).ValueGeneratedNever();
                a.HasIndex(x => new { x.ArrestId, x.StartedAtUtc });
                a.Property(x => x.Reason).HasMaxLength(ReportReviewRules.MaxAmendmentReasonLength).IsRequired();
                a.Ignore(x => x.IsEnded);
            });
            builder.Navigation(x => x.Amendments).HasField("_amendments").UsePropertyAccessMode(PropertyAccessMode.Field);
        }
    }
}

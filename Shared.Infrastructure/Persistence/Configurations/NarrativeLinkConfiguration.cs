using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class NarrativeLinkConfiguration : IEntityTypeConfiguration<NarrativeLink>
{
    public void Configure(EntityTypeBuilder<NarrativeLink> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.OwnerType).HasMaxLength(20).IsRequired();

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();

        builder.HasIndex(x => new { x.OwnerType, x.OwnerId });
        builder.HasIndex(x => new { x.NarrativeId, x.OwnerType, x.OwnerId }).IsUnique();

        ConfigureSupplementReview(builder);
    }

    /// <summary>
    /// A supplement's review (roadmap 1.1 PR 6): its state on the link, its submissions and its writers, owned by the
    /// link and loaded with it. Every link written before PR 6 is NotRequired, so nothing old waits for review.
    /// </summary>
    private static void ConfigureSupplementReview(EntityTypeBuilder<NarrativeLink> builder)
    {
        builder.Property(x => x.ReviewStatus)
               .HasMaxLength(ReviewStatuses.MaxLength)
               .IsRequired()
               .HasDefaultValue(ReviewStatuses.NotRequired);
        builder.HasIndex(x => new { x.ReviewStatus, x.OwnerType });

        builder.Ignore(x => x.PendingSupplementReview);

        builder.OwnsMany(x => x.SupplementReviews, r =>
        {
            r.ToTable("SupplementReviews");
            r.WithOwner().HasForeignKey(x => x.NarrativeLinkId);
            r.HasKey(x => x.Id);
            r.Property(x => x.Id).ValueGeneratedNever();
            r.HasIndex(x => new { x.NarrativeLinkId, x.SubmittedAtUtc });
            r.Property(x => x.Outcome).HasMaxLength(ReviewOutcomes.MaxLength).IsRequired();
            r.Property(x => x.Comments).HasMaxLength(ReportReviewRules.MaxCommentsLength);
            r.Ignore(x => x.IsPending);
        });
        builder.Navigation(x => x.SupplementReviews).HasField("_supplementReviews").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.SupplementWriters, w =>
        {
            w.ToTable("SupplementWriters");
            w.WithOwner().HasForeignKey(x => x.NarrativeLinkId);
            w.HasKey(x => x.Id);
            w.Property(x => x.Id).ValueGeneratedNever();
            w.HasIndex(x => new { x.NarrativeLinkId, x.UserId }).IsUnique();
        });
        builder.Navigation(x => x.SupplementWriters).HasField("_supplementWriters").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

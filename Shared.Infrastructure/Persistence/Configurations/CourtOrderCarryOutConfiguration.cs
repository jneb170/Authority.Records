using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

// What carrying an order out leaves on it (roadmap 1.20 PR 4b). Tables of their own rather than children loaded with the order:
// an order of 500 records has thousands of counts, and the queue reads orders. All go with their order.

public sealed class CourtOrderStoreCountConfiguration : IEntityTypeConfiguration<CourtOrderStoreCount>
{
    public void Configure(EntityTypeBuilder<CourtOrderStoreCount> builder)
    {
        builder.ToTable("CourtOrderStoreCounts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Store).HasMaxLength(63).IsRequired();
        builder.HasOne<CourtOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.OrderId, x.LineId, x.Store }).IsUnique();
    }
}

public sealed class CourtOrderCopyLeftConfiguration : IEntityTypeConfiguration<CourtOrderCopyLeft>
{
    public void Configure(EntityTypeBuilder<CourtOrderCopyLeft> builder)
    {
        builder.ToTable("CourtOrderCopiesLeft");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Recipient).HasMaxLength(500);
        builder.Property(x => x.Format).HasMaxLength(50);
        builder.Property(x => x.Reference).HasMaxLength(200);
        builder.Property(x => x.LineIds).IsRequired();
        builder.HasOne<CourtOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.OrderId);
        builder.HasIndex(x => x.OfIncidentId);
    }
}

public sealed class CourtOrderPendingFileConfiguration : IEntityTypeConfiguration<CourtOrderPendingFile>
{
    public void Configure(EntityTypeBuilder<CourtOrderPendingFile> builder)
    {
        builder.ToTable("CourtOrderPendingFiles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Store).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Key).HasMaxLength(CourtOrderPendingFile.KeyMaxLength).IsRequired();
        builder.HasOne<CourtOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.OrderId);
    }
}

/// <summary>The review of the texts of records that stay (roadmap 1.20 PR 5a).</summary>
public sealed class CourtOrderTextReviewConfiguration : IEntityTypeConfiguration<CourtOrderTextReview>
{
    public void Configure(EntityTypeBuilder<CourtOrderTextReview> builder)
    {
        builder.ToTable("CourtOrderTextReviews");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Store).HasMaxLength(63).IsRequired();
        builder.Property(x => x.Field).HasMaxLength(63).IsRequired();
        builder.Property(x => x.TextDigest).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Decision).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Spans).IsRequired();
        builder.HasOne<CourtOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.OrderId);
    }
}

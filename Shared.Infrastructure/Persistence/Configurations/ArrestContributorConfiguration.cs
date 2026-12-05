using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>Who changed each arrest report (roadmap 1.1 PR 7): one row per arrest and user.</summary>
public sealed class ArrestContributorConfiguration : IEntityTypeConfiguration<ArrestContributor>
{
    public void Configure(EntityTypeBuilder<ArrestContributor> builder)
    {
        builder.ToTable("ArrestContributors");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasOne<Arrest>().WithMany().HasForeignKey(x => x.ArrestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ArrestId, x.UserId }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

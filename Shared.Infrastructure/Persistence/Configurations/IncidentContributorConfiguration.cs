using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>Who changed each incident report (roadmap 1.1): one row per incident and user.</summary>
public sealed class IncidentContributorConfiguration : IEntityTypeConfiguration<IncidentContributor>
{
    public void Configure(EntityTypeBuilder<IncidentContributor> builder)
    {
        builder.ToTable("IncidentContributors");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.IncidentId, x.UserId }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

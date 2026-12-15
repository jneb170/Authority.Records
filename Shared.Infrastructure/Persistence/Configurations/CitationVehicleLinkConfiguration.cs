using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// A citation's vehicle link (roadmap 1.9, D16): one per citation, agency-owned, so the global filters keep it to its agency
/// (<see cref="Modules.Records.Domain.Abstractions.IAgencyOwned"/>); the checks across agencies (delete, the last identifier)
/// ignore that filter and answer yes or no.
/// </summary>
internal sealed class CitationVehicleLinkConfiguration : IEntityTypeConfiguration<CitationVehicleLink>
{
    public void Configure(EntityTypeBuilder<CitationVehicleLink> builder)
    {
        builder.ToTable("CitationVehicleLinks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.State).HasMaxLength(CitationVehicleLinkStates.MaxLength).IsRequired();
        builder.Property(x => x.FailureCode).HasMaxLength(CitationVehicleLinkReasons.MaxLength);
        builder.Property(x => x.LinkedBy).HasMaxLength(CitationVehicleLinkers.MaxLength).IsRequired();
        builder.Property(x => x.PlateNumberRead).HasMaxLength(CitationVehicleLink.PlateNumberReadMaxLength);
        builder.Property(x => x.MakeRead).HasMaxLength(CitationVehicleLink.MakeReadMaxLength);
        builder.Ignore(x => x.IsUsers);

        builder.HasIndex(x => x.CitationId).IsUnique();
        builder.HasIndex(x => new { x.AgencyId, x.State });
        builder.HasIndex(x => x.VehicleId);

        // Part of the citation: a citation removed for good (an expunction) takes its link with it.
        builder.HasOne<Citation>().WithOne().HasForeignKey<CitationVehicleLink>(x => x.CitationId).OnDelete(DeleteBehavior.Cascade);

        // The vehicle is soft deleted, never removed, while a link names it.
        builder.HasOne<Vehicle>().WithMany().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class LocationInvolvementConfiguration : IEntityTypeConfiguration<LocationInvolvement>
{
    public void Configure(EntityTypeBuilder<LocationInvolvement> builder)
    {
        builder.ConfigureInvolvementLink("LocationInvolvements", nameof(LocationInvolvement.LocationId));

        builder.HasOne<Location>()
               .WithMany()
               .HasForeignKey(x => x.LocationId)
               .OnDelete(DeleteBehavior.Restrict);
    }
}

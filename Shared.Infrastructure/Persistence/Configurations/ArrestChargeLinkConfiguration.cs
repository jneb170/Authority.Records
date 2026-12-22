using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class ArrestChargeLinkConfiguration : IEntityTypeConfiguration<ArrestChargeLink>
{
    public void Configure(EntityTypeBuilder<ArrestChargeLink> builder)
    {
        builder.HasKey(x => x.Id);
        // The default is for the lines from before charges had counts, and for an older image that inserts without the column.
        builder.Property(x => x.Counts).HasDefaultValue(1);
        // Not unique with the charge (post-MVP item 5): two burglaries on two days are two lines. ArrestChargeLines keeps two
        // lines from saying the same thing, under the arrest's own version.
        builder.HasIndex(x => x.ArrestId);
        builder.HasIndex(x => x.ChargeId);
    }
}

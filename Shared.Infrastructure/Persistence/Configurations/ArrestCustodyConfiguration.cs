using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>What became of an arrested person (post-MVP item 5): one row per arrest, which goes when the arrest does.</summary>
internal sealed class ArrestCustodyConfiguration : IEntityTypeConfiguration<ArrestCustody>
{
    public void Configure(EntityTypeBuilder<ArrestCustody> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Answer).HasMaxLength(ArrestCustodyAnswers.MaxLength);
        builder.Property(x => x.PlaceName).HasMaxLength(ArrestCustody.MaxPlaceLength);
        builder.Property(x => x.MagistrateName).HasMaxLength(ArrestCustody.MaxMagistrateNameLength);
        builder.Ignore(x => x.Entry);

        builder.HasIndex(x => x.ArrestId).IsUnique();

        builder.HasOne<Arrest>().WithMany().HasForeignKey(x => x.ArrestId).OnDelete(DeleteBehavior.Cascade);
    }
}

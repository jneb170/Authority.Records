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
        // A juvenile's own parts (post-MVP item 6).
        builder.Property(x => x.ParentName).HasMaxLength(ArrestCustody.MaxAdultNameLength);
        builder.Property(x => x.ParentRelation).HasMaxLength(JuvenileAdults.MaxLength);
        builder.Property(x => x.ParentNote).HasMaxLength(ArrestCustody.MaxParentNoteLength);
        builder.Property(x => x.StatementWarnedBy).HasMaxLength(ArrestCustody.MaxMagistrateNameLength);
        builder.Property(x => x.ReleasedToName).HasMaxLength(ArrestCustody.MaxAdultNameLength);
        builder.Property(x => x.ReleasedToRelation).HasMaxLength(JuvenileAdults.MaxLength);
        builder.Property(x => x.CaseHandling).HasMaxLength(JuvenileCaseHandlings.MaxLength);
        builder.Ignore(x => x.Entry);

        builder.HasIndex(x => x.ArrestId).IsUnique();

        builder.HasOne<Arrest>().WithMany().HasForeignKey(x => x.ArrestId).OnDelete(DeleteBehavior.Cascade);
    }
}

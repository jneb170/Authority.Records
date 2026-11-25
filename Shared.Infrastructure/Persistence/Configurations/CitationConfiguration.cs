using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations
{
    internal class CitationConfiguration : IEntityTypeConfiguration<Citation>
    {
        public void Configure(EntityTypeBuilder<Citation> builder)
        {
            builder.HasKey(x => x.Id);

            builder.Property(x => x.RecordNumber)
                   .ValueGeneratedOnAdd()
                   .UseIdentityColumn(seed: 10000, increment: 1);

            builder.HasIndex(x => x.RecordNumber)
                   .IsUnique();

            builder.Property(x => x.CourtId)
                   .IsRequired(false);

            builder.Property(x => x.DefendantNameId)
                   .IsRequired(false);

            builder.Property(x => x.CitationNum)
                   .HasMaxLength(50)
                   .IsRequired(false);

            builder.Property(x => x.LocationId).IsRequired(false);

            // #134 step 2: IssueDate as UTC plus offset and zone, and the court appearance's zone, dual-written.
            builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);
            builder.Property(x => x.CourtAppearanceTimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);

            builder.Property(x => x.Status)
                   .HasConversion<int>();
        }
    }
}

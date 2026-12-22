using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The field contacts' list rows (roadmap 1.17).</summary>
public sealed class FieldContactReadModelConfiguration : IEntityTypeConfiguration<FieldContactReadModel>
{
    public void Configure(EntityTypeBuilder<FieldContactReadModel> builder)
    {
        builder.ToTable("FieldContactReadModels");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        // A sync's save applies only to the row it read (RecordReadModelSync), as for the incidents.
        builder.Property(x => x.ContentVersion).IsConcurrencyToken();

        builder.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        builder.Property(x => x.ContactStatus).HasMaxLength(20).IsRequired();
        builder.Property(x => x.StopReason).HasMaxLength(FieldContactStopData.CodeMaxLength);
        builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired();

        // The rebuild clears and refills a jurisdiction's rows.
        builder.HasIndex(x => x.JurisdictionId);
        // The list, newest first, and its lookup by number.
        builder.HasIndex(x => new { x.AgencyId, x.ContactedAtUtc });
        builder.HasIndex(x => new { x.AgencyId, x.RecordNumber });
        // A location's contacts.
        builder.HasIndex(x => x.LocationId);
    }
}

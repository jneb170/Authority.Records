using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The numbers in use by incidents, arrests and citations (roadmap 3.10): one row per record that has a number.</summary>
public sealed class RecordNumberInUseConfiguration : IEntityTypeConfiguration<RecordNumberInUse>
{
    public void Configure(EntityTypeBuilder<RecordNumberInUse> builder)
    {
        builder.ToTable(RecordNumberList.Table);
        builder.HasKey(x => x.RecordId);
        builder.Property(x => x.RecordId).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        // No length: an incident's own column has none, and a number a record has must fit here.
        builder.Property(x => x.Number).IsRequired();
        // What refuses a second use. Not filtered to the holders, though only they collide in practice: EF Core orders the updates of one save by
        // the unique indexes it can read whole, so a number one record gives up and another takes in the same save is written in that order.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.RecordType, x.Number, x.Occurrence })
            .IsUnique().HasDatabaseName(RecordNumberList.UniqueIndex);
        // The clerk's list of shared numbers, which are few or none.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId }).HasFilter("\"Occurrence\" > 1").HasDatabaseName("IX_RecordNumbersInUse_Shared");
    }
}

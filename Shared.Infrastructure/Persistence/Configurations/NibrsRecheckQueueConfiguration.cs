using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.Nibrs.Reports;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// <c>NibrsRecheckQueue</c> (roadmap 1.15 PR 5a): an agency waiting for the background re-check of its accepted NIBRS
/// reports after a setting change. A few rows at most; the worker reads an agency's rows by the time they were queued.
/// </summary>
internal sealed class NibrsRecheckQueueEntryConfiguration : IEntityTypeConfiguration<NibrsRecheckQueueEntry>
{
    public void Configure(EntityTypeBuilder<NibrsRecheckQueueEntry> builder)
    {
        builder.ToTable("NibrsRecheckQueue");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.QueuedAtUtc });
    }
}

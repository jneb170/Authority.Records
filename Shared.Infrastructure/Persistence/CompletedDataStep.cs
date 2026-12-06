using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// A one-time data step the application ran at start-up, by key (roadmap 1.3, PR 4c fourth part, first used by the
/// juvenile-only names backfill): a step whose key is here is done and is not run again. A step that can be told done from
/// the data itself (the restriction backfill, the record-time backfill) needs no row.
/// </summary>
public sealed class CompletedDataStep
{
    public string Key { get; private set; } = string.Empty;
    public DateTime CompletedAtUtc { get; private set; }

    private CompletedDataStep() { } // EF

    public CompletedDataStep(string key, DateTime nowUtc)
    {
        Key = key;
        CompletedAtUtc = nowUtc;
    }
}

internal sealed class CompletedDataStepConfiguration : IEntityTypeConfiguration<CompletedDataStep>
{
    public void Configure(EntityTypeBuilder<CompletedDataStep> builder)
    {
        builder.ToTable("CompletedDataSteps");
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(100);
    }
}

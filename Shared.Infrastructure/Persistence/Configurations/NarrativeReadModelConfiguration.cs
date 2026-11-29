using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class NarrativeReadModelConfiguration : IEntityTypeConfiguration<NarrativeReadModel>
{
    public void Configure(EntityTypeBuilder<NarrativeReadModel> builder)
    {
        builder.ToTable("NarrativeReadModels");

        builder.HasKey(x => x.Id);

        // A sync saves only the columns that differ from the row as it read it. With the version as a concurrency
        // token, that save applies only to the row it read: written onto a row another sync wrote in between, it would
        // leave the newer version beside older content. The sync runs again instead (RecordReadModelSync).
        builder.Property(x => x.ContentVersion).IsConcurrencyToken();

        builder.Property(x => x.Title).HasMaxLength(Narrative.MaxTitleLength).IsRequired();
        builder.Property(x => x.Content).IsRequired();

        builder.HasIndex(x => x.JurisdictionId);
    }
}

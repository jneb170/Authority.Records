using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class InvolvementReadModelConfiguration : IEntityTypeConfiguration<InvolvementReadModel>
{
    public void Configure(EntityTypeBuilder<InvolvementReadModel> builder)
    {
        builder.ToTable("InvolvementReadModels");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.IndexType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.OwnerType).HasMaxLength(20).IsRequired();

        builder.HasIndex(x => new { x.JurisdictionId, x.IndexType, x.IndexEntryId });
        builder.HasIndex(x => new { x.JurisdictionId, x.OwnerType, x.OwnerId });
    }
}

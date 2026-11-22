using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class NameInvolvementConfiguration : IEntityTypeConfiguration<NameInvolvement>
{
    public void Configure(EntityTypeBuilder<NameInvolvement> builder)
    {
        builder.ConfigureInvolvementLink("NameInvolvements", nameof(NameInvolvement.NameId));

        builder.HasOne<Name>()
               .WithMany()
               .HasForeignKey(x => x.NameId)
               .OnDelete(DeleteBehavior.Restrict);
    }
}

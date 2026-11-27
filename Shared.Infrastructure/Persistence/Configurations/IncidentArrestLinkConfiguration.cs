using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class IncidentArrestLinkConfiguration : IEntityTypeConfiguration<IncidentArrestLink>
{
    public void Configure(EntityTypeBuilder<IncidentArrestLink> builder)
    {
        builder.HasKey(x => x.Id);

        // NIBRS (roadmap 1.2). No store default in the model, so EF always writes the value; the
        // migration fills existing links with true.
        builder.Property(x => x.ReportAsArrestee);
        builder.HasIndex(x => new { x.IncidentId, x.ArrestId }).IsUnique();
        builder.HasIndex(x => x.ArrestId);
        builder.HasIndex(x => x.IncidentId);
    }
}

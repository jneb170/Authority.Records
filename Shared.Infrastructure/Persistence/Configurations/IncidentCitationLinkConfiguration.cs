using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class IncidentCitationLinkConfiguration : IEntityTypeConfiguration<IncidentCitationLink>
{
    public void Configure(EntityTypeBuilder<IncidentCitationLink> builder)
    {
        builder.HasKey(x => x.Id);

        // NIBRS (roadmap 1.2). No store default in the model, so EF always writes the value; the
        // migration fills existing links with true.
        builder.Property(x => x.ReportAsArrestee);
        builder.HasIndex(x => new { x.IncidentId, x.CitationId }).IsUnique();
        builder.HasIndex(x => x.CitationId);
        builder.HasIndex(x => x.IncidentId);
    }
}

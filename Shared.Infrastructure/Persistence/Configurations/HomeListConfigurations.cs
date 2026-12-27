using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>What happened to each user's work (roadmap 4.4): one row per user, agency, thing and topic.</summary>
public sealed class WorkNoticeConfiguration : IEntityTypeConfiguration<WorkNotice>
{
    public void Configure(EntityTypeBuilder<WorkNotice> builder)
    {
        builder.ToTable("WorkNotices");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasMaxLength(40).IsRequired();
        builder.Property(x => x.Topic).HasMaxLength(20).IsRequired();
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        // A later notice of a topic takes the earlier one's place; what comes next settles everybody's of that thing.
        builder.HasIndex(x => new { x.AboutId, x.Topic, x.UserId, x.AgencyId }).IsUnique();
        // The home page reads a user's rows in an agency, newest first.
        builder.HasIndex(x => new { x.UserId, x.AgencyId, x.HappenedAtUtc });
        // The daily pass deletes an agency's old rows; an order that removes a record deletes the rows that lead to it.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.HappenedAtUtc });
        builder.HasIndex(x => x.RecordId);
    }
}

/// <summary>Each user's own to-dos (roadmap 4.4).</summary>
public sealed class OwnToDoConfiguration : IEntityTypeConfiguration<OwnToDo>
{
    public void Configure(EntityTypeBuilder<OwnToDo> builder)
    {
        builder.ToTable("OwnToDos");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Text).HasMaxLength(OwnToDo.TextMaxLength).IsRequired();
        builder.HasIndex(x => new { x.UserId, x.AgencyId, x.CreatedAtUtc });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.CreatedAtUtc });
    }
}

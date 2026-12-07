using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.Abstractions.Audit;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// Refused attempts at records whose restricted-record row is still to be decided (roadmap 1.3, D22; #505): a queue the
/// audit writer adds to and the background drain empties, so it holds a handful of rows at most.
/// </summary>
public sealed class RestrictedRefusalCheckConfiguration : IEntityTypeConfiguration<RestrictedRefusalCheck>
{
    public void Configure(EntityTypeBuilder<RestrictedRefusalCheck> builder)
    {
        builder.ToTable("RestrictedRefusalChecks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.RequestName).IsRequired().HasMaxLength(128);
        builder.Property(x => x.Kind).IsRequired().HasMaxLength(32);
        builder.Property(x => x.Source).IsRequired().HasMaxLength(16);
        builder.Property(x => x.ClientAddress).HasMaxLength(64);
        builder.Property(x => x.SessionId).HasMaxLength(64);
        builder.Property(x => x.Subjects).IsRequired();
        builder.Property(x => x.Grants).IsRequired();

        // The drain takes the due checks, oldest first.
        builder.HasIndex(x => new { x.NextAttemptUtc, x.OccurredOnUtc });
    }
}

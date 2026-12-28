using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The keys outside systems call in with (roadmap 1G.0 PR 3, D28): one row a key, never deleted, holding its identifier, a hash
/// of its secret and its dates. Every call finds its key by the identifier, unique across the installation, since the key is
/// what says which agency the call is for. The row takes no concurrency token of its own: every change but the time it was last
/// used goes through its connection, whose row version decides between two at once.
/// </summary>
public sealed class InterfaceKeyConfiguration : IEntityTypeConfiguration<InterfaceKey>
{
    public void Configure(EntityTypeBuilder<InterfaceKey> builder)
    {
        builder.ToTable("InterfaceKeys");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Identifier).HasMaxLength(InterfaceKey.IdentifierLength).IsRequired();
        builder.Property(x => x.Mode).HasConversion<string>().HasMaxLength(InterfaceKey.ModeMaxLength).IsRequired();
        builder.Property(x => x.SecretHash).HasMaxLength(InterfaceKey.HashLength).IsRequired();
        builder.Property(x => x.LastFour).HasMaxLength(InterfaceKey.LastFourLength).IsRequired();
        builder.Property(x => x.AllowedNetworks).HasMaxLength(InterfaceKeyNetworks.StoredMaxLength);
        builder.Property(x => x.StopReason).HasConversion<string>().HasMaxLength(InterfaceKey.StopReasonMaxLength).IsRequired();

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.Identifier).IsUnique();
        builder.HasIndex(x => x.ConnectionId);
    }
}

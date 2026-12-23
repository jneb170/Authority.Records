using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// The interface engine's mapping tables (roadmap 1G.0 PR 4): mapping versions, crosswalk entries and mapping samples; and the
/// keys systems call in with (PR 3). Kept in a file of their own so adding them moved no line of <c>AppDbContext.cs</c> that other documents cite.
/// </summary>
public partial class AppDbContext
{
    public DbSet<InterfaceMapping> InterfaceMappings => Set<InterfaceMapping>();
    public DbSet<InterfaceCrosswalkEntry> InterfaceCrosswalkEntries => Set<InterfaceCrosswalkEntry>();
    public DbSet<InterfaceMappingSample> InterfaceMappingSamples => Set<InterfaceMappingSample>();
    public DbSet<InterfaceKey> InterfaceKeys => Set<InterfaceKey>();
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// The calls for service and what the interface engine keeps of the records its messages name (roadmap 1G.0 PR 5a), the
/// suggestions made from them with where a report's values came from (PR 5b), the ledger of what left and what was held back
/// (PR 12a), the rules and send states of what is sent (PR 12b), and what the other systems say of a record (PR 13b). In a file of their own, as the mapping tables are,
/// so adding them moved no line of <c>AppDbContext.cs</c> that other documents cite.
/// </summary>
public partial class AppDbContext
{
    public DbSet<CallForService> CallsForService => Set<CallForService>();
    public DbSet<CallRemarks> CallRemarks => Set<CallRemarks>();
    public DbSet<CallIncidentLink> CallIncidentLinks => Set<CallIncidentLink>();
    public DbSet<InterfaceMessageRecord> InterfaceMessageRecords => Set<InterfaceMessageRecord>();
    public DbSet<InterfaceSuggestion> InterfaceSuggestions => Set<InterfaceSuggestion>();
    public DbSet<InterfaceRecordSource> InterfaceRecordSources => Set<InterfaceRecordSource>();
    public DbSet<InterfaceLedgerEntry> InterfaceLedgerEntries => Set<InterfaceLedgerEntry>();
    public DbSet<InterfaceRule> InterfaceRules => Set<InterfaceRule>();
    public DbSet<InterfaceSendState> InterfaceSendStates => Set<InterfaceSendState>();
    public DbSet<InterfaceConnectionHealth> InterfaceConnectionHealth => Set<InterfaceConnectionHealth>();
    public DbSet<InterfaceSentContent> InterfaceSentContents => Set<InterfaceSentContent>();
    public DbSet<InterfaceOutsideReference> InterfaceOutsideReferences => Set<InterfaceOutsideReference>();
    public DbSet<InterfaceSigningSecret> InterfaceSigningSecrets => Set<InterfaceSigningSecret>();
}

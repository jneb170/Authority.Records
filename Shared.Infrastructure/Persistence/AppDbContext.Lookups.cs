using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities.Lookups;
using Shared.Infrastructure.Persistence.Configurations;

namespace Shared.Infrastructure.Persistence;

/// <summary>State and national lookups (roadmap 1G.1): the operators and the lookup log. No table here holds anything of an answer.</summary>
public partial class AppDbContext
{
    public DbSet<LookupOperator> LookupOperators => Set<LookupOperator>();
    public DbSet<LookupOperatorChange> LookupOperatorChanges => Set<LookupOperatorChange>();
    public DbSet<Lookup> Lookups => Set<Lookup>();
    public DbSet<LookupSource> LookupSources => Set<LookupSource>();
    public DbSet<LookupToken> LookupTokens => Set<LookupToken>();

    /// <summary>
    /// What to say when two saves met on a rule of the lookups that the handlers check first and the database holds (roadmap 1G.1, D7, D33): one operator record in force for a
    /// person and for a state-issued ID, and one live connection to the state's switch. Null for any other failure. A conflict to read again and retry, as the engine's are.
    /// </summary>
    internal static string? LookupRace(DbUpdateException ex) => !IsUniqueViolation(ex.InnerException) ? null : ex.InnerException switch
    {
        Npgsql.PostgresException { ConstraintName: LookupOperatorConfiguration.OneIdIndex or LookupOperatorConfiguration.OnePersonIndex } => OperatorRaceMessage,
        Npgsql.PostgresException { ConstraintName: InterfaceConnectionConfiguration.OneLiveStateSwitchIndex } => SwitchRaceMessage,
        Microsoft.Data.Sqlite.SqliteException lite when lite.Message.Contains("LookupOperators.AgencyId", StringComparison.Ordinal) => OperatorRaceMessage,
        // The one unique index of that table that is on the agency alone.
        Microsoft.Data.Sqlite.SqliteException lite when lite.Message.Contains("failed: InterfaceConnections.AgencyId'", StringComparison.Ordinal) => SwitchRaceMessage,
        _ => null,
    };

    private const string OperatorRaceMessage = "Someone else recorded this person or this state-issued ID as an operator at the same moment. Read the operators again and retry.";
    private const string SwitchRaceMessage = "Another connection to the state's system went live at the same moment. Read the connections again and retry.";

    /// <summary>A lookup's sources and tokens are parts of it and no aggregates, so their jurisdiction and agency filters are named by hand.</summary>
    private void ApplyLookupFilters(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LookupSource>().HasQueryFilter(QueryFilterNames.Jurisdiction, x => x.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<LookupSource>().HasQueryFilter(QueryFilterNames.Agency, x => !IsAgencyScoped || x.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<LookupToken>().HasQueryFilter(QueryFilterNames.Jurisdiction, x => x.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<LookupToken>().HasQueryFilter(QueryFilterNames.Agency, x => !IsAgencyScoped || x.AgencyId == CurrentAgencyId);
    }
}

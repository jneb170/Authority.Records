using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Sqlite.Infrastructure.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Storage.Internal;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// Thin AppDbContext subclass kept so that tests can use DbContextOptions&lt;SqliteTestAppDbContext&gt;.
/// All SQLite-specific model overrides now live in AppDbContext.OnModelCreating, guarded by
/// Database.IsSqlite(), so this class no longer needs to add any.
/// <para>
/// On SQLite its schema is written from a script worked out once per model (<see cref="CachedSchemaSqliteDatabaseCreator"/>):
/// almost every integration test creates a database of its own, and working the statements out again each time was
/// most of the cost of creating one.
/// </para>
/// </summary>
public sealed class SqliteTestAppDbContext : AppDbContext
{
    public SqliteTestAppDbContext(
        DbContextOptions<SqliteTestAppDbContext> options,
        ITenantProvider tenantProvider,
        IDomainEventDispatcher dispatcher,
        Modules.Records.Application.Abstractions.IUserLookupService? userLookupService = null,
        Modules.Records.Application.Abstractions.IRecordAccessContext? recordAccess = null,
        Modules.Records.Application.Abstractions.IUserOrganization? organization = null,
        Microsoft.Extensions.Options.IOptions<Shared.Infrastructure.Maintenance.ApplicationMaintenanceOptions>? maintenanceOptions = null,
        Shared.Infrastructure.Audit.Integrity.AuditCustodyKeyRing? custodyKeys = null,
        Modules.Records.Application.Abstractions.Audit.IAuditIdentifierTokenizer? identifierTokenizer = null)
        : base(options, tenantProvider, dispatcher, userLookupService: userLookupService, recordAccess: recordAccess,
            organization: organization, maintenanceOptions: maintenanceOptions, identifierTokenizer: identifierTokenizer, custodyKeys: custodyKeys)
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
#pragma warning disable EF1001 // EF Core's own SQLite types, used by the tests only
        if (optionsBuilder.Options.Extensions.Any(e => e is SqliteOptionsExtension))
            optionsBuilder.ReplaceService<IRelationalDatabaseCreator, CachedSchemaSqliteDatabaseCreator>();
#pragma warning restore EF1001
    }
}

/// <summary>
/// SQLite's database creator, with the statements that create a model's tables worked out once and kept. EF Core
/// compares the whole model with an empty one and writes the SQL again for every <c>EnsureCreated</c> (about 90 ms of the
/// 115 ms a test database took); the statements depend on the model alone, so each later database only runs them. What
/// is run, and how (the same commands, logger and transaction handling), is unchanged.
/// </summary>
#pragma warning disable EF1001 // EF Core's own SQLite types, used by the tests only
public sealed class CachedSchemaSqliteDatabaseCreator(
    RelationalDatabaseCreatorDependencies dependencies,
    ISqliteRelationalConnection connection,
    IRawSqlCommandBuilder rawSqlCommandBuilder)
    : SqliteDatabaseCreator(dependencies, connection, rawSqlCommandBuilder)
{
    // By model instance, which EF Core shares between contexts configured alike, and by what the statements are for
    // (run now, or written out as a script).
    private static readonly ConditionalWeakTable<IModel, ConcurrentDictionary<MigrationsSqlGenerationOptions, Statement[]>> Kept = new();

    private readonly IRawSqlCommandBuilder _rawSqlCommandBuilder = rawSqlCommandBuilder;

    protected override IReadOnlyList<MigrationCommand> GetCreateTablesCommands(
        MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default)
    {
        var context = Dependencies.CurrentContext.Context;
        var statements = Kept.GetOrCreateValue(context.Model).GetOrAdd(
            options,
            _ => base.GetCreateTablesCommands(options).Select(c => new Statement(c.CommandText, c.TransactionSuppressed)).ToArray());

        return statements
            .Select(s => new MigrationCommand(_rawSqlCommandBuilder.Build(s.Text), context, Dependencies.CommandLogger, s.TransactionSuppressed))
            .ToArray();
    }

    private sealed record Statement(string Text, bool TransactionSuppressed);
}
#pragma warning restore EF1001

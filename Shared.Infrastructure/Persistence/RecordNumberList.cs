using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Keeps the list of numbers in use (<see cref="RecordNumberInUse"/>, roadmap 3.10, <c>Documents/specs/3.10-record-numbers.md</c>): with every save
/// that gives, changes or removes the number of an incident, an arrest or a citation (<see cref="ApplyAsync"/>), and once at every start for
/// whatever was written another way (<see cref="RunAsync"/>).
/// </summary>
public static class RecordNumberList
{
    internal const string Table = "RecordNumbersInUse";
    internal const string UniqueIndex = "IX_RecordNumbersInUse_Number";

    /// <summary>The unique index on incidents' numbers as typed, from before the list. The previous image relies on it.</summary>
    private const string IncidentsIndex = "IX_Incidents_JurisdictionId_AgencyId_IncidentNum";

    /// <param name="RecordType">One of <see cref="InvolvementOwnerTypes"/>.</param>
    /// <param name="NumberColumn">The property, and column, that holds the number as typed.</param>
    private sealed record Source(string RecordType, Type Entity, string Table, string NumberColumn);

    /// <summary>The records that have an agency number. Another kind joins by a line here and a record type.</summary>
    private static readonly IReadOnlyList<Source> Sources =
    [
        new(InvolvementOwnerTypes.Incident, typeof(Incident), "Incidents", nameof(Incident.IncidentNum)),
        new(InvolvementOwnerTypes.Arrest, typeof(Arrest), "Arrests", nameof(Arrest.ArrestNum)),
        new(InvolvementOwnerTypes.Citation, typeof(Citation), "Citations", nameof(Citation.CitationNum)),
    ];

    private static readonly IReadOnlyDictionary<Type, Source> SourceOf = Sources.ToDictionary(s => s.Entity);

    // ---- With every save ----

    /// <summary>
    /// Writes to the list what this save does to its records' numbers. A number already in use then collides on <see cref="UniqueIndex"/>, however two
    /// saves meet, and the save is refused whole (<see cref="RefusalOf"/>).
    /// </summary>
    internal static async Task ApplyAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        List<(EntityEntry Entry, Source Source)> records = [];
        Dictionary<Guid, EntityEntry<RecordNumberInUse>> tracked = [];
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.Entity is RecordNumberInUse row)
                tracked[row.RecordId] = db.Entry(row);
            else if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                     && SourceOf.TryGetValue(entry.Entity.GetType(), out var source))
                records.Add((entry, source));
        }

        HashSet<(Guid Jurisdiction, Guid Agency, string Type, string Number)> givenUp = [];
        foreach (var (entry, source) in records)
        {
            var record = (AggregateRoot)entry.Entity;
            var number = entry.Property(source.NumberColumn);
            var before = entry.State == EntityState.Added ? null : RecordNumberKey.Of((string?)number.OriginalValue);
            var after = entry.State == EntityState.Deleted ? null : RecordNumberKey.Of((string?)number.CurrentValue);
            // A row already here is this context's own from a save before, which may have failed and is tried again with another number.
            var known = tracked.TryGetValue(record.Id, out var trackedRow);
            if (before == after && !known)
                continue;

            var row = known
                ? trackedRow!.State is EntityState.Deleted or EntityState.Detached ? null : trackedRow.Entity
                : before is null ? null
                : await db.RecordNumbersInUse.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.RecordId == record.Id, cancellationToken);
            if (row?.Number == after)
                continue;

            if (row is { Occurrence: RecordNumberInUse.Holder })
                givenUp.Add((row.JurisdictionId, row.AgencyId, row.RecordType, row.Number));
            if (after is null)
            {
                if (row is not null)
                    db.RecordNumbersInUse.Remove(row);
            }
            else if (row is not null)
                row.Renumber(after);
            else
                db.RecordNumbersInUse.Add(new RecordNumberInUse(
                    ((IMultiTenant)entry.Entity).JurisdictionId, ((IAgencyOwned)entry.Entity).AgencyId, source.RecordType, record.Id, after));
        }

        // A number two records shared before the list was made, and the one that held it has let it go: the next holds it, so it never looks free.
        foreach (var (jurisdiction, agency, type, number) in givenUp)
        {
            var sharing = await db.RecordNumbersInUse.IgnoreQueryFilters()
                .Where(r => r.JurisdictionId == jurisdiction && r.AgencyId == agency && r.RecordType == type && r.Number == number)
                // Thousands can share one (NONE, say). This save changes no more of them than it has records, so the next in line is among these.
                .OrderBy(r => r.Occurrence).Take(records.Count + 1)
                .ToListAsync(cancellationToken);
            // As this save leaves them: the rows it changes come back as they stand here, not as they are stored.
            sharing.RemoveAll(r => r.Number != number || db.Entry(r).State == EntityState.Deleted);
            if (sharing.Count > 0 && sharing.TrueForAll(r => r.Occurrence != RecordNumberInUse.Holder))
                sharing.MinBy(r => r.Occurrence)!.BecomeHolder();
        }
    }

    /// <summary>What the user is told when <paramref name="failure"/> is a number already in use; null when it is something else.</summary>
    internal static DomainException? RefusalOf(AppDbContext db, DbUpdateException failure)
    {
        if (!AppDbContext.IsUniqueViolation(failure.InnerException) || !OnANumber(failure.InnerException))
            return null;

        // The database doesn't say which of the save's rows collided, so a save that numbered several records names none.
        List<(string Type, string? Number)> numbered = [];
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified) || !SourceOf.TryGetValue(entry.Entity.GetType(), out var source))
                continue;
            var number = entry.Property(source.NumberColumn);
            var now = RecordNumberKey.Of((string?)number.CurrentValue);
            if (now is not null && (entry.State == EntityState.Added || now != RecordNumberKey.Of((string?)number.OriginalValue)))
                numbered.Add((source.RecordType, ((string?)number.CurrentValue)!.Trim()));
        }

        var types = numbered.Select(n => n.Type).Distinct().ToList();
        return RecordNumberTaken.Refusal(
            types.Count == 1 ? types[0] : null, numbered.Count == 1 ? numbered[0].Number : null, failure);
    }

    private static bool OnANumber(Exception? inner) => inner switch
    {
        Npgsql.PostgresException pg => pg.ConstraintName is UniqueIndex or IncidentsIndex,
        Microsoft.Data.Sqlite.SqliteException lite =>
            lite.Message.Contains($"{Table}.{nameof(RecordNumberInUse.Number)}", StringComparison.Ordinal)
            || lite.Message.Contains("Incidents.IncidentNum", StringComparison.Ordinal),
        _ => false,
    };

    // ---- At every start ----

    /// <summary>
    /// Brings the list up to date, after the migrations and before anything can create a record. A failure is not swallowed: without the list nothing
    /// refuses a second use, so the start fails with it.
    /// </summary>
    public static async Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var shared = await SyncAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), cancellationToken);
        if (shared > 0)
            logger.LogWarning(
                "{Count} records have a number that another record of their type already had. None was changed: a records clerk finds them under Duplicate numbers.", shared);
    }

    /// <summary>
    /// The first fill of the list, and at every later start what was written without it: by an older image during a rollback, by a court order's own
    /// statements, or in a database put back from a backup. Three statements in one transaction; a list that is up to date is left as it is, and no record is
    /// changed. Returns how many records share a number with the one that holds it.
    /// </summary>
    internal static async Task<int> SyncAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var timeout = db.Database.GetCommandTimeout();
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            foreach (var statement in Statements(db.Database.IsNpgsql()))
                await db.Database.ExecuteSqlRawAsync(statement, [RecordNumberKey.Blanks], cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return await db.RecordNumbersInUse.IgnoreQueryFilters().CountAsync(r => r.Occurrence > RecordNumberInUse.Holder, cancellationToken);
        }
        finally
        {
            db.Database.SetCommandTimeout(timeout);
        }
    }

    /// <summary>What <see cref="SyncAsync"/> runs, in order.</summary>
    internal static IEnumerable<string> Statements(bool postgres)
    {
        // For this transaction only. Told that the list is empty, as after a first fill that was stopped half-way, PostgreSQL may choose to go through it once for
        // each record, while this fill makes it longer: past the ten minutes above in a large database, so the next start would fail too. Each join here can read it once.
        if (postgres)
            yield return "SET LOCAL enable_nestloop = off";

        // The key of RecordNumberKey.Of: {0} is its blanks, and both databases put only a to z in capitals here (SQLite always, PostgreSQL by the "C" collation).
        string Key(string column) => postgres ? $"""upper(btrim("{column}", {"{0}"}) COLLATE "C")""" : $"""upper(trim("{column}", {"{0}"}))""";
        var numbered = string.Join(" UNION ALL ", Sources.Select(s =>
            $"""
            SELECT "Id" AS "RecordId", "JurisdictionId", "AgencyId", '{s.RecordType}' AS "RecordType", {Key(s.NumberColumn)} AS "Number", "CreatedAt", "RecordNumber"
            FROM "{s.Table}" WHERE {Key(s.NumberColumn)} <> ''
            """));
        const string sameNumber =
            """a."JurisdictionId" = b."JurisdictionId" AND a."AgencyId" = b."AgencyId" AND a."RecordType" = b."RecordType" AND a."Number" = b."Number" """;

        // Rows whose record is gone, or has another number or none.
        yield return
            $"""
            DELETE FROM "{Table}" AS a WHERE NOT EXISTS (
                SELECT 1 FROM ({numbered}) AS b WHERE a."RecordId" = b."RecordId" AND {sameNumber})
            """;

        // Records without a row, after those that have the number already, the oldest first. The highest occurrences are read once, before the first row goes in:
        // asked for each record, the first fill would read, for each, all that this statement has written before it (minutes at 100,000 records).
        yield return
            $"""
            INSERT INTO "{Table}" ("RecordId", "JurisdictionId", "AgencyId", "RecordType", "Number", "Occurrence")
            SELECT a."RecordId", a."JurisdictionId", a."AgencyId", a."RecordType", a."Number",
                COALESCE(b."Last", 0)
                + ROW_NUMBER() OVER (PARTITION BY a."JurisdictionId", a."AgencyId", a."RecordType", a."Number" ORDER BY a."CreatedAt", a."RecordNumber", a."RecordId")
            FROM ({numbered}) AS a
            LEFT JOIN (
                SELECT "JurisdictionId", "AgencyId", "RecordType", "Number", MAX("Occurrence") AS "Last" FROM "{Table}"
                GROUP BY "JurisdictionId", "AgencyId", "RecordType", "Number") AS b ON {sameNumber}
            WHERE NOT EXISTS (SELECT 1 FROM "{Table}" AS c WHERE c."RecordId" = a."RecordId")
            ON CONFLICT DO NOTHING
            """;

        // A shared number whose holder went: the next one holds it. The lowest occurrences are read once, for the same reason.
        yield return
            $"""
            UPDATE "{Table}" SET "Occurrence" = 1 WHERE ("JurisdictionId", "AgencyId", "RecordType", "Number", "Occurrence") IN (
                SELECT "JurisdictionId", "AgencyId", "RecordType", "Number", MIN("Occurrence") FROM "{Table}"
                GROUP BY "JurisdictionId", "AgencyId", "RecordType", "Number" HAVING MIN("Occurrence") > 1)
            """;
    }
}

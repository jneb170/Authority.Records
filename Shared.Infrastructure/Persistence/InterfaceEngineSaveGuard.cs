using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Roadmap 1G.0, D24: no interface engine worker ever saves an incident, an arrest, a citation, a field contact or a case, but the one draft
/// report it starts for an officer where the agency has chosen that (D17). Run first in every
/// save of <see cref="AppDbContext"/>; inside an <see cref="InterfaceEngineWork"/> scope a tracked change to one of those
/// records or to any row that is part of one fails the whole save. Such a save has no user, so the lock and the review
/// freeze would let it through and the change would carry nobody's name.
/// </summary>
/// <remarks>
/// <para>
/// Part of a record, broadly on purpose (an engine worker writes only the engine's own tables): a row the review freezes
/// cover (a narrative, an involvement); a table the court-order catalog classes as part of an incident, arrest, citation,
/// field contact or case; a row that names a record by a column (<see cref="NamingColumns"/>, or an owner type and id, as the review
/// freeze's coverage test reads them), so who may see a record (its restrictions, grants and access list) is covered too;
/// a row whose foreign key leads, at any depth, to any of these; and a row owned by one.
/// </para>
/// <para>
/// What an outside system sends reaches a record only as a suggestion a person accepts as themselves (D15), outside the
/// engine's scope. A later PR whose worker writes a row that names a record without being part of what it says (as PR 13b's
/// outside references, D24) adds the row's type to <see cref="NotRecordContent"/>, with the reason. Bulk SQL bypasses the
/// tracker: no engine code uses it on those tables.
/// </para>
/// <para>
/// The one exception (D17): while <see cref="InterfaceEngineWork.DraftId"/> names a report, a save may add that report, as a draft, with its
/// reporting officer, its link to the call and where it came from, all by nobody, and the read models' copies of it
/// (<see cref="IsPartOfTheDraft"/>). A change to it, and any other row of a record, is refused as ever.
/// </para>
/// </remarks>
internal static class InterfaceEngineSaveGuard
{
    /// <summary>The records an engine worker never saves.</summary>
    internal static readonly IReadOnlySet<Type> Records = new HashSet<Type>
    {
        typeof(Incident), typeof(Arrest), typeof(Citation), typeof(FieldContact), typeof(Case),
    };

    /// <summary>Columns that name one of <see cref="Records"/> (or, <c>RecordId</c>, any record) on a row of another table.</summary>
    internal static readonly IReadOnlySet<string> NamingColumns = new HashSet<string>(StringComparer.Ordinal)
    {
        "IncidentId", "PrimaryIncidentId", "OfIncidentId", "ArrestId", "CitationId", "FieldContactId", "CaseId", "RecordId",
    };

    /// <summary>Rows that name one of <see cref="Records"/> and are not part of what it says, which an engine worker may write.</summary>
    internal static readonly IReadOnlySet<Type> NotRecordContent = new HashSet<Type>
    {
        // Says which record a message was about, for a later search or hold (D36, PR 5a). It adds nothing to the record, and no
        // reader of the record reads it.
        typeof(InterfaceMessageRecord),
        // Proposes a change to a report, or names the one a person made by accepting it (D14, PR 5b): it changes neither, and a worker
        // that answered one would still make no report. Where a report came from is part of it, and is refused: InterfaceRecordSource.
        typeof(InterfaceSuggestion),
        // Says that a record left or was held back (D33, D38, PR 12a), and which people a message named. The record does not say so
        // itself, and no reader of the record reads it.
        typeof(InterfaceLedgerEntry), typeof(InterfaceLedgerPerson),
        // Says where a record stands with a connection (D21, PR 12b): due, tried, sent. The record does not say so itself, and no reader of
        // the record reads it.
        typeof(InterfaceSendState),
        // Holds what a message that left said (D32, PR 12b): a copy, encrypted, that no reader of the record reads.
        typeof(InterfaceSentContent),
        // Says what a jail's system says of an arrest it was sent (D24, PR 13b). It is shown on the arrest's page beside its source, and is no field of the
        // arrest: the report, its review and its prints say nothing of it.
        typeof(InterfaceOutsideReference),
    };

    /// <summary>The tables the court-order catalog classes as part of an incident, arrest, citation, field contact or case.</summary>
    private static readonly IReadOnlySet<string> PartOfRecordTables = CourtOrderStoreCatalog.All
        .Where(s => (s.Class is CourtOrderStoreClass.Subject or CourtOrderStoreClass.PartOf)
                    && (s.BelongsTo ?? s.Table) is "Incidents" or "Arrests" or "Citations" or "FieldContacts" or "Cases")
        .Select(s => s.Table)
        .ToHashSet(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<IEntityType, bool> Decided = new();

    public static void Apply(ChangeTracker tracker)
    {
        if (!InterfaceEngineWork.IsActive)
            return;

        var refused = tracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(e => IsRecordContent(e.Metadata) && !IsPartOfTheDraft(e, InterfaceEngineWork.DraftId))
            .Select(e => e.Metadata.ClrType.Name)
            .Distinct()
            .ToList();
        if (refused.Count > 0)
            throw new InvalidOperationException(
                "An interface engine worker may not save an incident, arrest, citation, field contact or case, or a part of one (roadmap 1G.0, D24): "
                + string.Join(", ", refused) + ". What an outside system sends reaches a record only as a suggestion a person accepts, or a draft made for an officer (D17).");
    }

    /// <summary>Whether <paramref name="entry"/> is what making the draft <paramref name="draftId"/> adds, and nothing more (D17).</summary>
    private static bool IsPartOfTheDraft(EntityEntry entry, Guid? draftId)
    {
        if (draftId is not { } id)
            return false;
        // The projections of the draft, written while its save's events are delivered.
        if (entry.Metadata.GetTableName() is { } table && CopiesOfIncidents.Contains(table))
            return entry.State != EntityState.Deleted && entry.Property("IncidentId").CurrentValue is Guid of && of == id;
        return entry.State == EntityState.Added && entry.Entity switch
        {
            Incident report => report.Id == id && report.Status == RecordStatus.Draft,
            OfficerOfRecord officer => officer.OwnerType == RestrictableRecordTypes.Incident && officer.OwnerId == id && officer.NamedByUserId == Guid.Empty,
            CallIncidentLink link => link.IncidentId == id && link.LinkedByUserId == Guid.Empty,
            InterfaceRecordSource source => source.RecordId == id && source.MadeRecord && source.AcceptedByUserId == Guid.Empty,
            _ => false,
        };
    }

    /// <summary>The statistics' copies of a report, which name it by its id.</summary>
    private static readonly IReadOnlySet<string> CopiesOfIncidents = new HashSet<string>(StringComparer.Ordinal) { "IncidentFacts" };

    /// <summary>Whether a row of <paramref name="type"/> is one of <see cref="Records"/> or part of one.</summary>
    internal static bool IsRecordContent(IEntityType type) => Decided.GetOrAdd(type, t => Decide(t, []));

    private static bool Decide(IEntityType type, HashSet<IEntityType> visiting)
    {
        var clr = type.ClrType;
        if (NotRecordContent.Contains(clr))
            return false;
        if (Records.Contains(clr))
            return true;
        if (IncidentReviewFreeze.CoveredChildTypes.Any(t => t.IsAssignableFrom(clr))
            || ArrestReviewFreeze.CoveredChildTypes.Any(t => t.IsAssignableFrom(clr)))
            return true;
        if (type.GetTableName() is { } table && PartOfRecordTables.Contains(table))
            return true;
        if (type.GetProperties().Any(p => NamingColumns.Contains(p.Name))
            || (type.FindProperty("OwnerType") is not null && type.FindProperty("OwnerId") is not null))
            return true;

        // A cycle is decided by the other paths of the types in it.
        if (!visiting.Add(type))
            return false;
        // A row whose foreign key leads, at any depth, to a record or a part of one; an owned row is part of its owner.
        return type.GetForeignKeys().Any(fk => fk.PrincipalEntityType != type && Decide(fk.PrincipalEntityType, visiting))
               || (type.IsOwned() && type.FindOwnership() is { } ownership && Decide(ownership.PrincipalEntityType, visiting));
    }
}

using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// A request that acts on records which exist already (roadmap 1.3, PR 5, third part): it names each one, and
/// <c>RecordScopeBehavior</c> refuses it unless the scope at which the user holds the request's permission covers every
/// record named. A link names both records; a narrative, a person on a report or a case's task names what it hangs off.
/// The incident an arrest or citation is linked to or unlinked from is named for reading only
/// (<see cref="RecordTarget.ReadSuffices"/>): the user must be able to read it, and the scope of the request's permission
/// need not reach it (the owner's decision of 8 December 2026).
/// </summary>
/// <remarks>
/// A target the request leaves empty (<see cref="Guid.Empty"/>, an absent optional link) is skipped: validation answers it.
/// <c>RecordScopeCoverageTests</c> fails for a request whose permission takes a scope narrower than agency and that neither
/// implements this, nor carries <see cref="CreatesRecordAttribute"/> or <see cref="ScopeCheckedInHandlerAttribute"/>.
/// </remarks>
public interface ITargetsRecords
{
    /// <summary>The records the request acts on.</summary>
    IEnumerable<RecordTarget> Targets { get; }
}

/// <summary>What a <see cref="RecordTarget"/> names, and so how its record is found.</summary>
public enum RecordTargetKind
{
    /// <summary>An incident, by id.</summary>
    Incident = 1,

    /// <summary>An arrest, by id.</summary>
    Arrest,

    /// <summary>A citation, by id.</summary>
    Citation,

    /// <summary>A case, by id: covered by its assigned unit, else its incident's, and its incident's grants.</summary>
    Case,

    /// <summary>A record by its owner type (<c>Incident</c>, <c>Arrest</c>, <c>Citation</c>, <c>FieldContact</c>, or an index type) and id.</summary>
    Owner,

    /// <summary>An incident, arrest, citation or field contact of the type <see cref="RecordTarget.Type"/> by its record number.</summary>
    RecordNumber,

    /// <summary>A narrative: every record it is on.</summary>
    Narrative,

    /// <summary>A person, location, item or vehicle on a report: the report.</summary>
    Involvement,

    /// <summary>A case's task: the case.</summary>
    CaseTask,

    /// <summary>A case's activity entry: the case.</summary>
    CaseActivity,

    /// <summary>A case's prosecutor filing: the case.</summary>
    CaseFiling,

    /// <summary>A victim's pseudonym: the report it is on.</summary>
    Pseudonym,

    /// <summary>A unit of the agency: covered by unit and division scope when it is in the user's subtree, and by agency scope.</summary>
    Unit,

    /// <summary>An attachment (roadmap 1.8, D33): the record it is on, removed or not.</summary>
    Attachment,

    /// <summary>A field contact, by id (roadmap 1.17, D17).</summary>
    FieldContact,
}

/// <summary>One record a request acts on (<see cref="ITargetsRecords"/>).</summary>
/// <param name="Kind">What <paramref name="Id"/> (or <paramref name="Number"/>) names.</param>
/// <param name="Id">The record's or part's id; <see cref="Guid.Empty"/> for one named by number.</param>
/// <param name="Type">The owner type for <see cref="RecordTargetKind.Owner"/> and <see cref="RecordTargetKind.RecordNumber"/>.</param>
/// <param name="Number">The record number for <see cref="RecordTargetKind.RecordNumber"/>.</param>
/// <param name="DeletedOrNot">
/// Found whether deleted or not, for whoever may read its type (a NIBRS report's source: recording the state's deletion of a
/// deleted record's report is the records unit's, which holds no delete permission, D42); otherwise a deleted record is
/// found only for a user who sees deleted records of its type (D30).
/// </param>
/// <param name="ReadSuffices">
/// The request only names it, as the incident an arrest or citation is linked to or unlinked from: it must be one the user can
/// read, and the scope at which they hold the request's permission need not reach it (the owner's decision of 8 December
/// 2026, on 1.3 PR 6: a second officer, or the investigator assigned the case, makes the arrest on another officer's report).
/// The arrest or citation itself is still named in full. Only an incident is named this way (<see cref="LinkedIncident"/>).
/// </param>
public readonly record struct RecordTarget(
    RecordTargetKind Kind, Guid Id, string? Type = null, long? Number = null, bool DeletedOrNot = false, bool ReadSuffices = false)
{
    public static RecordTarget Incident(Guid id) => new(RecordTargetKind.Incident, id);
    public static RecordTarget Arrest(Guid id) => new(RecordTargetKind.Arrest, id);
    public static RecordTarget Citation(Guid id) => new(RecordTargetKind.Citation, id);
    public static RecordTarget Case(Guid id) => new(RecordTargetKind.Case, id);
    public static RecordTarget Narrative(Guid id) => new(RecordTargetKind.Narrative, id);
    public static RecordTarget Involvement(Guid id) => new(RecordTargetKind.Involvement, id);
    public static RecordTarget CaseTask(Guid id) => new(RecordTargetKind.CaseTask, id);
    public static RecordTarget CaseActivity(Guid id) => new(RecordTargetKind.CaseActivity, id);
    public static RecordTarget CaseFiling(Guid id) => new(RecordTargetKind.CaseFiling, id);
    public static RecordTarget Pseudonym(Guid id) => new(RecordTargetKind.Pseudonym, id);
    public static RecordTarget Unit(Guid id) => new(RecordTargetKind.Unit, id);
    public static RecordTarget Attachment(Guid id) => new(RecordTargetKind.Attachment, id);
    public static RecordTarget FieldContact(Guid id) => new(RecordTargetKind.FieldContact, id);

    /// <summary>A record by its owner type (<c>Incident</c>, <c>Arrest</c>, <c>Citation</c>, <c>FieldContact</c>, <c>Name</c>, ...) and id.</summary>
    public static RecordTarget Owner(string? type, Guid id) => new(RecordTargetKind.Owner, id, type);

    /// <summary>An incident, arrest, citation or field contact by its record number.</summary>
    public static RecordTarget ByNumber(string type, long number) => new(RecordTargetKind.RecordNumber, Guid.Empty, type, number);

    /// <summary>The record a NIBRS report is built from.</summary>
    public static RecordTarget NibrsSource(NibrsReportSourceKind kind, Guid id) => kind switch
    {
        NibrsReportSourceKind.Arrest => Arrest(id) with { DeletedOrNot = true },
        NibrsReportSourceKind.Citation => Citation(id) with { DeletedOrNot = true },
        _ => Incident(id) with { DeletedOrNot = true },
    };

    /// <summary>
    /// The incident an arrest or citation is linked to, unlinked from, or reported as the arrestee of, by id: named for reading
    /// only (<see cref="ReadSuffices"/>).
    /// </summary>
    public static RecordTarget LinkedIncident(Guid id) => Incident(id) with { ReadSuffices = true };

    /// <summary>Each of <paramref name="ids"/> as a <see cref="LinkedIncident"/>, none for a null list.</summary>
    public static IEnumerable<RecordTarget> LinkedIncidents(IEnumerable<Guid>? ids) => ids?.Select(LinkedIncident) ?? [];

    /// <summary>Each of <paramref name="numbers"/> as a linked incident by its record number (<see cref="ReadSuffices"/>), none for a null list.</summary>
    public static IEnumerable<RecordTarget> LinkedIncidentNumbers(IEnumerable<long>? numbers)
        => numbers?.Select(n => ByNumber(InvolvementOwnerTypes.Incident, n) with { ReadSuffices = true }) ?? [];

    /// <summary>True when the request named nothing here (an empty id, an absent optional link): skipped, validation answers it.</summary>
    public bool IsEmpty => Kind == RecordTargetKind.RecordNumber ? Number is null : Id == Guid.Empty;
}

/// <summary>
/// The request makes a new record rather than acting on one that exists (roadmap 1.3, PR 5, third part), so there is no
/// record to check its permission's scope against; the new record is its author's (an author grant) and owned by their
/// unit. A request that also acts on existing records (a new arrest linked to incidents) implements
/// <see cref="ITargetsRecords"/> for them as well.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CreatesRecordAttribute : Attribute;

/// <summary>
/// The handler applies the scope of the request's permission itself (roadmap 1.3, PR 5, third part): a list or queue that
/// shows only the records the user's scope covers, or a request whose records are found only as it runs.
/// <paramref name="why"/> says how, for the reviewer and for <c>RecordScopeCoverageTests</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ScopeCheckedInHandlerAttribute(string why) : Attribute
{
    public string Why { get; } = why;
}

using System.Security.Cryptography;
using System.Text.Json;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Incidents.Commands.StartReport;

/// <summary>
/// Saves a whole new draft report at once, all of it or none (roadmap 4.13, entry by type, E19 to E24): the report, its place
/// (one that exists or a new one), its people and organizations (each one that exists, a new one or an unidentified person)
/// with their roles and the report's own details of them, its charges and its narrative. It sends the commands that exist,
/// inside one transaction on one context (<see cref="ISharedSaveScope"/>), so each part passes the permission, record scope,
/// demo limit and validation it would pass alone.
/// <para>
/// Before anything is used it refuses what can be refused (the start key, the shape, each part's field rules, each part's
/// permission, the demo limit for the whole request), then asks every duplicate question at once
/// (<see cref="ReportPossibleDuplicatesException"/>); the answers come back in the next send: for the place and for each new
/// person in the fields their own creates take (<c>ConfirmedDifferentFrom</c>, <c>ReviewedMatchNameIds</c>,
/// <c>NotDuplicateReason</c>), for two new people of one request in <see cref="StartReportPerson.DifferentFromRefs"/>, and for
/// the report itself in <see cref="NotTheSameReportAs"/>. "Use this one" is the same request with the record's id in place of
/// the new entry.
/// </para>
/// <para>
/// <see cref="StartKey"/> is made by the entry page when it opens and sent with every try (E22): the report keeps it with a
/// digest of the request, so a request sent twice saves once.
/// </para>
/// </summary>
/// <param name="OccurredOn">When it occurred, a UTC instant the page converted in <paramref name="OccurredOnTimeZoneId"/>'s zone.</param>
/// <param name="OccurredTo">The end of the time it occurred over, likewise.</param>
/// <param name="Officers">The officers of record; null names the writer as the reporting officer, as a create does.</param>
/// <param name="NotTheSameReportAs">The reports the user was shown as possibly the same call and said are not.</param>
[CreatesRecord]
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change)]
public sealed record StartReportCommand(
    Guid StartKey,
    IncidentDetails Details,
    DateTime? ReportedOn = null,
    Guid? FromCallId = null,
    Guid? EntryTypeId = null,
    DateTime? OccurredOn = null,
    string? OccurredOnTimeZoneId = null,
    DateTime? OccurredTo = null,
    IReadOnlyList<OfficerChoice>? Officers = null,
    IReadOnlyList<Guid>? ChargeIds = null,
    StartReportPlace? Place = null,
    IReadOnlyList<StartReportPerson>? People = null,
    StartReportNarrative? Narrative = null,
    IReadOnlyList<Guid>? NotTheSameReportAs = null) : IRequest<StartReportResult>, IAuditSubjectSource
{
    /// <summary>The most people and organizations one request carries.</summary>
    public const int MaxPeople = 50;

    /// <summary>The most roles one person has in one request.</summary>
    public const int MaxRolesPerPerson = 5;

    /// <summary>The most charges one request carries.</summary>
    public const int MaxCharges = 50;

    /// <summary>The longest key the page makes up for a new entry.</summary>
    public const int MaxRefLength = 64;

    /// <summary>
    /// The report is new, so a refused request names what it was to be made from: the call, the place and the people that exist, no more of
    /// them than a request may carry, since one that carries more is refused after this is asked.
    /// </summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        AuditSubjects.ByIds((AuditSubjects.CallForService, FromCallId), (AuditSubjects.Location, Place?.LocationId))
            .Concat((People ?? []).Where(p => p?.NameId is not null).Take(MaxPeople)
                .Select(p => AuditSubject.ById(AuditSubjects.Name, p.NameId!.Value)));

    /// <summary>The request holds typed text about people; keep it out of logs.</summary>
    public override string ToString() =>
        $"{nameof(StartReportCommand)} {{ StartKey = {StartKey}, People = {People?.Count ?? 0}, Charges = {ChargeIds?.Count ?? 0}, NewPlace = {Place?.New is not null}, Narrative = {Narrative is not null} }}";

    private static readonly JsonSerializerOptions DigestOptions = new() { WriteIndented = false };

    /// <summary>
    /// The digest the report keeps of the request it was saved from (E22): the whole request, the answers to its duplicate
    /// questions included, keyed by its own start key. 64 characters. The same request gives the same digest; one with
    /// anything added or changed gives another.
    /// </summary>
    internal string Digest() =>
        Convert.ToHexString(HMACSHA256.HashData(StartKey.ToByteArray(), JsonSerializer.SerializeToUtf8Bytes(this, DigestOptions)));
}

/// <summary>The report's place: one in the location index (<paramref name="LocationId"/>) or a new one (<paramref name="New"/>), never both.</summary>
/// <param name="New">The new location as its own create takes it; its duplicate check is always asked for here.</param>
public sealed record StartReportPlace(Guid? LocationId = null, CreateLocationCommand? New = null);

/// <summary>
/// A person or organization on the report: one in the name index (<paramref name="NameId"/>) or a new one
/// (<paramref name="New"/>, an unidentified person included), never both, in one role or more.
/// </summary>
/// <param name="Ref">The key the page made up for the entry, unique in the request; required for a new one. Questions and the answer name the entry by it.</param>
/// <param name="DifferentFromRefs">Other new entries of this request the user was shown as possibly the same person and said are not.</param>
public sealed record StartReportPerson(
    string? Ref,
    Guid? NameId = null,
    CreateNameCommand? New = null,
    IReadOnlyList<StartReportRole>? Roles = null,
    IReadOnlyList<string>? DifferentFromRefs = null);

/// <summary>One role of a person on the report, with the report's own details of them in it (what <c>UpdateReportPersonCommand</c> saves).</summary>
public sealed record StartReportRole(
    Guid RoleId,
    bool? StatementTaken = null,
    int? EstimatedAgeLow = null,
    int? EstimatedAgeHigh = null,
    string? DescriptionAtTime = null)
{
    /// <summary>Whether the role carries any of the report's own details, so the person's row is saved after the link.</summary>
    internal bool HasDetails => StatementTaken is not null || EstimatedAgeLow is not null || EstimatedAgeHigh is not null || !string.IsNullOrWhiteSpace(DescriptionAtTime);

    /// <summary>The description is free text about a person; keep it out of logs.</summary>
    public override string ToString() => $"{nameof(StartReportRole)} {{ RoleId = {RoleId} }}";
}

/// <summary>The report's narrative, as its own create takes it.</summary>
public sealed record StartReportNarrative(string Title, string Content, Guid? KindId = null)
{
    /// <summary>The narrative is free text; keep it out of logs.</summary>
    public override string ToString() => $"{nameof(StartReportNarrative)} {{ KindId = {KindId} }}";
}

/// <summary>The report a start request ended on.</summary>
/// <param name="AlreadyStarted">True when the request had been saved before (the same start key and digest): this is that report, and nothing was saved now.</param>
/// <param name="Linked">The new people the agency's automatic linking found in the index: the existing record was used and nothing was created.
/// Empty where <paramref name="AlreadyStarted"/>: a report doesn't keep whom its save linked.</param>
public sealed record StartReportResult(Guid IncidentId, long RecordNumber, bool AlreadyStarted, IReadOnlyList<StartReportLinked> Linked) : IAuditSubjects
{
    /// <summary>
    /// The report, for the row of a request that saved nothing because it had been saved before. A report saved now names none: the change
    /// rows of its parts are its trail, and an answer that names a record gets a row beside them (<c>AuditBehavior</c>, D5).
    /// </summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => AlreadyStarted ? [new AuditSubject(AuditSubjects.Incident, IncidentId, RecordNumber)] : [];
}

/// <summary>A new person of the request who was linked to a record that exists, by the page's key.</summary>
/// <param name="DetailsNotKept">The typed fields the existing record does not hold, by display name: they wait on it as a proposed update. Names only, never values.</param>
public sealed record StartReportLinked(string Ref, long NameRecordNumber, IReadOnlyList<string> DetailsNotKept);

using System.Security.Cryptography;
using System.Text.Json;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Vehicles.Commands;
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
    IReadOnlyList<Guid>? NotTheSameReportAs = null,
    IReadOnlyList<StartReportItem>? Property = null,
    IReadOnlyList<StartReportVehicle>? Vehicles = null,
    IReadOnlyList<StartReportOffense>? Offenses = null,
    IReadOnlyList<StartReportOffender>? Offenders = null,
    bool UnknownOffender = false,
    IReadOnlyList<StartReportVictim>? Victims = null,
    bool? CargoTheft = null,
    // Never kept in the audit log, as the section's own save keeps none of it: it says whether the report is family violence.
    [property: AuditRedact(AuditMask.Omit)] StartReportFamilyViolence? FamilyViolence = null,
    IReadOnlyList<StartReportFilledAnswer>? FilledAnswers = null) : IRequest<StartReportResult>, IAuditSubjectSource
{
    /// <summary>The most property items one request carries.</summary>
    public const int MaxItems = 50;

    /// <summary>The most vehicles one request carries.</summary>
    public const int MaxVehicles = 20;

    /// <summary>The most victims, and the most offenders, one request carries.</summary>
    public const int MaxVictimsOrOffenders = 50;

    /// <summary>The most answers one request lists as filled in.</summary>
    public const int MaxFilledAnswers = 200;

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
                .Select(p => AuditSubject.ById(AuditSubjects.Name, p.NameId!.Value)))
            .Concat((Property ?? []).Where(p => p?.PropertyItemId is not null).Take(MaxItems)
                .Select(p => AuditSubject.ById(AuditSubjects.PropertyItem, p.PropertyItemId!.Value)))
            .Concat((Vehicles ?? []).Where(v => v?.VehicleId is not null).Take(MaxVehicles)
                .Select(v => AuditSubject.ById(AuditSubjects.Vehicle, v.VehicleId!.Value)));

    /// <summary>The request holds typed text about people; keep it out of logs.</summary>
    public override string ToString() =>
        $"{nameof(StartReportCommand)} {{ StartKey = {StartKey}, People = {People?.Count ?? 0}, Charges = {ChargeIds?.Count ?? 0}, NewPlace = {Place?.New is not null}, Narrative = {Narrative is not null}, Property = {Property?.Count ?? 0}, Vehicles = {Vehicles?.Count ?? 0}, Offenses = {Offenses?.Count ?? 0}, Victims = {Victims?.Count ?? 0}, Offenders = {Offenders?.Count ?? 0}, FilledAnswers = {FilledAnswers?.Count ?? 0} }}";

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

/// <summary>
/// A property item on the report (4.13 PR 9b): one in the property index (<paramref name="PropertyItemId"/>) or a new one
/// (<paramref name="New"/>), never both, in one role or more.
/// </summary>
/// <param name="Ref">The key the page made up for the entry, unique in the request; required for a new one.</param>
/// <param name="VehicleRef">
/// With <paramref name="New"/>: the vehicle of this request the item is (roadmap 1.9, D24, a stolen or recovered vehicle). The
/// save gives the item that vehicle's id and makes it not identifiable, whatever was sent, so it stays the agency's own.
/// </param>
/// <param name="DifferentFromRefs">Other new items of this request the user was shown as possibly the same item and said are not.</param>
public sealed record StartReportItem(
    string? Ref,
    Guid? PropertyItemId = null,
    CreatePropertyItemCommand? New = null,
    string? VehicleRef = null,
    IReadOnlyList<StartReportItemRole>? Roles = null,
    IReadOnlyList<string>? DifferentFromRefs = null);

/// <summary>One role of an item on the report, with what the report says about it (what <c>LinkPropertyInvolvementCommand</c> takes).</summary>
/// <param name="OwnerRef">The person of this request who owns it, by <c>ref</c>, in place of <c>Facts.OwnerNameId</c>.</param>
public sealed record StartReportItemRole(Guid RoleId, DateTime? InvolvedOn = null, ReportPropertyFactsInput? Facts = null, string? OwnerRef = null)
{
    /// <summary>The remarks and value stay out of logs.</summary>
    public override string ToString() => $"{nameof(StartReportItemRole)} {{ RoleId = {RoleId} }}";
}

/// <summary>
/// A vehicle on the report (4.13 PR 9b): one in the vehicle index (<paramref name="VehicleId"/>) or a new one
/// (<paramref name="New"/>), never both. Its roles may be none where an item of the request names it
/// (<see cref="StartReportItem.VehicleRef"/>): a stolen vehicle is on the report as property.
/// </summary>
/// <param name="Ref">The key the page made up for the entry, unique in the request; required for a new one, and for one an item names.</param>
/// <param name="DifferentFromRefs">Other new vehicles of this request the user was shown as possibly the same vehicle and said are not.</param>
public sealed record StartReportVehicle(
    string? Ref,
    Guid? VehicleId = null,
    CreateVehicleCommand? New = null,
    IReadOnlyList<StartReportVehicleRole>? Roles = null,
    IReadOnlyList<string>? DifferentFromRefs = null);

/// <summary>One role of a vehicle on the report, with what the report says about it (what <c>LinkVehicleInvolvementCommand</c> takes).</summary>
/// <param name="OwnerRef">The person of this request who owns it, by <c>ref</c>, in place of <c>Facts.OwnerNameId</c>.</param>
/// <param name="DriverRef">The person of this request who drove it, by <c>ref</c>, in place of <c>Facts.DriverNameId</c>.</param>
public sealed record StartReportVehicleRole(
    Guid RoleId, DateTime? InvolvedOn = null, ReportVehicleFactsInput? Facts = null, string? OwnerRef = null, string? DriverRef = null)
{
    /// <summary>The damage and remarks stay out of logs.</summary>
    public override string ToString() => $"{nameof(StartReportVehicleRole)} {{ RoleId = {RoleId} }}";
}

/// <summary>A NIBRS offense of the report, as <c>SaveIncidentOffenseCommand</c> takes it, with its property answer of None or Unknown.</summary>
/// <param name="Ref">The key the page made up for it; required where a filled-in answer names it.</param>
/// <param name="PropertyLoss">1 = None or 8 = Unknown (DE 14), as <c>SetOffensePropertyLossCommand</c> takes it; null for no answer.</param>
public sealed record StartReportOffense(
    string? Ref,
    [property: AuditKeep] string OffenseCode,
    IncidentOffenseDetails? Details = null,
    [property: AuditKeep] string? PropertyLoss = null,
    [property: AuditKeep] IReadOnlyList<string>? DrugTypesNotSeized = null);

/// <summary>A numbered offender of the report, as <c>SaveIncidentOffenderCommand</c> takes it.</summary>
/// <param name="Ref">The key the page made up for it; required where a victim's relationship names it.</param>
/// <param name="PersonRef">The person of this request the offender is, by <c>ref</c>, in place of <c>Details.NameId</c>; null for one nobody identified.</param>
public sealed record StartReportOffender(string? Ref, string? PersonRef = null, IncidentOffenderDetails? Details = null);

/// <summary>A victim of the report, as <c>SaveIncidentVictimCommand</c> takes it.</summary>
/// <param name="Ref">The key the page made up for it; required where a filled-in answer names it.</param>
/// <param name="PersonRef">The person or organization of this request the victim is, by <c>ref</c>, in place of <c>Details.NameId</c>.</param>
/// <param name="Details">The victim's fields. Its relationships are given in <paramref name="Relationships"/>: an offender's number is the save's to give.</param>
/// <param name="Relationships">The victim's relationship to offenders of this request, each by the offender's <c>ref</c>.</param>
public sealed record StartReportVictim(
    string? Ref, string? PersonRef, IncidentVictimDetails Details, IReadOnlyList<StartReportRelationship>? Relationships = null);

/// <summary>A victim's relationship (DE 35) to an offender of the request.</summary>
public sealed record StartReportRelationship(string OffenderRef, [property: AuditKeep] string Code);

/// <summary>
/// The report's family violence section, as <c>SaveFamilyViolenceCommand</c> takes it. Nothing of it is ever chosen ahead (E15).
/// </summary>
/// <param name="Section">The section's answers; its own list of victims is left out.</param>
/// <param name="Victims">Each victim of the section: a person of this request, by <c>ref</c>, in one of their roles.</param>
public sealed record StartReportFamilyViolence(
    FamilyViolenceInput Section, IReadOnlyList<StartReportFamilyViolenceVictim>? Victims = null, string? EntryTimeZoneId = null)
{
    /// <summary>It says whether the report is family violence; keep it out of logs.</summary>
    public override string ToString() => nameof(StartReportFamilyViolence);
}

/// <param name="Answers">What the section records of the victim; its <c>InvolvementId</c> is the save's to give.</param>
public sealed record StartReportFamilyViolenceVictim(string PersonRef, Guid RoleId, FamilyViolenceVictimInput? Answers = null)
{
    public override string ToString() => nameof(StartReportFamilyViolenceVictim);
}

/// <summary>
/// An answer the entry page filled in (E13). The save lists it only where the answer may be filled in at all
/// (<see cref="FilledAnswerRules"/>) and the saved report holds <paramref name="Value"/>.
/// </summary>
/// <param name="Answer">The NIBRS data element's number ("7", "9", "24"), or <c>offense</c> or <c>charge</c>.</param>
/// <param name="Ref">The <c>ref</c> of the offense or victim the answer is on; null for the report's own answer (2A) and for the unknown offender (36).</param>
/// <param name="Value">The value filled in, as the answer is stored: several codes joined with commas, in any order. Not needed for <c>charge</c>.</param>
/// <param name="ChargeId">For <c>charge</c>: the charge of <c>ChargeIds</c> the type put on.</param>
public sealed record StartReportFilledAnswer(
    [property: AuditKeep] string Answer,
    string? Ref,
    [property: AuditKeep] string? Value,
    FilledAnswerKind Kind,
    Guid? ChargeId = null);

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

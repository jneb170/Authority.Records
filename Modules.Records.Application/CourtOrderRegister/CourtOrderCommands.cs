using System.Reflection;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

// The court order register (roadmap 1.20 and 3.3, Documents/specs/3.3-sealing-and-expunction.md). These requests log
// an order, find the records it covers and take the scope through two people. None of them changes a record: carrying
// an order out is a later slice. Everything typed from the order (the subject, the court, the cause number, notes) is
// left out of the audit trail (decision D25): an expunction requires the agency to forget the person, and the trail
// outlives the order.

/// <summary>One matter as the order lists it.</summary>
public sealed record CourtOrderMatterInput(
    [property: AuditRedact(AuditMask.Omit)] string Description,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? ArrestOrConductOn,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? OffenseOn,
    [property: AuditRedact(AuditMask.Omit)] string? CaseNumber,
    [property: AuditRedact(AuditMask.Omit)] string? ArrestingAgency,
    [property: AuditRedact(AuditMask.Omit)] string? StateTrackingNumber);

/// <summary>
/// Logs a court order about the agency's records, or, with no <paramref name="ReceivedOn"/>, a petition or hearing notice
/// that came before one. The kind must be one the agency's state offers; its date is worked out from the day of receipt
/// and stored with its basis (decision D9).
/// </summary>
/// <param name="Authority">For a generic kind: the law the order itself cites.</param>
/// <param name="ReturnOnly">The order was entered under a provision that does not allow obliteration (D14).</param>
/// <param name="Inspection">For an order that lets somebody see sealed records (D19), and only for one: whom it names, why and until when.</param>
/// <param name="OfRetainedLineId">
/// For an order to destroy a record that an earlier order let the agency keep closed (PR 7b-4, B3 (4)): the line that keeps it. Only a custodian of records logs one,
/// and only a custodian ever finds it. The trail leaves it out: it would say that the order is of a record kept closed.
/// </param>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change)]
public sealed record LogCourtOrderCommand(
    string KindCode,
    [property: AuditRedact(AuditMask.Omit)] string? Court,
    [property: AuditRedact(AuditMask.Omit)] string? CauseNumber,
    [property: AuditRedact(AuditMask.Omit)] string? County,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? SignedOn,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? FinalOn,
    [property: AuditRedact(AuditMask.Omit)] string SubjectName,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? SubjectDateOfBirth,
    [property: AuditRedact(AuditMask.Omit)] string? Authority = null,
    bool ReturnOnly = false,
    DateOnly? ReceivedOn = null,
    string? ReceivedFrom = null,
    string? ReceivedBy = null,
    DateOnly? HearingOn = null,
    IReadOnlyList<CourtOrderMatterInput>? Matters = null,
    CourtOrderInspectionInput? Inspection = null,
    [property: AuditRedact(AuditMask.Omit)] Guid? OfRetainedLineId = null) : IRequest<LoggedCourtOrder>;

public sealed record LoggedCourtOrder(Guid Id, string Number, string Status, DateOnly? DueOn, string? DueBasis);

/// <summary>Corrects an order's details as received. The kind is fixed.</summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record UpdateCourtOrderCommand(
    Guid Id,
    Guid? ExpectedVersion,
    [property: AuditRedact(AuditMask.Omit)] string? Court,
    [property: AuditRedact(AuditMask.Omit)] string? CauseNumber,
    [property: AuditRedact(AuditMask.Omit)] string? County,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? SignedOn,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? FinalOn,
    [property: AuditRedact(AuditMask.Omit)] string SubjectName,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? SubjectDateOfBirth,
    [property: AuditRedact(AuditMask.Omit)] string? Authority = null,
    bool ReturnOnly = false,
    DateOnly? HearingOn = null) : IRequest;

/// <summary>
/// Records when and how the order arrived: the order itself after a petition notice, a corrected order after the court
/// was told the first could not be matched, or a correction of the receipt already recorded. The dates run from it.
/// </summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record RecordCourtOrderReceiptCommand(
    Guid Id, Guid? ExpectedVersion, DateOnly ReceivedOn, string ReceivedFrom, string ReceivedBy) : IRequest;

/// <summary>
/// Sets the date an order is worked to by hand: any date from the day of receipt for an agency target, with the reason;
/// only an earlier date where the law sets it (D9).
/// </summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record SetCourtOrderDueDateCommand(
    Guid Id, Guid? ExpectedVersion, DateOnly DueOn, [property: AuditRedact(AuditMask.Omit)] string? Note) : IRequest;

[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record AddCourtOrderMatterCommand(Guid Id, Guid? ExpectedVersion, CourtOrderMatterInput Matter) : IRequest<Guid>;

[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record RemoveCourtOrderMatterCommand(Guid Id, Guid? ExpectedVersion, Guid MatterId) : IRequest;

/// <summary>
/// Puts a record in the order's scope with what is to happen to it (D8, D11). The record must be one the caller can
/// read, soft-deleted records included; any other is not found, so the register cannot reveal that a record exists.
/// </summary>
/// <param name="RecordType">One of <see cref="CourtOrders.RecordTypes"/>.</param>
/// <param name="PersonNameId">The person the line concerns, where the record stays and holds other people.</param>
/// <param name="Note">The order's retention clause, why the record is exempt, or why removing it is impracticable, as the disposition asks.</param>
/// <param name="RetainClosed">For <c>Retain</c>: true when the retained record is closed to ordinary use (D16).</param>
/// <param name="Instruction">
/// The adviser's instruction, required on a line that needs one whatever its disposition (D12, D14); the note does not
/// stand for it.
/// </param>
/// <param name="InvolvementIds">
/// For <c>Obliterate</c> and <c>ReIdentify</c> on an incident: which of the person's entries on it are taken off. Left out, those in an offender's role; a list
/// has to hold every one of those, and the others are the caller's to add. An empty list says that none goes, of a person on the report as an
/// offender by an arrest, a citation or the crime data alone.
/// </param>
/// <param name="IdentityBasis">For <c>ReIdentify</c>, required: <c>GivenFalsely</c> or <c>ClericalError</c> (D17).</param>
/// <param name="SubstituteNameId">For <c>ReIdentify</c>: the person who takes the place of the one named; left out when nobody knows who it was.</param>
/// <param name="ProtectionOrderNamedWrongPerson">
/// For <c>ReIdentify</c> on an arrest: true when a protection order that arose from it named the wrong person too, and is no longer to point at it.
/// </param>
/// <remarks>
/// The record and the person are left out of the audit trail like the subject (D21): the trail shows that the order was
/// worked, never which arrest it reaches.
/// </remarks>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record AddCourtOrderScopeLineCommand(
    Guid Id,
    Guid? ExpectedVersion,
    [property: AuditRedact(AuditMask.Omit)] string RecordType,
    [property: AuditRedact(AuditMask.Omit)] Guid RecordId,
    string Disposition,
    [property: AuditRedact(AuditMask.Omit)] Guid? PersonNameId = null,
    [property: AuditRedact(AuditMask.Omit)] string? Note = null,
    bool? RetainClosed = null,
    [property: AuditRedact(AuditMask.Omit)] string? Instruction = null,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<Guid>? InvolvementIds = null,
    [property: AuditRedact(AuditMask.Omit)] string? IdentityBasis = null,
    [property: AuditRedact(AuditMask.Omit)] Guid? SubstituteNameId = null,
    [property: AuditRedact(AuditMask.Omit)] bool? ProtectionOrderNamedWrongPerson = null) : IRequest<Guid>;

/// <summary>
/// Changes what is to happen to a record in the scope, replacing the line's decision whole (its note and instruction
/// included). Like adding it, this needs the record readable by the caller; otherwise not found. What was decided about the details learned
/// from the record (<see cref="DecideCourtOrderLineRowsCommand"/>) is kept while the person, the basis and the substitute stay the same.
/// </summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record ChangeCourtOrderScopeLineCommand(
    Guid Id,
    Guid? ExpectedVersion,
    Guid LineId,
    string Disposition,
    [property: AuditRedact(AuditMask.Omit)] Guid? PersonNameId = null,
    [property: AuditRedact(AuditMask.Omit)] string? Note = null,
    bool? RetainClosed = null,
    [property: AuditRedact(AuditMask.Omit)] string? Instruction = null,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<Guid>? InvolvementIds = null,
    [property: AuditRedact(AuditMask.Omit)] string? IdentityBasis = null,
    [property: AuditRedact(AuditMask.Omit)] Guid? SubstituteNameId = null,
    [property: AuditRedact(AuditMask.Omit)] bool? ProtectionOrderNamedWrongPerson = null) : IRequest;

/// <summary>Takes a record out of the scope. Like adding it, this needs the record readable by the caller; otherwise not found.</summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record RemoveCourtOrderScopeLineCommand(Guid Id, Guid? ExpectedVersion, Guid LineId) : IRequest;

/// <summary>A candidate or one of the person's other records to set aside, named by its type and id.</summary>
/// <param name="RecordType">Arrest, Citation, Incident, Case, Warrant, ProtectionOrder or FieldContact.</param>
public sealed record CourtOrderCandidateRef(
    [property: AuditRedact(AuditMask.Omit)] string RecordType,
    [property: AuditRedact(AuditMask.Omit)] Guid RecordId);

/// <summary>
/// Records that the order does not cover these candidates, with one reason (D8): <c>DifferentPerson</c>,
/// <c>NotCoveredByOrder</c> or <c>Other</c>, the last two with a note; or, for the person's other records (a warrant, a
/// protection order, a field contact), which no scope line can carry, <c>HandledByHand</c> with a note saying how and by whom (PR 3b). Each
/// record must be one the candidate search proposes for the order now and one the caller can open; any other is refused or
/// not found, as for a scope line. A record set aside before takes the new reason; one in the scope is refused until it is
/// taken out. Like a change to the scope, it opens a scope that was declared or confirmed.
/// Once the order is carried out it decides what the search finds since (amendment B15 (f)): the scope stays as it is, and so does whatever was set aside
/// before. A record found since that the order does cover needs a further order, logged from the same paper.
/// </summary>
/// <remarks>
/// The records, the reason and the note are left out of the audit trail, as a scope line's are (D21): <c>HandledByHand</c> is
/// open only to a warrant, a protection order or a field contact, so the reason would tell the trail what kind of record the order reaches.
/// </remarks>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record SetAsideCourtOrderCandidatesCommand(
    Guid Id,
    Guid? ExpectedVersion,
    IReadOnlyList<CourtOrderCandidateRef> Records,
    [property: AuditRedact(AuditMask.Omit)] string Reason,
    [property: AuditRedact(AuditMask.Omit)] string? Note = null) : IRequest;

/// <summary>Takes a set-aside back, so its record is a candidate to decide again. Needs one the order shows the caller, or whose record no longer exists.</summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record RemoveCourtOrderSetAsideCommand(Guid Id, Guid? ExpectedVersion, Guid SetAsideId) : IRequest;

/// <summary>The clerk declares that every record the order covers is on it.</summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record DeclareCourtOrderScopeCompleteCommand(Guid Id, Guid? ExpectedVersion) : IRequest;

/// <summary>Opens a scope that was declared complete, voiding its confirmation.</summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record ReopenCourtOrderScopeCommand(Guid Id, Guid? ExpectedVersion) : IRequest;

/// <summary>
/// A second person confirms the scope they were shown (D32). <paramref name="ScopeVersion"/> is the version the
/// confirmer read; a scope that changed since is refused (<c>court-order.scope.stale</c>).
/// </summary>
[RequiresPermission(Permissions.CourtOrderConfirm)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record ConfirmCourtOrderScopeCommand(Guid Id, Guid ScopeVersion) : IRequest;

/// <summary>Puts an order on hold (D7): an appeal, a litigation hold, or the adviser's review.</summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record HoldCourtOrderCommand(
    Guid Id, Guid? ExpectedVersion, string Reason, [property: AuditRedact(AuditMask.Omit)] string? Note = null) : IRequest;

[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record ReleaseCourtOrderHoldCommand(Guid Id, Guid? ExpectedVersion) : IRequest;

/// <summary>
/// Proposes closing an order without an effect: <c>NoRecords</c>, <c>CannotIdentify</c> or <c>Withdrawn</c> (D6). The
/// close takes effect when a second person confirms it. Only a petition notice that never became an order is withdrawn
/// at once.
/// </summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record ProposeCourtOrderCloseCommand(
    Guid Id, Guid? ExpectedVersion, string Outcome, [property: AuditRedact(AuditMask.Omit)] string? Note = null) : IRequest;

/// <summary>Takes back a proposed close.</summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record CancelCourtOrderCloseCommand(Guid Id, Guid? ExpectedVersion) : IRequest;

/// <summary>
/// A second person confirms the close they were shown (D6, D32). <paramref name="Outcome"/> is the outcome the confirmer
/// read and <paramref name="Version"/> the order's version on the page that showed it, which is required: a proposal
/// made again since (another reason, another proposer, corrected details) is refused, not confirmed unseen.
/// </summary>
[RequiresPermission(Permissions.CourtOrderConfirm)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record ConfirmCourtOrderCloseCommand(Guid Id, string Outcome, Guid Version) : IRequest;

/// <summary>The agency's court order settings, read through the settings catalog.</summary>
/// <param name="AdultCriminalAge">The agency's adult criminal age, never under the state's (D12's juvenile warning).</param>
/// <param name="KeepsCourtReference">True when an order that ended keeps its court and cause number (D28).</param>
/// <param name="LetterTexts">What each letter to a court says (D10), by <see cref="CourtOrders.LetterKinds"/>; one with no wording is left out.</param>
public sealed record CourtOrderSettings(
    StateProfile State, string Confirmation, int TargetDays, int AdultCriminalAge, bool KeepsCourtReference, IReadOnlyDictionary<string, string> LetterTexts)
{
    private static readonly IReadOnlyDictionary<string, string> LetterTextKeys = new Dictionary<string, string>
    {
        [CourtOrders.SealingVerifiedLetter] = ConfigurationKeys.CourtOrderLetterSealingVerified,
        [CourtOrders.NoRecordsLetter] = ConfigurationKeys.CourtOrderLetterNoRecords,
        [CourtOrders.CannotIdentifyLetter] = ConfigurationKeys.CourtOrderLetterCannotIdentify,
        [CourtOrders.ObliterationLetter] = ConfigurationKeys.CourtOrderLetterObliteration,
        [CourtOrders.ReturnOfRecordsLetter] = ConfigurationKeys.CourtOrderLetterReturnOfRecords,
    };

    /// <summary>The setting that holds the wording of a letter of <paramref name="kind"/>. The certificate has none: it says what the order stores.</summary>
    public static string LetterTextKey(string kind) => LetterTextKeys[kind];

    /// <summary>True when the user who confirms a scope may not be the user who declared it complete (D32).</summary>
    public bool RequiresAnotherUser => Confirmation != CourtOrders.SameUserMayConfirm;

    public static async Task<CourtOrderSettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new CourtOrderSettings(
            settings.State,
            settings.Effective(ConfigurationKeys.CourtOrderConfirmation) ?? CourtOrders.AnotherUser,
            settings.EffectiveInt(ConfigurationKeys.CourtOrderTargetDays),
            settings.EffectiveInt(ConfigurationKeys.AdultCriminalAge),
            settings.Effective(ConfigurationKeys.CourtOrderKeepsCourtReference) == AttachmentSettingValues.On,
            LetterTextKeys.Select(k => (k.Key, Text: settings.Effective(k.Value))).Where(t => !string.IsNullOrWhiteSpace(t.Text))
                .ToDictionary(t => t.Key, t => t.Text!));
    }
}

internal static class CourtOrderRules
{
    public const string NotFound = "Court order record not found.";

    /// <summary>The refusal of what a visitor of the shared demo may not do to its records.</summary>
    public const string DemoCode = "court-order.demo";

    /// <inheritdoc cref="DemoCode"/>
    public const string DemoMessage =
        "Court orders cannot be changed in the demo: every visitor shares its records, and an order can close or remove them for everybody.";

    /// <summary>
    /// Whether <paramref name="request"/> changes a court order: any change under a permission of the register, so one added later is
    /// refused in the demo too. A visitor who takes the records clerk's role holds those permissions, as a clerk does.
    /// </summary>
    public static bool ChangesCourtOrder(Type request) =>
        request.GetCustomAttribute<AuditedAttribute>()?.Kind == AuditKind.Change
        && request.GetCustomAttribute<RequiresPermissionAttribute>()?.Permission
            is Permissions.CourtOrderWrite or Permissions.CourtOrderConfirm or Permissions.CourtOrderCarryOut;

    public static Guid RequireAgency(ITenantProvider tenant)
    {
        var agencyId = tenant.GetAgencyId();
        return agencyId == Guid.Empty ? throw new UnauthorizedAccessException("Court orders need an agency.") : agencyId;
    }

    /// <summary>Today on the agency's calendar.</summary>
    public static DateOnly Today(IAgencyTimeZoneProvider zones, Guid agencyId, DateTime nowUtc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zones.GetTimeZone(agencyId)));

    /// <summary>
    /// An order of the caller's agency that the caller can read, tracked for a change; otherwise not found. Working the
    /// register needs its read permission as well as the write one, whatever an agency did to its roles.
    /// </summary>
    public static async Task<CourtOrder> FindAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken)
        => await db.CourtOrders.WhereVisibleTo(db.Access).FirstOrDefaultAsync(o => o.Id == id, cancellationToken)
           ?? throw new InvalidOperationException(NotFound);

    public static CourtOrderDetails Details(
        string? court, string? causeNumber, string? county, DateOnly? signedOn, DateOnly? finalOn, string subjectName,
        DateOnly? subjectDateOfBirth, string? authority, bool returnOnly) =>
        new(court, causeNumber, county, signedOn, finalOn, subjectName, subjectDateOfBirth, authority, returnOnly);

    public static CourtOrderMatterDetails Matter(CourtOrderMatterInput m) =>
        new(m.Description, m.ArrestOrConductOn, m.OffenseOn, m.CaseNumber, m.ArrestingAgency, m.StateTrackingNumber);

    /// <summary>
    /// The number of a record the caller may put on an order: one of the caller's agency (a name record: of the shared
    /// index) whose type the caller can read and whose restrictions let them (1.3: the Visibility filter stays on, for a
    /// case through its incident), soft-deleted records included, because an order reaches those too (D8): carrying out
    /// a court order is a duty that outlives the record's deletion, so the deleted-record rule alone is lifted
    /// (<c>WhereReadableDeletedOrNot</c>), and only the record's number is taken. Any other is not found, with one
    /// message for every type, so the register cannot be used to learn that a record exists (a write that touches a
    /// record needs its read permission, rule book).
    /// </summary>
    public static async Task<long?> RecordNumberAsync(
        IApplicationDbContext db, RecordAccess access, string recordType, Guid recordId, CancellationToken cancellationToken)
    {
        string[] softDelete = [QueryFilterNames.SoftDelete];
        (bool Found, long? Number) found = recordType switch
        {
            CourtOrders.ArrestRecord => Row(await db.Arrests.AsNoTracking().WhereReadableDeletedOrNot(access)
                .Where(x => x.Id == recordId).Select(x => (long?)x.RecordNumber).ToListAsync(cancellationToken)),
            CourtOrders.CitationRecord => Row(await db.Citations.AsNoTracking().WhereReadableDeletedOrNot(access)
                .Where(x => x.Id == recordId).Select(x => (long?)x.RecordNumber).ToListAsync(cancellationToken)),
            CourtOrders.IncidentRecord => Row(await db.Incidents.AsNoTracking().WhereReadableDeletedOrNot(access)
                .Where(x => x.Id == recordId).Select(x => (long?)x.RecordNumber).ToListAsync(cancellationToken)),
            // A case has no number of its own; it is shown by its incident's.
            CourtOrders.CaseRecord => access.CanReadCases && access.AgencyId != Guid.Empty
                ? (await db.Cases.AsNoTracking().IgnoreQueryFilters(softDelete)
                    .AnyAsync(x => x.Id == recordId && x.AgencyId == access.AgencyId, cancellationToken), null)
                : (false, null),
            CourtOrders.NameRecord => access.CanReadNames
                ? Row(await db.Names.AsNoTracking().IgnoreQueryFilters(softDelete)
                    .Where(x => x.Id == recordId).Select(x => (long?)x.RecordNumber).ToListAsync(cancellationToken))
                : (false, null),
            // The person's other records, set aside only: their module's read, deleted or not, as RecordNumbersAsync asks.
            CourtOrders.WarrantRecord or CourtOrders.ProtectionOrderRecord or CourtOrders.FieldContactRecord =>
                (await RecordNumbersAsync(db, access, recordType, [recordId], cancellationToken)).TryGetValue(recordId, out var number)
                    ? (true, number)
                    : (false, null),
            _ => (false, null),
        };
        return found.Found ? found.Number : throw new InvalidOperationException("Record not found.");

        static (bool, long?) Row(List<long?> rows) => rows.Count == 0 ? (false, null) : (true, rows[0]);
    }

    /// <summary>
    /// Writes the row of each field contact among <paramref name="records"/> too, as an order names it or sets it aside: a disposal of the contact
    /// (roadmap 1.17, D20) asks which orders name it and then removes for good what it says. Of the two at once only one is saved, so what an order
    /// names is there when the order is carried out. One that has gone since it was found is not found.
    /// </summary>
    public static async Task KeepFromDisposalAsync(
        IApplicationDbContext db, RecordAccess access, IEnumerable<(string RecordType, Guid RecordId)> records, CancellationToken cancellationToken)
    {
        var ids = records.Where(r => r.RecordType == CourtOrders.FieldContactRecord).Select(r => r.RecordId).Distinct().ToList();
        if (ids.Count == 0)
            return;
        var contacts = await db.FieldContacts.WhereReadableDeletedOrNot(access).Where(c => ids.Contains(c.Id)).ToListAsync(cancellationToken);
        if (contacts.Count != ids.Count)
            throw new InvalidOperationException("Record not found.");
        foreach (var contact in contacts)
            db.TouchConcurrencyToken(contact);
    }

    /// <summary>
    /// A line is changed or taken out only by someone who could have put its record on the order: the record type's
    /// read permission and the record in reach (D21; rule book: a write that touches a record needs its read
    /// permission). Otherwise not found, as when adding it. A line that is not on the order is left to the order's own
    /// refusal.
    /// </summary>
    /// <param name="orGone">
    /// Taking a line out is also open, to a caller who holds the record type's read, when its record no longer exists at
    /// all (another order removed it, for one): otherwise nobody could, and the order could only be withdrawn.
    /// </param>
    public static async Task RequireLineRecordReadableAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, Guid lineId, CancellationToken cancellationToken,
        bool orGone = false)
    {
        if (order.ScopeLines.FirstOrDefault(l => l.Id == lineId) is not { } line)
            return;
        // The same test as the order page's (ReadableLinesAsync): a line that names a person is not one for a caller
        // who cannot read name records, so what the page hides the caller cannot change or take out either.
        if (!CanReadType(access, line.RecordType) || (NamesPerson(order, line) && !access.CanReadNames)
            || (IsCustodiansAlone(line) && access.SealedRecordsHidden))
            throw new InvalidOperationException("Record not found.");
        if ((await KeptSinceCarriedOutAsync(db, user, access, order, cancellationToken)).Contains(line.RecordId))
            throw new InvalidOperationException("Record not found.");
        if (orGone && !await RecordExistsAsync(db, line.RecordType, line.RecordId, cancellationToken))
            return;
        await RecordNumberAsync(db, access, line.RecordType, line.RecordId, cancellationToken);
        if ((await WithheldLinesAsync(db, user, access, order, [line], cancellationToken)).Count > 0)
            throw new InvalidOperationException("Record not found.");
    }

    /// <summary>
    /// Whether the line says whom it takes out of its record, or puts in their place. The person that a reduced order keeps on the line of a record it closed
    /// (<see cref="CourtOrder.IsReduced"/>) is there for the queue of retained records alone, and no answer gives it: such a line is read as it was before.
    /// So is one that lost the id of a name record that is gone (<see cref="CourtOrder.RecordsRemovedElsewhere"/>): beside the order's subject it still says who was
    /// on the record.
    /// </summary>
    private static bool NamesPerson(CourtOrder order, CourtOrderScopeLine line) =>
        !order.IsReduced && (line.PersonNameId is not null || (!line.IsEndedAsRemoved && CourtOrders.NeedsPerson(line.Disposition, line.RecordType)));

    /// <summary>
    /// Of <paramref name="lines"/>, those on a report with a victim whose name is kept from the caller (1.27), on its case, or taking somebody off its arrest:
    /// beside the order's subject, or the person it names, a line says who is on the record, and the record's own page then says by elimination whom the pseudonym
    /// stands for. And those that put somebody in a wrongly named person's place whose name record the
    /// caller cannot open (D17): what the line does could not be judged. A name record that is gone hides nothing. And those on a field contact that keeps
    /// something from the caller, under an order to seal (B4), as a set-aside of one is. And those that take an arrest as it is while the arrest itself lists somebody
    /// whose name is kept from the caller (<see cref="CourtOrderInvolvements.WithheldArrestsAsync"/>): the search finds an arrest by anybody on it.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> WithheldLinesAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, IEnumerable<CourtOrderScopeLine> lines,
        CancellationToken cancellationToken)
    {
        // A line that takes the arrest as it is names nobody, and tells of the one arrested, not of a victim on its report.
        var all = lines.ToList();
        var telling = all.Where(l => NamesPerson(order, l) || l.RecordType != CourtOrders.ArrestRecord).ToList();
        var withheld = await CourtOrderInvolvements.WithheldAsync(
            db, user, access, telling.Select(l => (l.RecordType, l.RecordId)), withArrests: true, cancellationToken);
        var asItIs = all.Except(telling).ToList();
        var listing = await CourtOrderInvolvements.WithheldArrestsAsync(db, user, access, asItIs.Select(l => l.RecordId).Distinct().ToList(), cancellationToken);
        var substitutes = telling.Select(l => l.SubstituteNameId).OfType<Guid>().Distinct().ToList();
        var unreadable = substitutes.Except(await ReadableIdsAsync(db, access, CourtOrders.NameRecord, substitutes, cancellationToken)).ToHashSet();
        foreach (var gone in unreadable.ToList())
            if (!await RecordExistsAsync(db, CourtOrders.NameRecord, gone, cancellationToken))
                unreadable.Remove(gone);
        return telling.Where(l => withheld.Contains(l.RecordId) || (l.SubstituteNameId is { } substitute && unreadable.Contains(substitute)))
            .Concat(asItIs.Where(l => listing.Contains(l.RecordId)))
            .Select(l => l.Id).ToHashSet();
    }

    /// <summary>
    /// The read permission of a scope line's or set-aside's record type, which every step on it needs, whatever became of
    /// the record. A warrant, a protection order or a field contact needs its own module's read (a sealed warrant its sealed read as well,
    /// which the record's own query asks).
    /// </summary>
    private static bool CanReadType(RecordAccess access, string recordType) => recordType switch
    {
        CourtOrders.ArrestRecord => access.CanReadArrests,
        CourtOrders.CitationRecord => access.CanReadCitations,
        CourtOrders.IncidentRecord => access.CanReadIncidents,
        CourtOrders.CaseRecord => access.CanReadCases,
        CourtOrders.NameRecord => access.CanReadNames,
        CourtOrders.WarrantRecord => access.CanReadWarrants,
        CourtOrders.ProtectionOrderRecord => access.CanReadProtectionOrders,
        CourtOrders.FieldContactRecord => access.CanReadFieldContacts,
        _ => false,
    };

    /// <summary>
    /// True while the record a line names still has a row in the caller's agency (a name record: in the shared index),
    /// whether it is deleted and whether the caller may see it: the deleted-record and Visibility filters are both off
    /// and the tenant and agency filters stay on. A record restricted from the caller (1.3) exists, so its line is not
    /// theirs to take out. Only the fact is read, about a record already on an order the caller can read.
    /// </summary>
    private static Task<bool> RecordExistsAsync(
        IApplicationDbContext db, string recordType, Guid recordId, CancellationToken cancellationToken)
    {
        string[] hidden = [QueryFilterNames.SoftDelete, QueryFilterNames.Visibility];
        return recordType switch
        {
            CourtOrders.ArrestRecord => db.Arrests.AsNoTracking().IgnoreQueryFilters(hidden).AnyAsync(x => x.Id == recordId, cancellationToken),
            CourtOrders.CitationRecord => db.Citations.AsNoTracking().IgnoreQueryFilters(hidden).AnyAsync(x => x.Id == recordId, cancellationToken),
            CourtOrders.IncidentRecord => db.Incidents.AsNoTracking().IgnoreQueryFilters(hidden).AnyAsync(x => x.Id == recordId, cancellationToken),
            CourtOrders.CaseRecord => db.Cases.AsNoTracking().IgnoreQueryFilters(hidden).AnyAsync(x => x.Id == recordId, cancellationToken),
            // Names carry the Visibility filter too (roadmap 1.3, D15): a name hidden from the caller still exists.
            CourtOrders.NameRecord => db.Names.AsNoTracking().IgnoreQueryFilters(hidden).AnyAsync(x => x.Id == recordId, cancellationToken),
            // A sealed warrant exists whoever may read it (roadmap 1.16, D21), as a restricted record does.
            CourtOrders.WarrantRecord => db.Warrants.AsNoTracking().IgnoreQueryFilters(hidden).AnyAsync(x => x.Id == recordId, cancellationToken),
            CourtOrders.ProtectionOrderRecord => db.ProtectionOrders.AsNoTracking().IgnoreQueryFilters(hidden).AnyAsync(x => x.Id == recordId, cancellationToken),
            CourtOrders.FieldContactRecord => db.FieldContacts.AsNoTracking().IgnoreQueryFilters(hidden).AnyAsync(x => x.Id == recordId, cancellationToken),
            _ => Task.FromResult(false),
        };
    }

    /// <summary>
    /// The lines of <paramref name="order"/> whose record the caller could have put on it: the record type's read
    /// permission and the record in reach, as <see cref="RecordNumberAsync"/> asks. The register's read permission
    /// does not open the records an order names (D8: counted, never shown), so the order page hides the others and a
    /// scope that holds one cannot be confirmed by that caller. <see cref="WithheldLinesAsync"/> are hidden as well.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> ReadableLinesAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        var readable = new HashSet<Guid>();
        var withheld = await WithheldLinesAsync(db, user, access, order, order.ScopeLines, cancellationToken);
        var seesVictims = await SeesEveryVictimAsync(db, user, access, cancellationToken);
        var kept = await KeptSinceCarriedOutAsync(db, user, access, order, cancellationToken);
        foreach (var group in order.ScopeLines.Where(l => !withheld.Contains(l.Id) && !kept.Contains(l.RecordId)).GroupBy(l => l.RecordType))
        {
            var set = await ReadableIdsAsync(db, access, group.Key, group.Select(l => l.RecordId).Distinct().ToList(), cancellationToken);
            // A line that names a person is readable only by someone who can read name records.
            // A line carried out names a record that is gone, so whether they could open it can no longer be asked: it is shown to
            // whoever reads every record of its kind, one that was restricted or deleted only to whoever could see any such record.
            // One the person was taken out of is there and is asked, unless another order removed it since: whether a victim's name was kept
            // from them on it can then not be asked either (of a report or its case it never can, once the line is carried out: KeptSinceCarriedOutAsync).
            // A record that was retained and closed was a custodian's of records alone to read, and what its line says stays theirs once the line
            // ended and the record is in ordinary use again (D16, D21): the clause, what lifted the retention and by what.
            // Of a record that another order removed the line says its kind alone (B11 (4)), to whoever reads every record like it: of a report or its case that is
            // somebody who sees every victim's name, since it says beside the order's person that there was one.
            foreach (var line in group.Where(l => (!NamesPerson(order, l) || access.CanReadNames) && !(IsCustodiansAlone(l) && access.SealedRecordsHidden)))
                if (set.Contains(line.RecordId)
                    || (line.IsEndedAsRemoved && ReadsEveryRecordLike(access, line)
                        && (seesVictims || !(line.RecordType is CourtOrders.IncidentRecord or CourtOrders.CaseRecord || WithholdsArrests(order))))
                    || (line.JournalEntryId is not null && ReadsEveryRecordLike(access, line)
                        && (line.Disposition == CourtOrders.Remove
                            || (seesVictims && !await RecordExistsAsync(db, line.RecordType, line.RecordId, cancellationToken)))))
                    readable.Add(line.Id);
        }
        return readable;
    }

    /// <summary>
    /// The reports and cases of <paramref name="order"/> that are kept from a caller who may not see every victim's name, whatever was decided on them, since a line
    /// was carried out that removed one or took a person out of it. That person can be the victim: their pseudonym went with them, so that the report kept a name
    /// from the caller (<see cref="CourtOrderInvolvements.WithheldAsync"/>) can no longer be asked. A report's case is one too: an order finds it by its report, so
    /// what was decided on the case would say which report the hidden line is on. So is, under an order for mistaken identity, an arrest on the report, as before the
    /// line was carried out (<see cref="WithholdsArrests"/>).
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> KeptSinceCarriedOutAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        var lines = order.ScopeLines.Where(l => l.JournalEntryId is not null && CourtOrders.TakesAway(l.Disposition)
                                                && l.RecordType is CourtOrders.IncidentRecord or CourtOrders.CaseRecord).ToList();
        if (lines.Count == 0 || await SeesEveryVictimAsync(db, user, access, cancellationToken))
            return new HashSet<Guid>();
        var reports = lines.Where(l => l.RecordType == CourtOrders.IncidentRecord).Select(l => l.RecordId).ToList();
        var kept = lines.Select(l => l.RecordId).Concat(await CourtOrderInvolvements.CasesOfAsync(db, access, reports, cancellationToken)).ToHashSet();
        if (WithholdsArrests(order))
            kept.UnionWith((await PrintPseudonyms.IncidentsOfArrestsAsync(db,
                    order.ScopeLines.Select(l => (l.RecordType, l.RecordId)).Concat(order.SetAsides.Select(a => (a.RecordType, a.RecordId)))
                        .Where(r => r.RecordType == CourtOrders.ArrestRecord).Select(r => r.RecordId), cancellationToken))
                .Where(a => a.Value.Exists(reports.Contains)).Select(a => a.Key));
        return kept;
    }

    /// <summary>
    /// The records of <paramref name="order"/> that are only counted to the caller once it is carried out, whatever was decided on them:
    /// <see cref="KeptSinceCarriedOutAsync"/>, and for everybody but a custodian of records the one a line kept closed, in force or ended since. That record is
    /// in ordinary use again after the end, and a candidate's row would say that it was the one the court's order let the agency keep (PR 7b-3).
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> CountedOnlyAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        var kept = await KeptSinceCarriedOutAsync(db, user, access, order, cancellationToken);
        return access.SealedRecordsHidden ? kept.Union(order.ScopeLines.Where(IsCustodiansAlone).Select(l => l.RecordId)).ToHashSet() : kept;
    }

    /// <summary>
    /// Whether no victim's name is kept from the caller on any report of the agency: they hold <c>records.pseudonym</c> for all of it, or its screens show true
    /// names (<see cref="PseudonymScreens"/>).
    /// </summary>
    public static async Task<bool> SeesEveryVictimAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CancellationToken cancellationToken) =>
        (user.HasPermission(Permissions.RecordsPseudonym) && access.ScopeFor(Permissions.RecordsPseudonym) == PermissionScope.Agency)
        || !await PseudonymScreens.IsOnAsync(db, access.AgencyId, cancellationToken);

    /// <summary>Whether the line kept its record closed when the order was carried out, in force or ended since: a custodian's of records alone to read.</summary>
    public static bool IsCustodiansAlone(CourtOrderScopeLine line) => line is { IsRetainedClosed: true, DoneAtUtc: not null };

    /// <summary>Whether the line removed its record and the caller reads every record of the kind: they could have opened it.</summary>
    public static bool CouldOpenRemoved(RecordAccess access, CourtOrderScopeLine line) =>
        line.JournalEntryId is not null && line.Disposition == CourtOrders.Remove && ReadsEveryRecordLike(access, line);

    private static bool ReadsEveryRecordLike(RecordAccess access, CourtOrderScopeLine line) =>
        CanReadType(access, line.RecordType)
        && access.ReadScopeOf(line.RecordType) == PermissionScope.Agency
        && (!line.WasRestricted || (access.QualifiesForEveryCategory && access.CanSeeDeletedOwner(line.RecordType)))
        // No permission for a category opens a court's seal: a line carried out on a sealed record is a custodian's of records (D18).
        && (!line.WasSealed || !access.SealedRecordsHidden);

    /// <summary>
    /// The set-asides of <paramref name="order"/> whose record the caller can open, by the same rule as its lines, to a
    /// caller who reads name records: a set-aside is a judgement about who the person on a record is, as the candidates
    /// it answers are, which a reader without <c>name.read</c> is not shown. One of a record that is withheld from the caller for a victim's sake
    /// (<see cref="CourtOrderInvolvements.WithheldAsync"/>) is not theirs to read either: beside the order's subject it says who that is.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> ReadableSetAsidesAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        var readable = new HashSet<Guid>();
        if (!access.CanReadNames)
            return readable;
        var withheld = await CourtOrderInvolvements.WithheldAsync(
            db, user, access, order.SetAsides.Select(a => (a.RecordType, a.RecordId)), WithholdsArrests(order), cancellationToken);
        var kept = await KeptSinceCarriedOutAsync(db, user, access, order, cancellationToken);
        foreach (var group in order.SetAsides.Where(a => !withheld.Contains(a.RecordId) && !kept.Contains(a.RecordId)).GroupBy(a => a.RecordType))
        {
            var set = await ReadableIdsAsync(db, access, group.Key, group.Select(a => a.RecordId).Distinct().ToList(), cancellationToken);
            readable.UnionWith(group.Where(a => set.Contains(a.RecordId)).Select(a => a.Id));
        }
        return readable;
    }

    /// <summary>
    /// Of <paramref name="ids"/>, the records of <paramref name="recordType"/> the caller could put on an order: the type's
    /// read permission, the agency (a name record: the shared index) and the record's restrictions (1.3; a case through its
    /// incident), deleted or not (D8). The one rule for scope lines, set-asides and candidates.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> ReadableIdsAsync(
        IApplicationDbContext db, RecordAccess access, string recordType, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
        => (await RecordNumbersAsync(db, access, recordType, ids, cancellationToken)).Keys.ToHashSet();

    /// <summary>The same of records of any types, each with its type.</summary>
    public static async Task<IReadOnlySet<(string RecordType, Guid RecordId)>> ReadableAmongAsync(
        IApplicationDbContext db, RecordAccess access, IEnumerable<(string RecordType, Guid RecordId)> records, CancellationToken cancellationToken)
    {
        var readable = new HashSet<(string RecordType, Guid RecordId)>();
        foreach (var group in records.Distinct().GroupBy(r => r.RecordType, r => r.RecordId))
            readable.UnionWith((await ReadableIdsAsync(db, access, group.Key, group.ToList(), cancellationToken)).Select(id => (group.Key, id)));
        return readable;
    }

    /// <summary>
    /// Of <paramref name="ids"/>, the records of <paramref name="recordType"/> the caller could put on an order
    /// (<see cref="ReadableIdsAsync"/>), each with its number (null for a case, which has none). One query per type.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, long?>> RecordNumbersAsync(
        IApplicationDbContext db, RecordAccess access, string recordType, IReadOnlyList<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0 || ReadableRecords(db, access, recordType) is not { } readable
            ? new Dictionary<Guid, long?>()
            : await readable.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Number, cancellationToken);

    /// <summary>
    /// The record of <paramref name="recordType"/> with this number, if the caller could put it on an order (<see cref="ReadableIdsAsync"/>). Nobody is told why there is
    /// none: the number is nobody's, the record is closed to them, or it is gone. A name record comes with those that stand for the same person since a merge, each of which
    /// they can open.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> ReadableIdsOfNumberAsync(
        IApplicationDbContext db, RecordAccess access, string recordType, long number, CancellationToken cancellationToken)
    {
        if (ReadableRecords(db, access, recordType) is not { } readable)
            return [];
        var ids = await readable.Where(x => x.Number == number).Select(x => x.Id).ToListAsync(cancellationToken);
        if (recordType != CourtOrders.NameRecord || ids.Count == 0)
            return ids;
        var merged = await CourtOrderNameFieldReading.MergedWithAsync(db, ids.ToHashSet(), cancellationToken);
        return [.. await ReadableIdsAsync(db, access, recordType, merged.Values.SelectMany(n => n).Concat(ids).Distinct().ToList(), cancellationToken)];
    }

    /// <summary>A record an order can name, with its number; null for a case, which has none.</summary>
    private sealed class NumberedRecord
    {
        public Guid Id { get; init; }
        public long? Number { get; init; }
    }

    /// <summary>The records of <paramref name="recordType"/> that the caller could put on an order; null where they read none of the type.</summary>
    private static IQueryable<NumberedRecord>? ReadableRecords(IApplicationDbContext db, RecordAccess access, string recordType)
    {
        string[] softDelete = [QueryFilterNames.SoftDelete];
        return recordType switch
        {
            CourtOrders.ArrestRecord => db.Arrests.AsNoTracking().WhereReadableDeletedOrNot(access)
                .Select(x => new NumberedRecord { Id = x.Id, Number = x.RecordNumber }),
            CourtOrders.CitationRecord => db.Citations.AsNoTracking().WhereReadableDeletedOrNot(access)
                .Select(x => new NumberedRecord { Id = x.Id, Number = x.RecordNumber }),
            CourtOrders.IncidentRecord => db.Incidents.AsNoTracking().WhereReadableDeletedOrNot(access)
                .Select(x => new NumberedRecord { Id = x.Id, Number = x.RecordNumber }),
            CourtOrders.CaseRecord when access.CanReadCases && access.AgencyId != Guid.Empty =>
                db.Cases.AsNoTracking().IgnoreQueryFilters(softDelete).Where(x => x.AgencyId == access.AgencyId)
                    .Select(x => new NumberedRecord { Id = x.Id, Number = null }),
            CourtOrders.NameRecord when access.CanReadNames => db.Names.AsNoTracking().IgnoreQueryFilters(softDelete)
                .Select(x => new NumberedRecord { Id = x.Id, Number = x.RecordNumber }),
            // The person's other records (PR 3b), each to the readers of its own module: the module on, its read held, the
            // agency's, a sealed warrant only with the sealed-warrant read (roadmap 1.16, D21), and a field contact by its
            // restrictions and read scope as well (roadmap 1.17). Deleted or not, as D8
            // has it for every record an order reaches.
            CourtOrders.WarrantRecord => db.Warrants.AsNoTracking().IgnoreQueryFilters(softDelete).WhereVisibleTo(access)
                .Select(x => new NumberedRecord { Id = x.Id, Number = x.RecordNumber }),
            CourtOrders.ProtectionOrderRecord => db.ProtectionOrders.AsNoTracking().IgnoreQueryFilters(softDelete).WhereVisibleTo(access)
                .Select(x => new NumberedRecord { Id = x.Id, Number = x.RecordNumber }),
            CourtOrders.FieldContactRecord => db.FieldContacts.AsNoTracking().WhereReadableDeletedOrNot(access)
                .Select(x => new NumberedRecord { Id = x.Id, Number = x.RecordNumber }),
            _ => null,
        };
    }

    /// <summary>
    /// A set-aside is taken back only by someone who could have made it: the record readable by the caller and not withheld from
    /// them (<see cref="ReadableSetAsidesAsync"/>), or no longer there at all (as for a scope line). Otherwise not found. One that is not on the
    /// order is left to the order's refusal.
    /// </summary>
    public static async Task RequireSetAsideReadableAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, Guid setAsideId, CancellationToken cancellationToken)
    {
        if (order.SetAsides.FirstOrDefault(a => a.Id == setAsideId) is not { } setAside)
            return;
        if (!CanReadType(access, setAside.RecordType) || !access.CanReadNames)
            throw new InvalidOperationException("Record not found.");
        if (!await RecordExistsAsync(db, setAside.RecordType, setAside.RecordId, cancellationToken))
            return;
        await RecordNumberAsync(db, access, setAside.RecordType, setAside.RecordId, cancellationToken);
        if ((await CourtOrderInvolvements.WithheldAsync(
                db, user, access, [(setAside.RecordType, setAside.RecordId)], WithholdsArrests(order), cancellationToken)).Count > 0)
            throw new InvalidOperationException("Record not found.");
    }

    /// <summary>
    /// The candidates (D8) the search finds now that are neither on a scope line nor set aside, those the caller cannot
    /// open included.
    /// </summary>
    public static async Task<int> UndecidedCandidatesAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, Guid agencyId, CourtOrder order,
        CancellationToken cancellationToken) =>
        await CourtOrderCandidateSearch.UndecidedAsync(
            db, db.Access, tenant.GetJurisdictionId(), order, zones.GetTimeZone(agencyId), cancellationToken);

    /// <summary>
    /// How many lines of <paramref name="order"/> have no adviser's instruction though they now need one (as
    /// <see cref="InstructionNeededBecauseAsync"/> decides): the order or the record may have changed since the line was
    /// added (a corrected subject, a victim added to a report), and a scope is not declared or confirmed with such a line. A
    /// line's note (a retention clause, why removal is impracticable) does not stand for the instruction.
    /// </summary>
    public static async Task<int> LinesNeedingInstructionAsync(
        IApplicationDbContext db, RecordAccess access, ITenantProvider tenant, IAgencyTimeZoneProvider zones, Guid agencyId,
        CourtOrder order, CancellationToken cancellationToken)
    {
        var bare = order.ScopeLines.Where(l => l.Instruction is null).ToList();
        if (bare.Count == 0)
            return 0;
        // A line on a sealed record is there because a custodian put it there, and is judged with what the custodian knew, sealed records and all, as a line
        // on any other record closed to the caller is (B10). Judged by the caller's own search, the person on it would be somebody else.
        var closed = access.SealedRecordsHidden
            ? await CourtOrderCandidateSearch.SealedAsync(db, access, bare.Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken)
            : new HashSet<Guid>();
        return await CountAsync(bare.Where(l => !closed.Contains(l.RecordId)).ToList(), evenSealed: false)
               + await CountAsync(bare.Where(l => closed.Contains(l.RecordId)).ToList(), evenSealed: true);

        async Task<int> CountAsync(IReadOnlyList<CourtOrderScopeLine> lines, bool evenSealed)
        {
            if (lines.Count == 0)
                return 0;
            var person = await CourtOrderCandidateSearch.PersonAsync(db, access, tenant.GetJurisdictionId(), order, cancellationToken, evenSealed);
            var juvenile = CourtOrderKinds.FindAny(order.KindCode)?.JuvenileNote is null
                ? new HashSet<Guid>()
                : await CourtOrderRecordFacts.JuvenileAsync(db, access, (await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken)).AdultCriminalAge,
                    zones.GetTimeZone(agencyId), person, lines.Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken, evenSealed: evenSealed);
            var removed = lines.Where(l => l.Disposition == CourtOrders.Remove).Select(l => (l.RecordType, l.RecordId)).ToList();
            var others = order.Effect == CourtOrders.Remove && removed.Count > 0
                ? await CourtOrderRecordFacts.ConcernsOthersAsync(db, access, person, removed, cancellationToken, evenSealed)
                : new HashSet<Guid>();
            var sealedReports = lines.Where(l => SealsReport(l.Disposition, l.RecordType)).Select(l => (l.RecordType, l.RecordId)).ToList();
            var othersMatter = await CourtOrderSealing.CarryOthersMatterAsync(db, access, person, sealedReports, cancellationToken, evenSealed);
            return lines.Count(l => juvenile.Contains(l.RecordId) || (l.Disposition == CourtOrders.Remove && others.Contains(l.RecordId))
                                    || (SealsReport(l.Disposition, l.RecordType) && othersMatter.Contains(l.RecordId))
                                    || TakesOutSomeoneElse(l.Disposition, l.PersonNameId, person));
        }
    }

    /// <summary>Refuses a declaration or a confirmation while a line lacks the adviser's instruction it now needs.</summary>
    public static async Task RequireInstructionsAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, Guid agencyId, CourtOrder order,
        CancellationToken cancellationToken)
    {
        if (await LinesNeedingInstructionAsync(db, db.Access, tenant, zones, agencyId, order, cancellationToken) > 0)
            throw new DomainException("court-order.instruction",
                "A line in this scope now needs the adviser's instruction: the order or its record changed since the line "
                + "was added. Change the line and give the instruction.");
        // What the names on a record that is to be sealed keep is decided before the scope is declared, confirmed or carried out (B7).
        await CourtOrderNameFieldReading.RequireDecidedAsync(db, order, cancellationToken);
    }

    /// <summary>
    /// Why a line on this record needs the adviser's instruction whatever its disposition, or null: a known juvenile's
    /// record under a kind whose law does not reach one (D12), on a retained or obliterated line as on any other; removing
    /// whole a report that concerns someone besides the person (D14); removing an arrest, a citation or a name record
    /// that is not the person's; sealing a report that carries somebody else's criminal matter (B5); or taking someone out of a report, or off a record that stays, whom the order's search does not find to be the person.
    /// Read to decide; the answer is the refusal's text and names nobody.
    /// </summary>
    public static async Task<string?> InstructionNeededBecauseAsync(
        IApplicationDbContext db, RecordAccess access, ITenantProvider tenant, IAgencyTimeZoneProvider zones, Guid agencyId,
        CourtOrder order, string recordType, Guid recordId, string disposition, Guid? personNameId, CancellationToken cancellationToken)
    {
        var reasons = new List<string>();
        IReadOnlySet<Guid>? person = null;
        async Task<IReadOnlySet<Guid>> Person() =>
            person ??= await CourtOrderCandidateSearch.PersonAsync(db, access, tenant.GetJurisdictionId(), order, cancellationToken);

        if (CourtOrderKinds.FindAny(order.KindCode)?.JuvenileNote is { } juvenileNote)
        {
            var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
            var juvenile = await CourtOrderRecordFacts.JuvenileAsync(
                db, access, settings.AdultCriminalAge, zones.GetTimeZone(agencyId), await Person(), [(recordType, recordId)], cancellationToken);
            if (juvenile.Contains(recordId))
                reasons.Add(juvenileNote);
        }
        if (order.Effect == CourtOrders.Remove && disposition == CourtOrders.Remove
            && (await CourtOrderRecordFacts.ConcernsOthersAsync(db, access, await Person(), [(recordType, recordId)], cancellationToken)).Contains(recordId))
            reasons.Add(recordType is CourtOrders.IncidentRecord or CourtOrders.CaseRecord ? CourtOrders.SharedReportNote : CourtOrders.OtherPersonsRecordNote);
        if (SealsReport(disposition, recordType)
            && (await CourtOrderSealing.CarryOthersMatterAsync(db, access, await Person(), [(recordType, recordId)], cancellationToken)).Contains(recordId))
            reasons.Add(CourtOrders.OthersMatterNote);
        if (TakesOutSomeoneElse(disposition, personNameId, await Person()))
            reasons.Add(disposition == CourtOrders.ReIdentify ? CourtOrders.OtherPersonReplacedNote : CourtOrders.OtherPersonTakenOutNote);
        return reasons.Count == 0 ? null : string.Join(" ", reasons);
    }

    /// <summary>Whether the line seals a report, whole (D18), or its case, which is closed with it.</summary>
    private static bool SealsReport(string disposition, string recordType) =>
        disposition == CourtOrders.Seal && recordType is CourtOrders.IncidentRecord or CourtOrders.CaseRecord;

    /// <summary>Whether the line takes off a record that stays a person who is not one the search matched to the order's subject.</summary>
    private static bool TakesOutSomeoneElse(string disposition, Guid? personNameId, IReadOnlySet<Guid> person) =>
        disposition is CourtOrders.Obliterate or CourtOrders.ReIdentify && personNameId is { } id && !person.Contains(id);

    /// <summary>
    /// Puts a record on an order as a line, by every rule a line is put there by: who may decide on the record, what the order's effect allows of it, the
    /// report of a case, the person, the adviser's instruction, the entries taken off, a mistaken identity, and the record kept from disposal. The caller saves.
    /// Shared by the register's own request and by the look at the texts beside a seal, which puts a text's record on the order (B8).
    /// </summary>
    public static async Task<Guid> AddLineAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, CourtOrder order,
        AddCourtOrderScopeLineCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequireAgency(tenant);
        var access = db.Access;
        order.EnsureBeforeCarryOut();
        var number = await RecordNumberAsync(db, access, request.RecordType, request.RecordId, cancellationToken);
        await RequireMayDecideOnAsync(db, currentUser, access, order, [(request.RecordType, request.RecordId)], cancellationToken);
        order.EnsureDispositionAllowed(request.RecordType, request.Disposition);
        // B12: an order that lets somebody see sealed records lists sealed records only.
        if (request.Disposition == CourtOrders.Inspect)
            await CourtOrderInspections.RequireSealedAsync(db, request.RecordId, cancellationToken);
        await RequireReportOfCaseAsync(db, access, order, request.RecordType, request.RecordId, request.Disposition, cancellationToken, request.RetainClosed);
        await RequirePersonAsync(db, access, request.PersonNameId, cancellationToken);
        var instructionNeeded = await InstructionNeededBecauseAsync(
            db, access, tenant, zones, agencyId, order, request.RecordType, request.RecordId, request.Disposition, request.PersonNameId, cancellationToken);
        var involvements = await CourtOrderInvolvements.ToTakeOffAsync(
            db, access, request.Disposition, request.RecordType, request.RecordId, request.PersonNameId, request.InvolvementIds, cancellationToken);
        await CourtOrderIdentities.RequireAsync(
            db, access, request.Disposition, request.RecordType, request.RecordId, request.PersonNameId, request.SubstituteNameId, cancellationToken);
        var id = order.AddScopeLine(request.RecordType, request.RecordId, number, request.Disposition, request.PersonNameId,
            request.Note, request.RetainClosed, tenant.GetUserId(), DateTime.UtcNow, instructionNeeded, request.Instruction, involvements,
            new CourtOrderIdentity(request.IdentityBasis, request.SubstituteNameId, request.ProtectionOrderNamedWrongPerson));
        await KeepFromDisposalAsync(db, access, [(request.RecordType, request.RecordId)], cancellationToken);
        return id;
    }

    /// <summary>
    /// What an order does with a record follows from who is on it, so it is decided by a caller who can read name records
    /// (<see cref="RequireNameRead"/>) and from whom no victim on it is kept (1.27). Asked before anything of the order or the person, and answered
    /// the same whoever they name and whether or not the order has a line on the record: "already on this order" would tell them which
    /// record a line hidden from them (<see cref="WithheldLinesAsync"/>) is on. Nor would "not among the records the search found" do for a field
    /// contact: with a guess at the subject it would tell them who is on it.
    /// </summary>
    public static async Task RequireMayDecideOnAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, IReadOnlyCollection<(string RecordType, Guid RecordId)> records,
        CancellationToken cancellationToken)
    {
        RequireNameRead(access);
        var withheld = await CourtOrderInvolvements.WithheldAsync(db, user, access, records, WithholdsArrests(order), cancellationToken);
        if (withheld.Count == 0)
            return;
        var own = await CourtOrderInvolvements.WithheldForTheirOwnAsync(db, user, access, records, WithholdsArrests(order), cancellationToken);
        var types = records.Where(r => own.Contains(r.RecordId)).Select(r => r.RecordType).ToHashSet();
        throw new DomainException(CourtOrders.PseudonymCode,
            types.Contains(CourtOrders.IncidentRecord) || types.Contains(CourtOrders.CaseRecord) ? ReportWithheldMessage
            : types.Contains(CourtOrders.ArrestRecord) ? ArrestWithheldMessage
            : types.Count > 0 ? ContactWithheldMessage
            : LinkedArrestWithheldMessage);
    }

    /// <summary>Of a report or its case, whose own page shows the pseudonym to whoever is told this.</summary>
    private const string ReportWithheldMessage =
        "A victim on this record's report has a pseudonym. Only a user who may see the victim's name can decide what an order does with it.";

    /// <summary>The caller may be unable to open the arrest's report, and would learn that it has a victim to protect: never of a victim or a pseudonym.</summary>
    private const string ArrestWithheldMessage =
        "Something about this arrest is kept from you. Only a user who may see it can decide what an order does with it.";

    /// <summary>As <see cref="ArrestWithheldMessage"/>, in the words of the contact's own page (<see cref="FieldContacts.FieldContactPseudonyms"/>).</summary>
    private const string ContactWithheldMessage =
        "Something on this field contact is kept from you. Only a user who may see it can decide what an order does with it.";

    /// <summary>Of a record that shows them everything itself, beside an arrest they can open and that does not.</summary>
    private const string LinkedArrestWithheldMessage =
        "Something about an arrest that this record is linked to is kept from you. Only a user who may see it can decide what an order does with it.";

    /// <summary>
    /// Whether what <paramref name="order"/> does with an arrest tells who is on it: an order for mistaken identity takes a person off one, and any other takes the
    /// arrest as it is (<see cref="CourtOrder.EnsureDispositionAllowed"/> keeps it to that before anybody asks who is on it).
    /// </summary>
    public static bool WithholdsArrests(CourtOrder order) => order.Effect == CourtOrders.ReIdentify;

    /// <summary>
    /// Putting a record on an order, changing its line, or setting a candidate aside is a judgement about who the person on
    /// it is, made against the name index the candidates come from: a caller who cannot read name records gets "not found"
    /// for every record, so neither a success nor a refusal (a set-aside answering only a candidate, a line refused for
    /// want of the adviser's instruction on a juvenile's or someone else's record) tells them what the index or the record
    /// holds.
    /// </summary>
    public static void RequireNameRead(RecordAccess access)
    {
        if (!access.CanReadNames)
            throw new InvalidOperationException("Record not found.");
    }

    /// <summary>
    /// A case has no mark of its own: it carries its report's. So an order that restricts or seals one does nothing while the order does not do that to the
    /// report, and the line is refused before anybody takes it for done (the owner's default, 1.20 PR 6b). For the same reason a case is not exempt
    /// from sealing while its report is sealed. A case that an order to destroy lets the agency keep closed is sealed by its report's seal too, so the report
    /// is retained and closed on the same order (D16, PR 7b-3), and a case is not kept in ordinary use while its report is kept closed.
    /// </summary>
    public static async Task RequireReportOfCaseAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, string recordType, Guid recordId, string disposition, CancellationToken cancellationToken,
        bool? retainClosed = null)
    {
        if (recordType == CourtOrders.CaseRecord && FollowsItsReport(disposition)
            && await IsAnyWithoutReportAsync(db, access, order, [(recordId, disposition, retainClosed == true)], cancellationToken))
            throw new DomainException(CourtOrders.CaseAloneCode, disposition switch
            {
                CourtOrders.Exempt => "A case is closed with its report, which this order seals. Change what the order does to the report first.",
                CourtOrders.Retain when retainClosed != true =>
                    "A case is closed with its report, which this order keeps closed. Keep the case closed too, or change what the order does to the report first.",
                _ => "A case takes this restriction from its report, which is not on this order in the same way. Put the report on the order first.",
            });
    }

    private static bool FollowsItsReport(string disposition) =>
        disposition is CourtOrders.Restrict or CourtOrders.Seal or CourtOrders.Exempt or CourtOrders.Retain;

    /// <summary>
    /// The same of every line, for a scope that lost the report since. It is said to whoever declares the scope complete, who may not be able to open
    /// what it is about, so it names no kind of record (D25).
    /// </summary>
    public static async Task RequireReportsOfCasesAsync(IApplicationDbContext db, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        var cases = order.ScopeLines.Where(l => l.RecordType == CourtOrders.CaseRecord && FollowsItsReport(l.Disposition))
            .Select(l => (l.RecordId, l.Disposition, l.IsRetainedClosed)).ToList();
        if (await IsAnyWithoutReportAsync(db, access, order, cases, cancellationToken))
            throw new DomainException(CourtOrders.CaseAloneCode,
                "Something on this order takes its restriction from a record that the order does not treat the same way. Open the scope again, and put that record "
                + "on the order as well, or change what is done to one of the two.");
    }

    /// <summary>
    /// Whether one of the cases has a line that its report's makes untrue: restricted, sealed or kept closed while the order does not do that to the report, exempt
    /// while it seals the report, or kept in ordinary use while it keeps the report closed. A case that is gone has none.
    /// </summary>
    private static async Task<bool> IsAnyWithoutReportAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, IReadOnlyCollection<(Guid CaseId, string Disposition, bool Closed)> cases,
        CancellationToken cancellationToken)
    {
        if (cases.Count == 0)
            return false;
        var caseIds = cases.Select(c => c.CaseId).ToList();
        var reportOf = await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => caseIds.Contains(c.Id))
            .Select(c => new { c.Id, c.IncidentId }).ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        bool IsReport(Guid caseId, string disposition) =>
            order.ScopeLines.Any(l => l.RecordType == CourtOrders.IncidentRecord && l.RecordId == reportOf[caseId] && l.Disposition == disposition
                                      && (disposition != CourtOrders.Retain || l.IsRetainedClosed));
        return cases.Where(c => reportOf.ContainsKey(c.CaseId)).Any(c => c.Disposition switch
        {
            CourtOrders.Exempt => IsReport(c.CaseId, CourtOrders.Seal),
            CourtOrders.Retain when !c.Closed => IsReport(c.CaseId, CourtOrders.Retain),
            _ => !IsReport(c.CaseId, c.Disposition),
        });
    }

    /// <summary>The person a scope line names must be a name record the caller can read; otherwise not found.</summary>
    public static async Task RequirePersonAsync(
        IApplicationDbContext db, RecordAccess access, Guid? personNameId, CancellationToken cancellationToken)
    {
        if (personNameId is not { } id)
            return;
        var exists = access.CanReadNames && await db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AnyAsync(n => n.Id == id, cancellationToken);
        if (!exists)
            throw new InvalidOperationException("Record not found.");
    }

    /// <summary>
    /// A second person must be able to open every record they approve: each line in the scope and each candidate set
    /// aside from it (D8, D32). Refused otherwise, naming no record; and since they may be able to open the record itself, and only what the
    /// order says of it is kept from them (1.27), it speaks of what is shown.
    /// </summary>
    public static async Task RequireAllReadableAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, string what, CancellationToken cancellationToken)
    {
        var lines = await ReadableLinesAsync(db, user, access, order, cancellationToken);
        var setAsides = await ReadableSetAsidesAsync(db, user, access, order, cancellationToken);
        if (lines.Count != order.ScopeLines.Count || setAsides.Count != order.SetAsides.Count)
            throw new DomainException("court-order.scope.unreadable",
                $"This order's scope holds a record that is not shown to you, in it or set aside from it, so you cannot {what}.");
    }
}

internal static class CourtOrderValidation
{
    public static void Details<T>(AbstractValidator<T> v, Func<T, string?> court, Func<T, string?> causeNumber,
        Func<T, string?> county, Func<T, string> subjectName, Func<T, string?> authority)
    {
        v.RuleFor(x => court(x)).MaximumLength(CourtOrders.CourtMaxLength).WithName("Court");
        v.RuleFor(x => causeNumber(x)).MaximumLength(CourtOrders.CauseNumberMaxLength).WithName("CauseNumber");
        v.RuleFor(x => county(x)).MaximumLength(CourtOrders.CountyMaxLength).WithName("County");
        v.RuleFor(x => subjectName(x)).NotEmpty().MaximumLength(CourtOrders.SubjectNameMaxLength).WithName("SubjectName");
        v.RuleFor(x => authority(x)).MaximumLength(CourtOrders.AuthorityMaxLength).WithName("Authority");
    }

    public static void Receipt<T>(AbstractValidator<T> v, Func<T, string?> from, Func<T, string?> by)
    {
        v.RuleFor(x => from(x)).Must(f => f is not null && CourtOrders.Senders.Contains(f))
            .WithName("ReceivedFrom").WithMessage($"Say who sent it: {string.Join(", ", CourtOrders.Senders)}.");
        v.RuleFor(x => by(x)).Must(m => m is not null && CourtOrders.Methods.Contains(m))
            .WithName("ReceivedBy").WithMessage($"Say how it arrived: {string.Join(", ", CourtOrders.Methods)}.");
    }

    public static void Matter(InlineValidator<CourtOrderMatterInput> m)
    {
        m.RuleFor(x => x.Description).NotEmpty().MaximumLength(CourtOrders.MatterDescriptionMaxLength);
        m.RuleFor(x => x.CaseNumber).MaximumLength(CourtOrders.CauseNumberMaxLength);
        m.RuleFor(x => x.ArrestingAgency).MaximumLength(CourtOrders.ArrestingAgencyMaxLength);
        m.RuleFor(x => x.StateTrackingNumber).MaximumLength(CourtOrders.TrackingNumberMaxLength);
    }

    public static void ScopeLine<T>(
        AbstractValidator<T> v, Func<T, string> disposition, Func<T, string?> note, Func<T, string?> instruction,
        Func<T, IReadOnlyList<Guid>?> involvementIds, Func<T, string?> identityBasis)
    {
        v.RuleFor(x => disposition(x)).Must(d => CourtOrders.Dispositions.Contains(d))
            .WithName("Disposition").WithMessage($"Use one of: {string.Join(", ", CourtOrders.Dispositions)}.");
        v.RuleFor(x => note(x)).MaximumLength(CourtOrders.NoteMaxLength).WithName("Note");
        v.RuleFor(x => instruction(x)).MaximumLength(CourtOrders.InstructionMaxLength).WithName("Instruction");
        v.RuleFor(x => involvementIds(x)).Must(ids => ids is null || ids.Count <= CourtOrders.MaxLineInvolvements)
            .WithName("InvolvementIds").WithMessage($"A line takes at most {CourtOrders.MaxLineInvolvements} entries off a report.");
        v.RuleFor(x => identityBasis(x)).Must(b => b is null || CourtOrders.IdentityBases.Contains(b))
            .WithName("IdentityBasis").WithMessage($"Use one of: {string.Join(", ", CourtOrders.IdentityBases)}.");
    }
}

public sealed class LogCourtOrderValidator : AbstractValidator<LogCourtOrderCommand>
{
    public LogCourtOrderValidator()
    {
        RuleFor(x => x.KindCode).NotEmpty().MaximumLength(CourtOrders.KindCodeMaxLength);
        CourtOrderValidation.Details(this, x => x.Court, x => x.CauseNumber, x => x.County, x => x.SubjectName, x => x.Authority);
        When(x => x.ReceivedOn is not null, () => CourtOrderValidation.Receipt(this, x => x.ReceivedFrom, x => x.ReceivedBy));
        RuleFor(x => x.ReceivedFrom).Null().When(x => x.ReceivedOn is null)
            .WithMessage("A petition notice has no receipt of an order. Give the day the order was received, or leave this out.");
        RuleFor(x => x.ReceivedBy).Null().When(x => x.ReceivedOn is null)
            .WithMessage("A petition notice has no receipt of an order. Give the day the order was received, or leave this out.");
        RuleFor(x => x.Matters).Must(m => m is null || m.Count <= CourtOrders.MaxMatters)
            .WithMessage($"An order lists at most {CourtOrders.MaxMatters} matters.");
        RuleForEach(x => x.Matters).NotNull().ChildRules(CourtOrderValidation.Matter);
        When(x => x.Inspection is not null, () => RuleFor(x => x.Inspection!).SetValidator(new CourtOrderInspectionInputValidator()));
    }
}

public sealed class UpdateCourtOrderValidator : AbstractValidator<UpdateCourtOrderCommand>
{
    public UpdateCourtOrderValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        CourtOrderValidation.Details(this, x => x.Court, x => x.CauseNumber, x => x.County, x => x.SubjectName, x => x.Authority);
    }
}

public sealed class RecordCourtOrderReceiptValidator : AbstractValidator<RecordCourtOrderReceiptCommand>
{
    public RecordCourtOrderReceiptValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        CourtOrderValidation.Receipt(this, x => x.ReceivedFrom, x => x.ReceivedBy);
    }
}

public sealed class SetCourtOrderDueDateValidator : AbstractValidator<SetCourtOrderDueDateCommand>
{
    public SetCourtOrderDueDateValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Note).MaximumLength(CourtOrders.NoteMaxLength);
    }
}

public sealed class AddCourtOrderMatterValidator : AbstractValidator<AddCourtOrderMatterCommand>
{
    public AddCourtOrderMatterValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Matter).NotNull().ChildRules(CourtOrderValidation.Matter);
    }
}

public sealed class RemoveCourtOrderMatterValidator : AbstractValidator<RemoveCourtOrderMatterCommand>
{
    public RemoveCourtOrderMatterValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.MatterId).NotEmpty();
    }
}

public sealed class AddCourtOrderScopeLineValidator : AbstractValidator<AddCourtOrderScopeLineCommand>
{
    public AddCourtOrderScopeLineValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.RecordId).NotEmpty();
        RuleFor(x => x.RecordType).Must(t => CourtOrders.RecordTypes.Contains(t))
            .WithMessage($"Use one of: {string.Join(", ", CourtOrders.RecordTypes)}.");
        CourtOrderValidation.ScopeLine(this, x => x.Disposition, x => x.Note, x => x.Instruction, x => x.InvolvementIds, x => x.IdentityBasis);
    }
}

public sealed class ChangeCourtOrderScopeLineValidator : AbstractValidator<ChangeCourtOrderScopeLineCommand>
{
    public ChangeCourtOrderScopeLineValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        CourtOrderValidation.ScopeLine(this, x => x.Disposition, x => x.Note, x => x.Instruction, x => x.InvolvementIds, x => x.IdentityBasis);
    }
}

public sealed class RemoveCourtOrderScopeLineValidator : AbstractValidator<RemoveCourtOrderScopeLineCommand>
{
    public RemoveCourtOrderScopeLineValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
    }
}

public sealed class SetAsideCourtOrderCandidatesValidator : AbstractValidator<SetAsideCourtOrderCandidatesCommand>
{
    private static readonly IReadOnlyList<string> CandidateTypes = CourtOrders.SetAsideRecordTypes;

    public SetAsideCourtOrderCandidatesValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Records).NotEmpty()
            .Must(r => r is null || r.Count <= CourtOrders.MaxSetAsidesPerRequest)
            .WithMessage($"Set aside at most {CourtOrders.MaxSetAsidesPerRequest} records at a time.");
        RuleForEach(x => x.Records).NotNull().ChildRules(r =>
        {
            r.RuleFor(x => x.RecordId).NotEmpty();
            r.RuleFor(x => x.RecordType).Must(t => CandidateTypes.Contains(t))
                .WithMessage($"Use one of: {string.Join(", ", CandidateTypes)}.");
        });
        RuleFor(x => x.Reason).Must(r => CourtOrders.SetAsideReasons.Contains(r))
            .WithMessage($"Use one of: {string.Join(", ", CourtOrders.SetAsideReasons)}.");
        RuleFor(x => x.Note).MaximumLength(CourtOrders.NoteMaxLength);
    }
}

public sealed class RemoveCourtOrderSetAsideValidator : AbstractValidator<RemoveCourtOrderSetAsideCommand>
{
    public RemoveCourtOrderSetAsideValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.SetAsideId).NotEmpty();
    }
}

public sealed class DeclareCourtOrderScopeCompleteValidator : AbstractValidator<DeclareCourtOrderScopeCompleteCommand>
{
    public DeclareCourtOrderScopeCompleteValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class ReopenCourtOrderScopeValidator : AbstractValidator<ReopenCourtOrderScopeCommand>
{
    public ReopenCourtOrderScopeValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class ConfirmCourtOrderScopeValidator : AbstractValidator<ConfirmCourtOrderScopeCommand>
{
    public ConfirmCourtOrderScopeValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ScopeVersion).NotEmpty();
    }
}

public sealed class HoldCourtOrderValidator : AbstractValidator<HoldCourtOrderCommand>
{
    public HoldCourtOrderValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Reason).Must(r => CourtOrders.HoldReasons.Contains(r))
            .WithMessage($"Use one of: {string.Join(", ", CourtOrders.HoldReasons)}.");
        RuleFor(x => x.Note).MaximumLength(CourtOrders.NoteMaxLength);
    }
}

public sealed class ReleaseCourtOrderHoldValidator : AbstractValidator<ReleaseCourtOrderHoldCommand>
{
    public ReleaseCourtOrderHoldValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class CancelCourtOrderCloseValidator : AbstractValidator<CancelCourtOrderCloseCommand>
{
    public CancelCourtOrderCloseValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class ConfirmCourtOrderCloseValidator : AbstractValidator<ConfirmCourtOrderCloseCommand>
{
    public ConfirmCourtOrderCloseValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Outcome).Must(o => CourtOrders.ClosingOutcomes.Contains(o))
            .WithMessage($"Use one of: {string.Join(", ", CourtOrders.ClosingOutcomes)}.");
        RuleFor(x => x.Version).NotEmpty();
    }
}

public sealed class ProposeCourtOrderCloseValidator : AbstractValidator<ProposeCourtOrderCloseCommand>
{
    public ProposeCourtOrderCloseValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Outcome).Must(o => CourtOrders.ClosingOutcomes.Contains(o))
            .WithMessage($"Use one of: {string.Join(", ", CourtOrders.ClosingOutcomes)}.");
        RuleFor(x => x.Note).MaximumLength(CourtOrders.NoteMaxLength);
    }
}

public sealed class LogCourtOrderHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, IRecordsCustodians custodians)
    : IRequestHandler<LogCourtOrderCommand, LoggedCourtOrder>
{
    public async Task<LoggedCourtOrder> Handle(LogCourtOrderCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        // Logging needs the register's read permission too: the caller is shown the order it creates.
        if (!db.Access.CanReadCourtOrders)
            throw new UnauthorizedAccessException("Logging a court order needs permission to read the register.");
        // First, so that no other refusal depends on whether there is such a line (PR 7b-4).
        if (request.OfRetainedLineId is { } retained)
            await CourtOrderRetainedLines.RequireRemovableAsync(db, currentUser, custodians, tenant, retained, cancellationToken);

        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        // Only a kind the agency's state offers: an agency outside Texas never logs under a Texas statute (D3, D33).
        var kind = settings.State.FindCourtOrderKind(request.KindCode)
            ?? throw new DomainException("court-order.kind", "That kind of order is not one this agency's state offers.");
        // An order that lets somebody see sealed records is a custodian's to log (D19).
        CourtOrderInspections.RequireCustodianToLog(db.Access, kind);

        var now = DateTime.UtcNow;
        var today = CourtOrderRules.Today(zones, agencyId, now);
        var receipt = request.ReceivedOn is { } receivedOn
            ? new CourtOrderReceipt(receivedOn, request.ReceivedFrom!, request.ReceivedBy!)
            : null;

        CourtOrder Build(int year, long number) => CourtOrder.Log(
            tenant.GetJurisdictionId(), agencyId, year, number, kind,
            CourtOrderRules.Details(request.Court, request.CauseNumber, request.County, request.SignedOn, request.FinalOn,
                request.SubjectName, request.SubjectDateOfBirth, request.Authority, request.ReturnOnly),
            receipt, request.HearingOn, (request.Matters ?? []).Select(CourtOrderRules.Matter), settings.TargetDays, today,
            tenant.GetUserId(), now, request.Inspection?.ToDetails(), request.OfRetainedLineId);

        // The domain's own refusals (a date that has not come, no court, no authority) come before a number is taken:
        // a refused entry must leave no gap in a sequence whose gaps are never explained (D25).
        _ = Build(today.Year, 1);

        // Numbered like records requests (1.19): reserved in its own save, before anything else is tracked.
        var (year, number) = await AgencyNumbers.ReserveAsync(db, tenant, zones, CourtOrders.SequenceKey, now, cancellationToken);
        var order = Build(year, number);
        db.CourtOrders.Add(order);
        await db.SaveChangesAsync(cancellationToken);
        return new LoggedCourtOrder(order.Id, order.DisplayNumber, order.Status, order.DueOn, order.DueBasis);
    }
}

public sealed class UpdateCourtOrderHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICourtOrderExecutor executor)
    : IRequestHandler<UpdateCourtOrderCommand>
{
    public async Task Handle(UpdateCourtOrderCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        var now = DateTime.UtcNow;
        order.Update(
            CourtOrderRules.Details(request.Court, request.CauseNumber, request.County, request.SignedOn, request.FinalOn,
                request.SubjectName, request.SubjectDateOfBirth, request.Authority, request.ReturnOnly),
            request.HearingOn, CourtOrderRules.Today(zones, agencyId, now));
        // Corrected to somebody else, what the journal says of the person whom a later order took out of a record is not of them (PR 10c).
        await executor.SaveEndingAsync(db, order, tenant.GetUserId(), now, cancellationToken);
    }
}

public sealed class RecordCourtOrderReceiptHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<RecordCourtOrderReceiptCommand>
{
    public async Task Handle(RecordCourtOrderReceiptCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        var now = DateTime.UtcNow;
        var today = CourtOrderRules.Today(zones, agencyId, now);
        var receipt = new CourtOrderReceipt(request.ReceivedOn, request.ReceivedFrom, request.ReceivedBy);
        if (order.Status is CourtOrders.Noticed or CourtOrders.CannotIdentify)
            order.ReceiveOrder(receipt, settings.TargetDays, today, tenant.GetUserId(), now);
        else
            order.CorrectReceipt(receipt, settings.TargetDays, today);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class SetCourtOrderDueDateHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<SetCourtOrderDueDateCommand>
{
    public async Task Handle(SetCourtOrderDueDateCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.SetDueOn(request.DueOn, request.Note);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class AddCourtOrderMatterHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<AddCourtOrderMatterCommand, Guid>
{
    public async Task<Guid> Handle(AddCourtOrderMatterCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        var id = order.AddMatter(CourtOrderRules.Matter(request.Matter), CourtOrderRules.Today(zones, agencyId, DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

public sealed class RemoveCourtOrderMatterHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<RemoveCourtOrderMatterCommand>
{
    public async Task Handle(RemoveCourtOrderMatterCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.RemoveMatter(request.MatterId);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class AddCourtOrderScopeLineHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser)
    : IRequestHandler<AddCourtOrderScopeLineCommand, Guid>
{
    public async Task<Guid> Handle(AddCourtOrderScopeLineCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        var id = await CourtOrderRules.AddLineAsync(db, tenant, zones, currentUser, order, request, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

public sealed class ChangeCourtOrderScopeLineHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, ICourtOrderExecutor executor)
    : IRequestHandler<ChangeCourtOrderScopeLineCommand>
{
    public async Task Handle(ChangeCourtOrderScopeLineCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.EnsureBeforeCarryOut();
        var access = db.Access;
        await CourtOrderRules.RequireLineRecordReadableAsync(db, currentUser, access, order, request.LineId, cancellationToken);
        var line = order.ScopeLines.FirstOrDefault(l => l.Id == request.LineId);
        if (line is not null)
        {
            await CourtOrderRules.RequireMayDecideOnAsync(db, currentUser, access, order, [(line.RecordType, line.RecordId)], cancellationToken);
            order.EnsureDispositionAllowed(line.RecordType, request.Disposition);
            await CourtOrderRules.RequireReportOfCaseAsync(
                db, access, order, line.RecordType, line.RecordId, request.Disposition, cancellationToken, request.RetainClosed);
        }
        await CourtOrderRules.RequirePersonAsync(db, access, request.PersonNameId, cancellationToken);
        string? instructionNeeded = null;
        IReadOnlyList<Guid> involvements = [];
        if (line is not null)
        {
            instructionNeeded = await CourtOrderRules.InstructionNeededBecauseAsync(
                db, access, tenant, zones, agencyId, order, line.RecordType, line.RecordId, request.Disposition, request.PersonNameId, cancellationToken);
            involvements = await CourtOrderInvolvements.ToTakeOffAsync(
                db, access, request.Disposition, line.RecordType, line.RecordId, request.PersonNameId, request.InvolvementIds, cancellationToken);
            await CourtOrderIdentities.RequireAsync(
                db, access, request.Disposition, line.RecordType, line.RecordId, request.PersonNameId, request.SubstituteNameId, cancellationToken);
        }
        order.ChangeScopeLine(request.LineId, request.Disposition, request.PersonNameId, request.Note, request.RetainClosed,
            instructionNeeded, request.Instruction, involvements,
            new CourtOrderIdentity(request.IdentityBasis, request.SubstituteNameId, request.ProtectionOrderNamedWrongPerson));
        // As when the order's own person is corrected (UpdateCourtOrderHandler).
        await executor.SaveEndingAsync(db, order, tenant.GetUserId(), DateTime.UtcNow, cancellationToken);
    }
}

public sealed class RemoveCourtOrderScopeLineHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<RemoveCourtOrderScopeLineCommand>
{
    public async Task Handle(RemoveCourtOrderScopeLineCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.EnsureBeforeCarryOut();
        await CourtOrderRules.RequireLineRecordReadableAsync(db, currentUser, db.Access, order, request.LineId, cancellationToken, orGone: true);
        order.RemoveScopeLine(request.LineId);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class SetAsideCourtOrderCandidatesHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser)
    : IRequestHandler<SetAsideCourtOrderCandidatesCommand>
{
    public async Task Handle(SetAsideCourtOrderCandidatesCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        // Once the order is carried out only what was found since is decided (B15 (f)), and the scope stays as it is.
        var foundSince = order.Status == CourtOrders.CarriedOut;
        if (!foundSince)
            order.EnsureBeforeCarryOut();

        // Each record must be one the caller could put on the order (otherwise not found, as for a scope line), and one the
        // search proposes for it now: a set-aside answers a candidate, and nothing else is one.
        var records = new List<CourtOrderRecordRef>();
        foreach (var group in request.Records.DistinctBy(r => (r.RecordType, r.RecordId)).GroupBy(r => r.RecordType))
        {
            var numbers = await CourtOrderRules.RecordNumbersAsync(db, access, group.Key, group.Select(r => r.RecordId).ToList(), cancellationToken);
            records.AddRange(group.Select(r => numbers.TryGetValue(r.RecordId, out var number)
                ? new CourtOrderRecordRef(r.RecordType, r.RecordId, number)
                : throw new InvalidOperationException("Record not found.")));
        }
        await CourtOrderRules.RequireMayDecideOnAsync(
            db, currentUser, access, order, records.Select(r => (r.RecordType, r.RecordId)).ToList(), cancellationToken);
        var found = await CourtOrderCandidateSearch.RunAsync(
            db, access, tenant.GetJurisdictionId(), order, zones.GetTimeZone(agencyId), cancellationToken);
        // One that a carried-out line hides from the caller is refused as one the search does not list for them: "already on this order" would say which it is.
        var counted = await CourtOrderRules.CountedOnlyAsync(db, currentUser, access, order, cancellationToken);
        var candidates = found.Candidates.Where(c => !counted.Contains(c.RecordId)).Select(c => (c.RecordType, c.RecordId)).ToHashSet();
        if (records.Any(r => !candidates.Contains((r.RecordType, r.RecordId))))
            throw new DomainException("court-order.record", "A record named is not among the records the search lists for you on this order.");

        if (foundSince)
            order.SetAsideFoundSince(records, request.Reason, request.Note, tenant.GetUserId(), DateTime.UtcNow);
        else
            order.SetAside(records, request.Reason, request.Note, tenant.GetUserId(), DateTime.UtcNow);
        await CourtOrderRules.KeepFromDisposalAsync(db, access, records.Select(r => (r.RecordType, r.RecordId)), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class RemoveCourtOrderSetAsideHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<RemoveCourtOrderSetAsideCommand>
{
    public async Task Handle(RemoveCourtOrderSetAsideCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.EnsureBeforeCarryOut();
        await CourtOrderRules.RequireSetAsideReadableAsync(db, currentUser, db.Access, order, request.SetAsideId, cancellationToken);
        order.RemoveSetAside(request.SetAsideId);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class DeclareCourtOrderScopeCompleteHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser)
    : IRequestHandler<DeclareCourtOrderScopeCompleteCommand>
{
    public async Task Handle(DeclareCourtOrderScopeCompleteCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        // With no line, whether the scope can be declared turns on the reasons of its set-asides (one handled by hand is a
        // record the order reaches): the declarer must be able to open each, or the answer would tell them the reason of
        // one they cannot (D25).
        if (order.Status == CourtOrders.Received && order.ScopeLines.Count == 0)
            await CourtOrderRules.RequireAllReadableAsync(db, currentUser, db.Access, order, "declare it complete", cancellationToken);
        var undecided = order.Status == CourtOrders.Received
            ? await CourtOrderRules.UndecidedCandidatesAsync(db, tenant, zones, agencyId, order, cancellationToken)
            : 0;
        if (order.Status == CourtOrders.Received)
        {
            await CourtOrderRules.RequireInstructionsAsync(db, tenant, zones, agencyId, order, cancellationToken);
            await CourtOrderIdentities.RequireDecidedAsync(db, db.Access, order, cancellationToken);
            await CourtOrderRules.RequireReportsOfCasesAsync(db, db.Access, order, cancellationToken);
        }
        order.DeclareScopeComplete(tenant.GetUserId(), DateTime.UtcNow, undecided);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ReopenCourtOrderScopeHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<ReopenCourtOrderScopeCommand>
{
    public async Task Handle(ReopenCourtOrderScopeCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.ReopenScope();
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ConfirmCourtOrderScopeHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, IRecordsCustodians custodians)
    : IRequestHandler<ConfirmCourtOrderScopeCommand>
{
    public async Task Handle(ConfirmCourtOrderScopeCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        // Where the search may leave a sealed record out, a custodian confirms, from whom it leaves none out (D8, B2).
        var custody = await CourtOrderCustody.ReadAsync(db, custodians, tenant, cancellationToken);
        custody.RequireMayConfirm(db.Access);
        // A record the order keeps closed is sealed when it is carried out: that scope is a custodian's to confirm, whatever the agency holds (B3).
        if (order.HasClosedRetainedLine)
            custody.RequireCustodian(db.Access, keepsClosed: true);
        // An approval names what it approves: a scope with a record the confirmer cannot open, in it or set aside from it,
        // is not theirs to confirm.
        await CourtOrderRules.RequireAllReadableAsync(db, currentUser, db.Access, order, "confirm it", cancellationToken);
        // What was decided about each detail learned from a record is confirmed with the scope (D17), so the confirmer reads them all.
        if (await CourtOrderLineRowReading.HidesAnyAsync(db, currentUser, db.Access, order, cancellationToken))
            throw new DomainException("court-order.scope.unreadable",
                "This order's scope decides on a detail that you cannot open: it is on a name record, or about a place or a vehicle, that is closed to you. You cannot confirm it.");
        var undecided = order.Status == CourtOrders.Scoped
            ? await CourtOrderRules.UndecidedCandidatesAsync(db, tenant, zones, agencyId, order, cancellationToken)
            : 0;
        if (order.Status == CourtOrders.Scoped)
        {
            await CourtOrderRules.RequireInstructionsAsync(db, tenant, zones, agencyId, order, cancellationToken);
            await CourtOrderIdentities.RequireDecidedAsync(db, db.Access, order, cancellationToken);
            await CourtOrderRules.RequireReportsOfCasesAsync(db, db.Access, order, cancellationToken);
        }
        order.Confirm(request.ScopeVersion, tenant.GetUserId(), settings.RequiresAnotherUser, DateTime.UtcNow, undecided);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class HoldCourtOrderHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<HoldCourtOrderCommand>
{
    public async Task Handle(HoldCourtOrderCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.Hold(request.Reason, request.Note, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ReleaseCourtOrderHoldHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<ReleaseCourtOrderHoldCommand>
{
    public async Task Handle(ReleaseCourtOrderHoldCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.ReleaseHold();
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ProposeCourtOrderCloseHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, ICourtOrderExecutor executor)
    : IRequestHandler<ProposeCourtOrderCloseCommand>
{
    /// <summary>
    /// An order that is withdrawn, or closed because the agency holds no records, ended for good with nothing done to any
    /// (<see cref="CourtOrders.FinalOutcomes"/>). The register cannot say alone that nothing was: after a restored backup it can have the order from
    /// before its scope was confirmed, while the journal says that it was carried out (D29). Closed so, it would contradict the journal, and what
    /// another restored backup brings back would be hidden and never removed again. Such an order is carried out again where its records are there,
    /// and else stays open with what is known of it (roadmap 1.20 PR 4d-2). Where the journal, or an entry that may be the order's, cannot be read, nobody
    /// can tell, and the close waits.
    /// </summary>
    internal static async Task RequireNeverCarriedOutAsync(ICourtOrderExecutor executor, CourtOrder order, string? outcome, CancellationToken cancellationToken)
    {
        // An order that the register itself says was carried out, or left to the system, is refused by its own rule, in that rule's words.
        if (outcome is null || !CourtOrders.FinalOutcomes.Contains(outcome) || !order.IsBeforeCarryOut)
            return;
        switch (await executor.WasCarriedOutAsync(order.Id, cancellationToken))
        {
            case true:
                throw new DomainException("court-order.status",
                    "This order cannot be closed this way: the journal of carried-out orders says that it was carried out, which the "
                    + "register does not say since a backup was restored. If its records are there, confirm its scope and carry it out again. If they are not, the "
                    + "system has removed them again: put the order on hold, and say in the note that it was carried out.");
            case null:
                throw new DomainException("court-order.status",
                    "Whether this order was carried out cannot be told now, because the journal of carried-out orders cannot be read in full. It can be closed this way once it can.");
        }
    }

    public async Task Handle(ProposeCourtOrderCloseCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        // "No records" and "cannot identify" rest on the candidates set aside, and are refused while one is handled by hand:
        // the proposer, like the confirmer, must be able to open each, or the answer would tell them the reason of one they
        // cannot (D25).
        if (request.Outcome is CourtOrders.NoRecords or CourtOrders.CannotIdentify && order.Status == CourtOrders.Received)
            await CourtOrderRules.RequireAllReadableAsync(db, currentUser, db.Access, order, "close it this way", cancellationToken);
        // "No records" and "cannot identify" need a search that leaves nothing undecided (D8); a withdrawal does not.
        var undecided = request.Outcome is CourtOrders.NoRecords or CourtOrders.CannotIdentify && order.Status == CourtOrders.Received
            ? await CourtOrderRules.UndecidedCandidatesAsync(db, tenant, zones, agencyId, order, cancellationToken)
            : 0;
        await RequireNeverCarriedOutAsync(executor, order, request.Outcome, cancellationToken);
        order.ProposeClose(request.Outcome, request.Note, tenant.GetUserId(), DateTime.UtcNow, undecided);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class CancelCourtOrderCloseHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<CancelCourtOrderCloseCommand>
{
    public async Task Handle(CancelCourtOrderCloseCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.CancelProposedClose();
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ConfirmCourtOrderCloseHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, IRecordsCustodians custodians,
    ICourtOrderExecutor executor)
    : IRequestHandler<ConfirmCourtOrderCloseCommand>
{
    public async Task Handle(ConfirmCourtOrderCloseCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.Version);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        // "No records" and "cannot identify" say that the search found nothing the order reaches, so they are confirmed as a scope is (B1). A withdrawal
        // rests on no search.
        if (order.ProposedOutcome is CourtOrders.NoRecords or CourtOrders.CannotIdentify)
            (await CourtOrderCustody.ReadAsync(db, custodians, tenant, cancellationToken)).RequireMayConfirm(db.Access);
        // Asked again: the backup can have been restored between the proposal and this, or have brought the proposal back. Before the records are
        // asked for: the check hides them from everybody, and "you cannot open them" would send the confirmer nowhere.
        await ProposeCourtOrderCloseHandler.RequireNeverCarriedOutAsync(executor, order, order.ProposedOutcome, cancellationToken);
        // A withdrawal can end an order with records in its scope, with nothing done to them, and "no records" rests on the
        // candidates set aside: as for the scope, the second person must be able to open what they let go.
        await CourtOrderRules.RequireAllReadableAsync(db, currentUser, db.Access, order, "confirm its close", cancellationToken);
        var undecided = order.ProposedOutcome is CourtOrders.NoRecords or CourtOrders.CannotIdentify && order.Status == CourtOrders.Received
            ? await CourtOrderRules.UndecidedCandidatesAsync(db, tenant, zones, agencyId, order, cancellationToken)
            : 0;
        var now = DateTime.UtcNow;
        order.ConfirmClose(request.Outcome, tenant.GetUserId(), settings.RequiresAnotherUser, now, undecided);
        await CourtOrderEnding.SaveClosedAsync(db, executor, order, settings.KeepsCourtReference, tenant.GetUserId(), now, cancellationToken);
    }
}

using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A person on a contact as entered (D4): identified by a name record, with the record's copy as it is now, or
/// unidentified, with a description. A copy may stand without a name record: a stop recorded from a citation or arrest that
/// has none takes the copy that record holds (A5). <see cref="VehicleNumber"/> is the position, from 1, of the vehicle they
/// were in.
/// </summary>
public sealed record FieldContactPersonInput
{
    /// <summary>
    /// The contact's line (<see cref="FieldContactPerson.Id"/>) this one keeps, in a change; null for a person put on it now.
    /// A kept line keeps its id, which a name merge's entries name it by (D23).
    /// </summary>
    public Guid? LineId { get; init; }

    public FieldContactPersonRole Role { get; init; }
    public Guid? NameId { get; init; }
    public ReportPersonSnapshot? Snapshot { get; init; }
    public int? EstimatedAgeLow { get; init; }
    public int? EstimatedAgeHigh { get; init; }

    /// <summary>Description and clothing as seen at the time.</summary>
    public string? DescriptionAtTime { get; init; }

    public int? VehicleNumber { get; init; }
}

/// <summary>
/// A vehicle on a contact as entered (D5): a vehicle record, with its copy as it is now, or the plate or a description.
/// The plate seen is the copy's unless one is given.
/// </summary>
public sealed record FieldContactVehicleInput
{
    /// <summary>The contact's line (<see cref="FieldContactVehicle.Id"/>) this one keeps, in a change; null for a vehicle put on it now.</summary>
    public Guid? LineId { get; init; }

    public Guid? VehicleId { get; init; }
    public ReportVehicleSnapshot? Snapshot { get; init; }
    public string? PlateNumber { get; init; }
    public string? PlateStateCode { get; init; }
    public string? Description { get; init; }
}

/// <summary>An action taken (D7): an item of the agency's <c>FieldContactAction</c> list, with its own basis if one is given.</summary>
public sealed record FieldContactActionInput(Guid ActionId, string? Basis = null);

/// <summary>A contact's facts as entered (roadmap 1.17, D2 to D7).</summary>
public sealed record FieldContactDetails
{
    public FieldContactKind Kind { get; init; }

    /// <summary>
    /// An item of the agency's <c>FieldContactReason</c> list. Every kind needs one but a motor vehicle stop, whose reason is
    /// one of its stop answers (the owner's ruling of 20 December 2026, amendment A7).
    /// </summary>
    public Guid? ReasonId { get; init; }

    public AgencyLocalTime ContactedAt { get; init; }
    public DateTime? EndedAtUtc { get; init; }

    /// <summary>A place of the location index; it may be an approximate one (D6).</summary>
    public Guid LocationId { get; init; }

    /// <summary>Where exactly, in a few words.</summary>
    public string? LocationDetail { get; init; }

    public string? LegalBasis { get; init; }
    public string? Narrative { get; init; }

    public IReadOnlyList<FieldContactPersonInput> Persons { get; init; } = [];
    public IReadOnlyList<FieldContactVehicleInput> Vehicles { get; init; } = [];
    public IReadOnlyList<FieldContactActionInput> Actions { get; init; } = [];
}

/// <summary>
/// What a contact needs before it is submitted that the agency decides (D7), read by the caller from its settings and
/// picklists: the kinds whose legal basis is asked for, and the actions that need a basis of their own.
/// </summary>
/// <param name="BasisRequiredKinds"><see cref="FieldContactSettings.BasisRequiredKinds"/>; a detention and a stop always are.</param>
/// <param name="ActionsNeedingBasis">The items of the agency's action list that are a frisk or a search (<see cref="FieldContactActions"/>).</param>
/// <param name="DeletedLinks">
/// The citations and arrests the contact is linked to that were deleted: such a citation states no basis for it any more, and
/// neither has to agree with a stop's result (A8).
/// </param>
public sealed record FieldContactSubmitRules(
    IReadOnlyCollection<FieldContactKind> BasisRequiredKinds, IReadOnlySet<Guid> ActionsNeedingBasis, IReadOnlySet<Guid>? DeletedLinks = null)
{
    /// <summary>The state's stop data, which a motor vehicle stop then answers in full; null where the state asks none (A3).</summary>
    public StopDataCodes? StopCodes { get; init; }

    /// <summary>The items of <see cref="ActionsNeedingBasis"/> that are a search and not a frisk, which the stop data asks about too.</summary>
    public IReadOnlySet<Guid> SearchActions { get; init; } = new HashSet<Guid>();

    /// <summary>The arrests the contact is linked to that have charges, which are the offense charged that a stop's data asks for.</summary>
    public IReadOnlySet<Guid> ChargedArrests { get; init; } = new HashSet<Guid>();
}

/// <summary>
/// A field contact (roadmap 1.17, <c>Documents/specs/1.17-field-interviews.md</c>): an observation, a consensual encounter,
/// a detention or a motor vehicle stop, kept apart from incident reports so that its audience, its retention and its counts
/// can differ (D1). An agency record that belongs to a unit.
/// </summary>
/// <remarks>
/// Nothing on it, and nothing derived from it, says that a person belongs to a group, is an associate of another or is a
/// "known offender" (D9). Its events carry ids, the kind and typed reasons only, never a name, a description, the narrative
/// or a legal basis (D20a). A draft may be incomplete; what a submitted contact needs is checked when it is submitted.
/// </remarks>
public sealed partial class FieldContact : LockableAggregateRoot<FieldContact>, IMultiTenant, IUnitOwned
{
    /// <summary>What the record is called where a record's type is stored: events, links, restrictions.</summary>
    public const string RecordType = nameof(FieldContact);

    public const int LocationDetailMaxLength = 200;
    public const int LegalBasisMaxLength = 2000;
    public const int NarrativeMaxLength = 4000;
    public const int DescriptionMaxLength = 2000;
    public const int ReasonMaxLength = 500;
    public const int MaxPersons = 50;
    public const int MaxVehicles = 20;
    public const int MaxActions = 20;
    public const int MaxLinks = 50;

    /// <summary>The refusal of a submit, or of a change to a submitted contact, that leaves something unanswered (D7).</summary>
    public const string IncompleteCode = "field-contact.incomplete";

    /// <summary>The refusal of a step the contact's status does not allow (submitting twice, reviewing a draft).</summary>
    public const string StatusCode = "field-contact.status";

    /// <summary>The refusal of a link, or of a stop's result, that contradicts the other (A8).</summary>
    public const string StopResultCode = "field-contact.stop-result";

    /// <summary>The refusal of a change that has to say why (D8, D10).</summary>
    public const string ReasonRequiredCode = "field-contact.reason-required";

    /// <summary>How far ahead of the server's clock a time may be, for a device whose clock is a little fast.</summary>
    public static readonly TimeSpan AllowedClockSkew = TimeSpan.FromMinutes(5);

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The unit the contact belongs to: its author's primary unit on the day it was created (roadmap 1.3).</summary>
    public Guid? OwningUnitId { get; private set; }

    /// <summary>The number the contact is known by; DB-generated, seed 70000.</summary>
    public long RecordNumber { get; private set; }

    public FieldContactKind Kind { get; private set; }

    /// <summary>Whether the contact is a draft or submitted (D10); not the record status the base class keeps.</summary>
    public FieldContactStatus ContactStatus { get; private set; }

    public Guid? ReasonId { get; private set; }

    /// <summary>When the contact was made, with its offset and the zone it was entered in (#134), as a citation's issue time.</summary>
    public DateTime ContactedAtUtc { get; private set; }
    public short ContactedAtOffsetMinutes { get; private set; }
    public string TimeZoneId { get; private set; } = string.Empty;
    public DateTime? EndedAtUtc { get; private set; }

    /// <summary>
    /// Where it was made (D6). Every contact is made with one; the column is nullable because a disposal takes the place away
    /// and keeps the row (D20).
    /// </summary>
    public Guid? LocationId { get; private set; }
    public string? LocationDetail { get; private set; }

    /// <summary>What justified the detention or stop, in the officer's words (D7).</summary>
    public string? LegalBasis { get; private set; }
    public string? Narrative { get; private set; }

    public DateTime? SubmittedAtUtc { get; private set; }
    public Guid? SubmittedByUserId { get; private set; }

    /// <summary>When a reviewer marked it reviewed, and who (D11); null while it waits or needs no review.</summary>
    public DateTime? ReviewedAtUtc { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }

    /// <summary>Why a reviewer sent it back to its author as a draft (D11).</summary>
    public string? ReturnReason { get; private set; }

    public Guid? DeletedBy { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }
    public string? DeleteReason { get; private set; }

    /// <summary>
    /// The stop data of a motor vehicle stop in a state that asks for it (A2), incomplete at most while the contact is a draft;
    /// null until some is recorded, and on every other kind.
    /// </summary>
    public FieldContactStopData? StopData { get; private set; }

    /// <summary>A stop whose stop data has a search, force or an arrest (A7 c); none is where the state asks for no stop data.</summary>
    public bool IsNotableStop => Kind == FieldContactKind.MotorVehicleStop && StopData?.IsNotable() == true;

    private readonly List<FieldContactPerson> _persons = [];
    public IReadOnlyList<FieldContactPerson> Persons => _persons.AsReadOnly();

    private readonly List<FieldContactVehicle> _vehicles = [];
    public IReadOnlyList<FieldContactVehicle> Vehicles => _vehicles.AsReadOnly();

    private readonly List<FieldContactActionTaken> _actions = [];
    public IReadOnlyList<FieldContactActionTaken> Actions => _actions.AsReadOnly();

    private readonly List<FieldContactLink> _links = [];

    /// <summary>The incidents, arrests and citations the contact is tied to (D8).</summary>
    public IReadOnlyList<FieldContactLink> Links => _links.AsReadOnly();

    private static readonly DefaultAuthorizationPolicy<FieldContact> _authorizationPolicy = new();
    protected override IAuthorizationPolicy<FieldContact> AuthorizationPolicy => _authorizationPolicy;

    private static readonly TimeoutLockExpirationStrategy<FieldContact> _lockExpirationStrategy = new();
    protected override ILockExpirationStrategy<FieldContact> LockExpirationStrategy => _lockExpirationStrategy;

    private static readonly SystemClock _clock = new();
    protected override IClock Clock => _clock;

    private FieldContact() { } // EF Core materialization: must not raise events.

    internal FieldContact(Guid jurisdictionId, Guid agencyId, FieldContactDetails details, Guid createdByUserId)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("Agency is required.", nameof(agencyId));
        if (createdByUserId == Guid.Empty)
            throw new ArgumentException("The user recording the contact is required.", nameof(createdByUserId));

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        ContactStatus = FieldContactStatus.Draft;

        ApplyFacts(details, _clock.UtcNow);
        ApplyLines(details);

        AddDomainEvent(new FieldContactCreatedDomainEvent(Id, AgencyId, Kind, ReasonId, createdByUserId));
    }

    void IUnitOwned.StampOwningUnit(Guid unitId) => OwningUnitId ??= unitId;

    /// <summary>
    /// Changes what the contact says (D10), under the caller's lock. A submitted contact has to stay complete, so its change
    /// meets the rules a submit does. A line the details keep (<see cref="FieldContactPersonInput.LineId"/>) keeps its id.
    /// </summary>
    /// <param name="reason">Why, where the caller has to say (a change after the review); kept on the audit row.</param>
    /// <returns>
    /// The parts that changed (<see cref="FactNames"/>, <see cref="PeoplePart"/>, "Vehicles", "Actions", and
    /// <see cref="FieldContactStopData.Part"/> when a stop becomes another kind, which has no stop data). None when nothing did:
    /// the contact keeps its version and nothing is recorded.
    /// </returns>
    public IReadOnlyList<string> Update(FieldContactDetails details, FieldContactSubmitRules rules, string? reason, IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(rules);
        EnsureChangeable(context);
        var why = Clean(reason, ReasonMaxLength, "The reason");

        // Its stop data is recorded beside this save, so a submitted contact would be left without any.
        if (ContactStatus == FieldContactStatus.Submitted && rules.StopCodes is not null
            && Kind != FieldContactKind.MotorVehicleStop && details.Kind == FieldContactKind.MotorVehicleStop)
            throw new DomainException(StatusCode, "A stop needs its stop data before it is submitted. Return the contact first, then make it a stop.");

        var facts = Facts();
        var (people, vehicles, actions, stopData) = (PeopleState(), VehiclesState(), ActionsState(), StopData);
        ApplyFacts(details, _clock.UtcNow);
        ApplyLines(details);
        if (Kind != FieldContactKind.MotorVehicleStop)
            StopData = null;
        if (ContactStatus == FieldContactStatus.Submitted)
            EnsureComplete(rules);

        var changed = FactNames.Where((_, i) => !Equals(facts[i], Facts()[i])).ToList();
        if (!people.SequenceEqual(PeopleState()))
            changed.Add(PeoplePart);
        if (!vehicles.SequenceEqual(VehiclesState()))
            changed.Add("Vehicles");
        if (!actions.SequenceEqual(ActionsState()))
            changed.Add("Actions");
        if (stopData != StopData)
            changed.Add(FieldContactStopData.Part);
        if (changed.Count == 0)
            return changed;

        MarkContentChanged();
        AddDomainEvent(new FieldContactChangedDomainEvent(Id, changed, why, context.UserId));
        return changed;
    }

    /// <summary>
    /// Records or changes the stop's data (A2), under the caller's lock: the whole of it, so an answer left out is taken back. A
    /// draft may leave questions unanswered; a submitted stop stays complete. A result that contradicts a linked citation or
    /// arrest is refused (A8).
    /// </summary>
    /// <param name="reason">Why, where the caller has to say (a change after the review), as <see cref="Update"/>'s.</param>
    /// <returns>False when the answers are the ones already recorded.</returns>
    public bool RecordStopData(FieldContactStopData stopData, FieldContactSubmitRules rules, string? reason, IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(stopData);
        ArgumentNullException.ThrowIfNull(rules);
        EnsureChangeable(context);
        var why = Clean(reason, ReasonMaxLength, "The reason");
        if (Kind != FieldContactKind.MotorVehicleStop)
            throw Invalid("Only a motor vehicle stop has stop data.");
        var answers = stopData.Checked(rules.StopCodes ?? throw Invalid("Your agency's state does not ask for stop data."));
        foreach (var link in LiveLinks(rules))
            EnsureResultAgrees(answers, link.RecordType);

        var changed = answers.ChangedFrom(StopData);
        if (changed.Count == 0 && StopData is not null)
            return false;
        StopData = answers;
        if (ContactStatus == FieldContactStatus.Submitted)
            EnsureComplete(rules);

        MarkContentChanged();
        AddDomainEvent(new FieldContactChangedDomainEvent(Id, changed.Count > 0 ? changed : [FieldContactStopData.Part], why, context.UserId));
        return true;
    }

    /// <summary>The ties to records that are not deleted: deleting one later changes nothing on the stop (A8).</summary>
    private IEnumerable<FieldContactLink> LiveLinks(FieldContactSubmitRules rules) => _links.Where(l => rules.DeletedLinks?.Contains(l.RecordId) != true);

    /// <summary>
    /// A stop linked to a citation ended in one, and a stop linked to an arrest ended in one (A8). No answer yet contradicts
    /// nothing, and a result that names a citation or an arrest needs no link: the record may not be written yet.
    /// </summary>
    private static void EnsureResultAgrees(FieldContactStopData? answers, string linkedType)
    {
        if (StopDataCodes.FindResult(answers?.Result) is not { } result)
            return;
        if (linkedType == InvolvementOwnerTypes.Citation && !result.IncludesCitation)
            throw new DomainException(StopResultCode, Contradiction(result, "a citation"));
        if (linkedType == InvolvementOwnerTypes.Arrest && !result.IncludesArrest)
            throw new DomainException(StopResultCode, Contradiction(result, "an arrest"));
    }

    private static string Contradiction(StopResult result, string record) =>
        $"The result of the stop is \"{result.Label}\". A stop linked to {record} has a result that includes {record}: check the result, and the records linked to the stop.";

    /// <summary>
    /// Records that the save changed the contact's officers of record (A6), whose rows are kept beside it: a new content
    /// version, and an audit row with the reporting officer's account and no officer's name (D20a).
    /// </summary>
    /// <param name="reason">Why, where the caller has to say (a change after the review), as <see cref="Update"/>'s.</param>
    public void NoteOfficersChanged(Guid? reportingOfficerUserId, Guid? previousReportingOfficerUserId, string? reason, IModificationContext context)
    {
        EnsureChangeable(context);
        var why = Clean(reason, ReasonMaxLength, "The reason");
        MarkContentChanged();
        AddDomainEvent(new FieldContactOfficersChangedDomainEvent(
            Id, reportingOfficerUserId, previousReportingOfficerUserId, why, context.UserId));
    }

    /// <summary>Submits a draft (D10, D11): complete under every rule for its kind. There is no approval to wait for.</summary>
    public void Submit(FieldContactSubmitRules rules, IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(rules);
        EnsureChangeable(context);
        if (ContactStatus != FieldContactStatus.Draft)
            throw new DomainException(StatusCode, "This contact is already submitted.");
        if (rules.StopCodes is not null)
        {
            // Asked again: a record that was deleted when the result was changed may have been restored since.
            foreach (var link in LiveLinks(rules))
                EnsureResultAgrees(StopData, link.RecordType);
        }
        EnsureComplete(rules);

        ContactStatus = FieldContactStatus.Submitted;
        SubmittedAtUtc = _clock.UtcNow;
        SubmittedByUserId = context.UserId;
        ReturnReason = null;
        AddDomainEvent(new FieldContactSubmittedDomainEvent(Id, Kind, context.UserId));
    }

    /// <summary>Marks a submitted contact reviewed (D11). From then on only a reviewer changes it, with a reason (D10).</summary>
    public void MarkReviewed(IModificationContext context)
    {
        EnsureChangeable(context);
        if (ContactStatus != FieldContactStatus.Submitted)
            throw new DomainException(StatusCode, "Only a submitted contact is reviewed.");
        if (ReviewedAtUtc is not null)
            throw new DomainException(StatusCode, "This contact is already reviewed.");

        ReviewedAtUtc = _clock.UtcNow;
        ReviewedByUserId = context.UserId;
        AddDomainEvent(new FieldContactReviewedDomainEvent(Id, context.UserId));
    }

    /// <summary>
    /// Returns a submitted contact to its author as a draft, with a reason (D11). One already reviewed may be returned too,
    /// and is reviewed again after it is submitted again.
    /// </summary>
    public void Return(string reason, IModificationContext context)
    {
        var text = Clean(reason, ReasonMaxLength, "The reason")
            ?? throw new DomainException(ReasonRequiredCode, "Say why the contact is returned.");
        EnsureChangeable(context);
        if (ContactStatus != FieldContactStatus.Submitted)
            throw new DomainException(StatusCode, "Only a submitted contact is returned.");

        var submittedBy = SubmittedByUserId;
        ContactStatus = FieldContactStatus.Draft;
        SubmittedAtUtc = null;
        SubmittedByUserId = null;
        ReviewedAtUtc = null;
        ReviewedByUserId = null;
        ReturnReason = text;
        AddDomainEvent(new FieldContactReturnedDomainEvent(Id, text, context.UserId, submittedBy));
    }

    /// <summary>
    /// Ties the contact to an incident, arrest or citation (D8), under the caller's lock. The other record is not changed. A
    /// citation or an arrest that contradicts the stop's result is refused (A8).
    /// </summary>
    /// <param name="recordType">One of <see cref="FieldContactLink.RecordTypes"/>.</param>
    /// <param name="reason">Why, where the caller has to say (a link after the review); kept on the audit row.</param>
    /// <param name="stopDataAsked">
    /// Whether the agency's state asks for stop data. False for one that asks none: a result kept from when it did is neither shown
    /// nor changed there, so it refuses no link.
    /// </param>
    /// <returns>False when the contact is already tied to that record.</returns>
    public bool AddLink(string recordType, Guid recordId, string? reason, IModificationContext context, bool stopDataAsked = true)
    {
        if (!FieldContactLink.RecordTypes.Contains(recordType))
            throw Invalid("A contact is linked to an incident, an arrest or a citation.");
        if (recordId == Guid.Empty)
            throw Invalid("Choose the record to link.");
        EnsureChangeable(context);
        var why = Clean(reason, ReasonMaxLength, "The reason");
        if (_links.Any(l => l.RecordType == recordType && l.RecordId == recordId))
            return false;
        if (_links.Count >= MaxLinks)
            throw Invalid($"A contact is linked to at most {MaxLinks} records.");
        if (stopDataAsked)
            EnsureResultAgrees(StopData, recordType);

        _links.Add(new FieldContactLink(Id, recordType, recordId, _clock.UtcNow, context.UserId));
        MarkContentChanged();
        AddDomainEvent(new FieldContactLinkedDomainEvent(Id, recordType, recordId, why, context.UserId));
        return true;
    }

    /// <summary>
    /// Takes a tie away (D8), under the caller's lock. Refused when a submitted contact is complete only with it: a stop whose
    /// linked citation is its legal basis (A7 b). What was missing before, the basis of a stop whose citation was deleted
    /// since, stops nothing.
    /// </summary>
    /// <returns>False when the contact is not tied to that record.</returns>
    public bool RemoveLink(string recordType, Guid recordId, FieldContactSubmitRules rules, string? reason, IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(rules);
        EnsureChangeable(context);
        var why = Clean(reason, ReasonMaxLength, "The reason");
        if (_links.FirstOrDefault(l => l.RecordType == recordType && l.RecordId == recordId) is not { } link)
            return false;

        var missingWithIt = MissingForSubmit(rules);
        _links.Remove(link);
        if (ContactStatus == FieldContactStatus.Submitted)
            EnsureNothingMissing(MissingForSubmit(rules).Except(missingWithIt).ToList());
        MarkContentChanged();
        AddDomainEvent(new FieldContactUnlinkedDomainEvent(Id, recordType, recordId, why, context.UserId));
        return true;
    }

    /// <summary>
    /// Points the person on the contact who is <paramref name="fromNameId"/> at <paramref name="toNameId"/> (D23): a name merge,
    /// its undoing, or a reviewer's correction. The copy kept with the person is not changed. Like every such move it needs no
    /// lock but is refused while another user has the contact open, naming neither.
    /// </summary>
    /// <param name="reason">The reviewer's reason for a relink; a merge's is on the merge.</param>
    /// <returns>The moved line's id, or null when the contact already names the other person, whose line would be there twice.</returns>
    public Guid? MovePerson(Guid fromNameId, Guid toNameId, Guid? mergeId, string? reason, Guid userId, TimeSpan lockTimeout)
    {
        var person = _persons.FirstOrDefault(p => p.NameId == fromNameId)
            ?? throw new InvalidOperationException("The contact does not name that person.");
        if (toNameId == Guid.Empty || toNameId == fromNameId)
            throw new DomainException("name.link.target", "Choose the name to move the link to.");
        EnsureNotLockedByAnother(userId, lockTimeout, "A record linked to one of these names");
        if (_persons.Any(p => p.NameId == toNameId))
            return null;

        person.MoveTo(toNameId);
        MarkContentChanged();
        AddDomainEvent(new FieldContactPersonMovedDomainEvent(Id, mergeId, reason, userId));
        return person.Id;
    }

    /// <summary>Whether a person on the contact is linked to <paramref name="nameId"/>.</summary>
    public bool Names(Guid nameId) => _persons.Any(p => p.NameId == nameId);

    /// <summary>Whether <paramref name="userId"/> recorded the contact (D10).</summary>
    public bool IsAuthor(Guid userId) => userId != Guid.Empty && CreatedBy == userId;

    /// <summary>
    /// Everything still missing before the contact may be submitted (D7), each as one sentence; empty when it is complete. A
    /// stop in a state that asks for stop data answers all of it, and its reason is one of those answers, so the contact's own
    /// is not asked (A7 a); in any other state a stop is asked its reason as every kind is.
    /// </summary>
    public IReadOnlyList<string> MissingForSubmit(FieldContactSubmitRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var isStop = Kind == FieldContactKind.MotorVehicleStop;
        var stopCodes = isStop ? rules.StopCodes : null;
        var missing = new List<string>();
        if (ReasonId is null && stopCodes is null)
            missing.Add("Give the reason for the contact.");
        // A linked citation states the violation a stop was made for; an arrest says what was found, not why (A7 b).
        var citationIsBasis = isStop && LiveLinks(rules).Any(l => l.RecordType == InvolvementOwnerTypes.Citation);
        if (LegalBasis is null && !citationIsBasis
            && (Kind is FieldContactKind.Detention or FieldContactKind.MotorVehicleStop || rules.BasisRequiredKinds.Contains(Kind)))
            missing.Add(isStop
                ? "Give the legal basis for the stop, or link the citation it led to."
                : "Give the legal basis for the contact.");
        if (isStop
            && !_persons.Any(p => p.Role == FieldContactPersonRole.Driver && p.InVehicleLineId is { } line && _vehicles.Any(v => v.Id == line)))
            missing.Add("A stop needs the vehicle and its driver.");

        // The stop data's reason for a search says enough unless it is probable cause, so such a search action needs no text (A7 b).
        var searchIsExplained = stopCodes?.SearchReason(StopData?.SearchReason) is { NeedsTypedBasis: false };
        if (_actions.Any(a => a.Basis is null && rules.ActionsNeedingBasis.Contains(a.ActionId)
                              && !(searchIsExplained && rules.SearchActions.Contains(a.ActionId))))
            missing.Add(searchIsExplained ? "Give the basis for each frisk." : "Give the basis for each frisk and search.");
        if (stopCodes is not null)
            missing.AddRange(MissingStopData(stopCodes, rules));
        return missing;
    }

    private IEnumerable<string> MissingStopData(StopDataCodes codes, FieldContactSubmitRules rules)
    {
        if (StopData is not { } answers)
            return ["Record the stop data."];
        // Asked of the ties as they are now: taking away the arrest whose charges answered it leaves it unanswered.
        var charged = LiveLinks(rules).Any(l => l.RecordType == InvolvementOwnerTypes.Arrest && rules.ChargedArrests.Contains(l.RecordId));
        var missing = answers.Missing(codes, charged).ToList();
        var searches = _actions.Where(a => rules.SearchActions.Contains(a.ActionId)).ToList();
        if (answers.Searched == false && searches.Count > 0)
            missing.Add("The actions list a search and the stop data says none was made. Correct one of them.");
        // In the officer's own words whatever else is linked: a citation says why the vehicle was stopped, not this (A7 b).
        if (LegalBasis is null && codes.SearchReason(answers.SearchReason)?.NeedsTypedBasis == true && searches.All(a => a.Basis is null))
            missing.Add("Say in the legal basis what gave probable cause for the search.");
        if (LegalBasis is null && answers.ForceUsed == true)
            missing.Add("Say in the legal basis why force was used.");
        return missing;
    }

    private void EnsureComplete(FieldContactSubmitRules rules) => EnsureNothingMissing(MissingForSubmit(rules));

    private static void EnsureNothingMissing(IReadOnlyList<string> missing)
    {
        if (missing.Count > 0)
            throw new DomainException(IncompleteCode, string.Join(" ", missing));
    }

    /// <summary>A change of what the contact says: not deleted, and the caller holds its lock.</summary>
    private void EnsureChangeable(IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (IsDeleted)
            throw new DomainException("record.deleted", "A deleted field contact cannot be changed.");
        EnsureUserOwnsLock(context.UserId);
    }

    /// <summary>The parts of the contact a change names in its event, in the order <see cref="Facts"/> gives them.</summary>
    private static readonly string[] FactNames = ["Kind", "Reason", TimePart, "Place", "LegalBasis", "Narrative"];

    /// <summary>The changed parts the juvenile rule reads (D15): when the contact was made, and who is on it.</summary>
    public const string TimePart = "Time";
    public const string PeoplePart = "People";

    private object?[] Facts() =>
    [
        Kind, ReasonId, (ContactedAtUtc, ContactedAtOffsetMinutes, TimeZoneId, EndedAtUtc), (LocationId, LocationDetail), LegalBasis, Narrative,
    ];

    private List<object?> PeopleState() => _persons.OrderBy(p => p.Sequence)
        .Select(p => (object?)(p.Id, p.Role, p.NameId, p.Snapshot, p.EstimatedAgeLow, p.EstimatedAgeHigh, p.DescriptionAtTime, p.InVehicleLineId))
        .ToList();

    private List<object?> VehiclesState() => _vehicles.OrderBy(v => v.Sequence)
        .Select(v => (object?)(v.Id, v.VehicleId, v.Snapshot, v.PlateNumber, v.PlateStateCode, v.Description))
        .ToList();

    private List<object?> ActionsState() => _actions.OrderBy(a => a.Sequence).Select(a => (object?)(a.ActionId, a.Basis)).ToList();

    /// <summary>
    /// Moves the contact to another of the agency's units (roadmap 1.3). It changes nothing the contact says, so it needs no
    /// lock, but it is refused while another user has the contact open, so their save cannot race it.
    /// </summary>
    public void ChangeOwningUnit(Guid unitId, string unitName, IModificationContext context, TimeSpan lockTimeout, string? previousUnitName = null)
    {
        if (OwningUnitId == unitId)
            return;
        if (IsDeleted)
            throw new DomainException("record.deleted", "A deleted field contact cannot be changed.");
        EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Field contact {RecordNumber}");

        var previous = OwningUnitId;
        OwningUnitId = unitId;
        AddDomainEvent(new RecordOwningUnitChangedDomainEvent(
            Id, JurisdictionId, AgencyId, RecordType, RecordNumber, previous, unitId, unitName, previousUnitName));
    }

    /// <summary>Deletes a contact entered in error, with a reason (D10). A lock the deleter held goes with it.</summary>
    public void SoftDelete(Guid userId, string reason)
    {
        var text = Clean(reason, ReasonMaxLength, "The reason")
            ?? throw Invalid("A reason is required to delete a field contact.");
        if (IsDeleted)
            return;

        base.SoftDelete(userId);
        DeletedBy = userId;
        DeletedAtUtc = _clock.UtcNow;
        DeleteReason = text;
        AddDomainEvent(new FieldContactSoftDeletedDomainEvent(Id, text, userId));
    }

    public override void SoftDelete(Guid userId) =>
        throw new InvalidOperationException("A field contact is deleted with a reason.");

    /// <summary>Restores a deleted contact. Restoring one that is not deleted changes nothing and raises nothing.</summary>
    public override void Restore(Guid userId)
    {
        if (!IsDeleted)
            return;

        base.Restore(userId);
        DeletedBy = null;
        DeletedAtUtc = null;
        DeleteReason = null;
        AddDomainEvent(new FieldContactRestoredDomainEvent(Id, userId));
    }

    private void ApplyFacts(FieldContactDetails d, DateTime nowUtc)
    {
        if (!Enum.IsDefined(d.Kind))
            throw Invalid("Choose the kind of contact.");
        if (d.ReasonId == Guid.Empty)
            throw Invalid("The reason is not one of the agency's choices.");
        if (d.ReasonId is null && d.Kind != FieldContactKind.MotorVehicleStop)
            throw Invalid("The reason for the contact is required.");

        if (string.IsNullOrEmpty(d.ContactedAt.TimeZoneId))
            throw Invalid("The date and time of the contact are required.");
        var latest = nowUtc + AllowedClockSkew;
        if (d.ContactedAt.Utc > latest)
            throw Invalid("The contact cannot be in the future.");
        DateTime? ended = d.EndedAtUtc is { } end ? AsUtc(end) : null;
        if (ended < d.ContactedAt.Utc)
            throw Invalid("The contact cannot end before it began.");
        if (ended > latest)
            throw Invalid("The end of the contact cannot be in the future.");

        if (d.LocationId == Guid.Empty)
            throw Invalid("The place of the contact is required.");

        Kind = d.Kind;
        ReasonId = d.ReasonId;
        ContactedAtUtc = d.ContactedAt.Utc;
        ContactedAtOffsetMinutes = d.ContactedAt.OffsetMinutes;
        TimeZoneId = d.ContactedAt.TimeZoneId;
        EndedAtUtc = ended;
        LocationId = d.LocationId;
        LocationDetail = Clean(d.LocationDetail, LocationDetailMaxLength, "Where exactly");
        LegalBasis = Clean(d.LegalBasis, LegalBasisMaxLength, "The legal basis");
        Narrative = Clean(d.Narrative, NarrativeMaxLength, "The narrative");
    }

    private void ApplyLines(FieldContactDetails d)
    {
        ArgumentNullException.ThrowIfNull(d.Persons);
        ArgumentNullException.ThrowIfNull(d.Vehicles);
        ArgumentNullException.ThrowIfNull(d.Actions);
        if (d.Persons.Count == 0 && d.Vehicles.Count == 0)
            throw Invalid("A contact needs at least one person or vehicle.");
        if (d.Persons.Count > MaxPersons)
            throw Invalid($"A contact has at most {MaxPersons} people.");
        if (d.Vehicles.Count > MaxVehicles)
            throw Invalid($"A contact has at most {MaxVehicles} vehicles.");
        if (d.Actions.Count > MaxActions)
            throw Invalid($"A contact has at most {MaxActions} actions.");
        if (HasDuplicate(d.Persons.Select(p => p.NameId)))
            throw Invalid("The same person is on the contact twice.");
        if (HasDuplicate(d.Vehicles.Select(v => v.VehicleId)))
            throw Invalid("The same vehicle is on the contact twice.");
        if (HasDuplicate(d.Actions.Select(a => (Guid?)a.ActionId)))
            throw Invalid("Each action may be given once.");

        if (HasDuplicate(d.Persons.Select(p => p.LineId)) || HasDuplicate(d.Vehicles.Select(v => v.LineId)))
            throw Invalid("A line of the contact is given twice.");

        // A line that is kept is changed in place: its id stays (D23), and a line nobody named is no longer on the contact.
        var vehicles = d.Vehicles.Select((v, i) => Line(_vehicles, v.LineId, x => x.Id) is { } kept
            ? kept.Set(i + 1, v)
            : new FieldContactVehicle(Id, i + 1, v)).ToList();
        var persons = d.Persons.Select((p, i) => Line(_persons, p.LineId, x => x.Id) is { } kept
            ? kept.Set(i + 1, p, VehicleOf(p, vehicles))
            : new FieldContactPerson(Id, i + 1, p, VehicleOf(p, vehicles))).ToList();
        var actions = d.Actions.Select((a, i) => _actions.FirstOrDefault(x => x.ActionId == a.ActionId) is { } kept
            ? kept.Set(i + 1, a)
            : new FieldContactActionTaken(Id, i + 1, a)).ToList();

        Replace(_vehicles, vehicles);
        Replace(_persons, persons);
        Replace(_actions, actions);
    }

    private static T? Line<T>(List<T> lines, Guid? id, Func<T, Guid> idOf) where T : class =>
        id is not { } lineId ? null
            : lines.FirstOrDefault(l => idOf(l) == lineId) ?? throw Invalid("A line to keep is not on the contact. Reload it and try again.");

    private static void Replace<T>(List<T> current, List<T> desired) where T : class
    {
        current.RemoveAll(line => !desired.Contains(line));
        current.AddRange(desired.Where(line => !current.Contains(line)).ToList());
    }

    private static Guid? VehicleOf(FieldContactPersonInput person, List<FieldContactVehicle> vehicles) =>
        person.VehicleNumber switch
        {
            null => null,
            { } n when n >= 1 && n <= vehicles.Count => vehicles[n - 1].Id,
            _ => throw Invalid("A person is said to be in a vehicle that is not on the contact."),
        };

    private static bool HasDuplicate(IEnumerable<Guid?> ids)
    {
        var seen = new HashSet<Guid>();
        return ids.Any(id => id is { } value && !seen.Add(value));
    }

    /// <summary>A value with no kind is a UTC instant by the property's name (<c>DateTimeKindConvention</c>).</summary>
    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    internal static string? Clean(string? value, int maxLength, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw Invalid($"{what} is at most {maxLength} characters.");
        return trimmed;
    }

    /// <summary>The refusal of a contact that breaks a rule, the caller's own checks (a picklist value, a record) included.</summary>
    public static DomainException Invalid(string message) => new("field-contact.invalid", message);
}

/// <summary>
/// A person on a contact (D4), in the order entered: the name record when identified, the copy of it taken when the person
/// was put on the contact, and how they looked at the time. Someone unidentified has a description and no copy, and
/// nothing says why: a person not under arrest need not identify themselves.
/// </summary>
public sealed class FieldContactPerson
{
    public Guid Id { get; private set; }
    public Guid FieldContactId { get; private set; }
    public int Sequence { get; private set; }
    public FieldContactPersonRole Role { get; private set; }

    public Guid? NameId { get; private set; }

    /// <summary>
    /// The person as the name record, or the citation or arrest the contact was recorded from, described them then; null for
    /// someone unidentified.
    /// </summary>
    public ReportPersonSnapshot? Snapshot { get; private set; }

    /// <summary>The estimated age (<see cref="EstimatedAge"/>), when the date of birth is not known.</summary>
    public int? EstimatedAgeLow { get; private set; }
    public int? EstimatedAgeHigh { get; private set; }

    /// <summary>Description and clothing as seen at the time. Free text, so never put in an event.</summary>
    public string? DescriptionAtTime { get; private set; }

    /// <summary>The contact's vehicle (<see cref="FieldContactVehicle.Id"/>) the person was in, when they were in one.</summary>
    public Guid? InVehicleLineId { get; private set; }

    private FieldContactPerson() { } // EF

    internal FieldContactPerson(Guid fieldContactId, int sequence, FieldContactPersonInput input, Guid? inVehicleLineId)
    {
        Id = Guid.NewGuid();
        FieldContactId = fieldContactId;
        Set(sequence, input, inVehicleLineId);
    }

    /// <summary>Points the line at another name record (D23); the copy is what the contact said, so it stays.</summary>
    internal void MoveTo(Guid nameId) => NameId = nameId;

    internal FieldContactPerson Set(int sequence, FieldContactPersonInput input, Guid? inVehicleLineId)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Enum.IsDefined(input.Role))
            throw FieldContact.Invalid("Say what each person was to the contact.");
        if (input.NameId == Guid.Empty)
            throw FieldContact.Invalid("The person's name record is not known.");
        if (input.NameId is not null && input.Snapshot is null)
            throw FieldContact.Invalid("A person with a name record is kept with a copy of it.");
        if (input.Snapshot?.IsBusiness == true)
            throw FieldContact.Invalid("A business cannot be a person on a contact.");
        var description = FieldContact.Clean(input.DescriptionAtTime, FieldContact.DescriptionMaxLength, "The description at the time");
        if (input.Snapshot is null && description is null)
            throw FieldContact.Invalid("Describe a person who is not identified.");
        var (low, high) = EstimatedAge.Check(input.EstimatedAgeLow, input.EstimatedAgeHigh, input.Snapshot);

        Sequence = sequence;
        Role = input.Role;
        NameId = input.NameId;
        Snapshot = input.Snapshot;
        EstimatedAgeLow = low;
        EstimatedAgeHigh = high;
        DescriptionAtTime = description;
        InVehicleLineId = inVehicleLineId;
        return this;
    }
}

/// <summary>
/// A vehicle on a contact (D5), in the order entered: the vehicle record when there is one, the copy of it taken then, and
/// the plate seen.
/// </summary>
public sealed class FieldContactVehicle
{
    public Guid Id { get; private set; }
    public Guid FieldContactId { get; private set; }
    public int Sequence { get; private set; }

    public Guid? VehicleId { get; private set; }

    /// <summary>The vehicle as its record described it then; null for one with no record.</summary>
    public ReportVehicleSnapshot? Snapshot { get; private set; }

    /// <summary>The plate seen, normalised (upper case letters and digits); null when none was.</summary>
    public string? PlateNumber { get; private set; }

    /// <summary>The plate's state (postal code); null with a plate means the state was not known.</summary>
    public string? PlateStateCode { get; private set; }

    public string? Description { get; private set; }

    private FieldContactVehicle() { } // EF

    internal FieldContactVehicle(Guid fieldContactId, int sequence, FieldContactVehicleInput input)
    {
        Id = Guid.NewGuid();
        FieldContactId = fieldContactId;
        Set(sequence, input);
    }

    internal FieldContactVehicle Set(int sequence, FieldContactVehicleInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.VehicleId == Guid.Empty)
            throw FieldContact.Invalid("The vehicle record is not known.");
        if (input.VehicleId is null != input.Snapshot is null)
            throw FieldContact.Invalid("A vehicle with a record is kept with a copy of it, and no other is.");

        var plate = VehicleNumbers.NormalizePlate(input.PlateNumber);
        var state = FieldContact.Clean(input.PlateStateCode, VehiclePlate.CodeMaxLength, "The plate's state")?.ToUpperInvariant();
        if (plate is null)
        {
            if (!string.IsNullOrWhiteSpace(input.PlateNumber))
                throw FieldContact.Invalid("A plate number must have at least one letter or digit.");
            if (state is not null)
                throw FieldContact.Invalid("Give the plate number with the plate's state.");
            plate = input.Snapshot?.PlateNumber;
            state = input.Snapshot?.PlateStateCode;
        }
        if (plate?.Length > VehicleNumbers.PlateMaxLength)
            throw FieldContact.Invalid($"A plate number cannot have more than {VehicleNumbers.PlateMaxLength} letters and digits.");

        var description = FieldContact.Clean(input.Description, FieldContact.DescriptionMaxLength, "The vehicle's description");
        if (input.Snapshot is null && plate is null && description is null)
            throw FieldContact.Invalid("Give a vehicle's plate or describe it.");

        Sequence = sequence;
        VehicleId = input.VehicleId;
        Snapshot = input.Snapshot;
        PlateNumber = plate;
        PlateStateCode = state;
        Description = description;
        return this;
    }
}

/// <summary>An action taken on a contact (D7), in the order entered, with its own basis where a rule or the officer gives one.</summary>
public sealed class FieldContactActionTaken
{
    public Guid Id { get; private set; }
    public Guid FieldContactId { get; private set; }
    public int Sequence { get; private set; }

    /// <summary>An item of the agency's <c>FieldContactAction</c> list.</summary>
    public Guid ActionId { get; private set; }

    /// <summary>What justified this action. Free text, so never put in an event.</summary>
    public string? Basis { get; private set; }

    private FieldContactActionTaken() { } // EF

    internal FieldContactActionTaken(Guid fieldContactId, int sequence, FieldContactActionInput input)
    {
        Id = Guid.NewGuid();
        FieldContactId = fieldContactId;
        Set(sequence, input);
    }

    internal FieldContactActionTaken Set(int sequence, FieldContactActionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.ActionId == Guid.Empty)
            throw FieldContact.Invalid("An action is not one of the agency's choices.");

        Sequence = sequence;
        ActionId = input.ActionId;
        Basis = FieldContact.Clean(input.Basis, FieldContact.LegalBasisMaxLength, "The basis of an action");
        return this;
    }

    /// <summary>A disposal keeps what was done, by its code, and not why (D20).</summary>
    internal void ForgetBasis() => Basis = null;
}

/// <summary>
/// The tie between a contact and an incident, arrest or citation (D8), <see cref="RecordType"/> being one of
/// <see cref="RecordTypes"/>.
/// </summary>
public sealed class FieldContactLink
{
    /// <summary>What a contact can be tied to, as <see cref="InvolvementOwnerTypes"/> spells them.</summary>
    public static readonly IReadOnlyList<string> RecordTypes =
        [InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation];

    public Guid Id { get; private set; }
    public Guid FieldContactId { get; private set; }
    public string RecordType { get; private set; } = string.Empty;
    public Guid RecordId { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }
    public Guid LinkedByUserId { get; private set; }

    private FieldContactLink() { } // EF

    internal FieldContactLink(Guid fieldContactId, string recordType, Guid recordId, DateTime linkedAtUtc, Guid linkedByUserId)
    {
        Id = Guid.NewGuid();
        FieldContactId = fieldContactId;
        RecordType = recordType;
        RecordId = recordId;
        LinkedAtUtc = linkedAtUtc;
        LinkedByUserId = linkedByUserId;
    }
}

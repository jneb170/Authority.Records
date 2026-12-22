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
/// A field contact (roadmap 1.17, <c>Documents/specs/1.17-field-interviews.md</c>): an observation, a consensual encounter,
/// a detention or a motor vehicle stop, kept apart from incident reports so that its audience, its retention and its counts
/// can differ (D1). An agency record that belongs to a unit.
/// </summary>
/// <remarks>
/// Nothing on it, and nothing derived from it, says that a person belongs to a group, is an associate of another or is a
/// "known offender" (D9). Its events carry ids, the kind and typed reasons only, never a name, a description, the narrative
/// or a legal basis (D20a). A draft may be incomplete; what a submitted contact needs is checked when it is submitted.
/// </remarks>
public sealed class FieldContact : LockableAggregateRoot<FieldContact>, IMultiTenant, IUnitOwned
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

        var vehicles = d.Vehicles.Select((v, i) => new FieldContactVehicle(Id, i + 1, v)).ToList();
        var persons = d.Persons.Select((p, i) => new FieldContactPerson(Id, i + 1, p, VehicleOf(p, vehicles))).ToList();
        var actions = d.Actions.Select((a, i) => new FieldContactActionTaken(Id, i + 1, a)).ToList();

        _vehicles.AddRange(vehicles);
        _persons.AddRange(persons);
        _actions.AddRange(actions);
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

    internal static DomainException Invalid(string message) => new("field-contact.invalid", message);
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

        Id = Guid.NewGuid();
        FieldContactId = fieldContactId;
        Sequence = sequence;
        Role = input.Role;
        NameId = input.NameId;
        Snapshot = input.Snapshot;
        EstimatedAgeLow = low;
        EstimatedAgeHigh = high;
        DescriptionAtTime = description;
        InVehicleLineId = inVehicleLineId;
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

        Id = Guid.NewGuid();
        FieldContactId = fieldContactId;
        Sequence = sequence;
        VehicleId = input.VehicleId;
        Snapshot = input.Snapshot;
        PlateNumber = plate;
        PlateStateCode = state;
        Description = description;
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
        ArgumentNullException.ThrowIfNull(input);
        if (input.ActionId == Guid.Empty)
            throw FieldContact.Invalid("An action is not one of the agency's choices.");

        Id = Guid.NewGuid();
        FieldContactId = fieldContactId;
        Sequence = sequence;
        ActionId = input.ActionId;
        Basis = FieldContact.Clean(input.Basis, FieldContact.LegalBasisMaxLength, "The basis of an action");
    }
}

/// <summary>
/// The tie between a contact and an incident, arrest or citation (D8), <see cref="RecordType"/> being one of
/// <see cref="InvolvementOwnerTypes"/>. The link requests of PR 4a write it.
/// </summary>
public sealed class FieldContactLink
{
    public Guid Id { get; private set; }
    public Guid FieldContactId { get; private set; }
    public string RecordType { get; private set; } = string.Empty;
    public Guid RecordId { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }
    public Guid LinkedByUserId { get; private set; }

    private FieldContactLink() { } // EF
}

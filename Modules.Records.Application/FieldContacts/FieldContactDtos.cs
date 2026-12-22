using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// A contact as a form sends it (roadmap 1.17, D2 to D7): the whole of what the contact says, so a part left out is cleared.
/// The people and vehicles are records the user picked after searching for them, or descriptions; none is made here (D4, D5).
/// </summary>
public sealed record FieldContactEntry
{
    public FieldContactKind Kind { get; init; }

    /// <summary>An item of the agency's <c>FieldContactReason</c> list. A stop may be saved without one, and is submitted with one.</summary>
    public Guid? ReasonId { get; init; }

    /// <summary>When it was made: an instant with its offset. The contact keeps it in the agency's time zone.</summary>
    public DateTimeOffset ContactedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>
    /// A place of the location index (D6). In a change, null keeps a place the user may not see (their role does not read the
    /// location index); otherwise the place is required.
    /// </summary>
    public Guid? LocationId { get; init; }

    /// <summary>Where exactly, in a few words.</summary>
    public string? LocationDetail { get; init; }

    public string? LegalBasis { get; init; }
    public string? Narrative { get; init; }

    public IReadOnlyList<FieldContactPersonEntry> Persons { get; init; } = [];
    public IReadOnlyList<FieldContactVehicleEntry> Vehicles { get; init; } = [];
    public IReadOnlyList<FieldContactActionInput> Actions { get; init; } = [];

    /// <summary>
    /// The contact's officers (D3, A6). Null leaves them as they are; on a new contact its author is the reporting officer. A
    /// list replaces them, and naming another reporting officer is a reviewer's.
    /// </summary>
    public IReadOnlyList<OfficerChoice>? Officers { get; init; }

    /// <summary>Without what was typed or who was there, as the two lines' below: a log line that names one says nothing of it.</summary>
    public override string ToString() => $"{nameof(FieldContactEntry)} {{ Kind = {Kind} }}";
}

/// <summary>A person on a contact as a form sends them (D4): a name record, or a description of someone not identified.</summary>
public sealed record FieldContactPersonEntry
{
    /// <summary>
    /// In a change, the contact's line this person already has. A line kept keeps the copy of the person taken when they were
    /// put on the contact. A line whose name record the user may not see is kept with it when <see cref="NameId"/> is null.
    /// </summary>
    public Guid? LineId { get; init; }

    public FieldContactPersonRole Role { get; init; }
    public Guid? NameId { get; init; }
    public int? EstimatedAgeLow { get; init; }
    public int? EstimatedAgeHigh { get; init; }

    /// <summary>Description and clothing as seen at the time; required for someone not identified.</summary>
    public string? DescriptionAtTime { get; init; }

    /// <summary>The position, from 1, of the vehicle they were in among <see cref="FieldContactEntry.Vehicles"/>.</summary>
    public int? VehicleNumber { get; init; }

    public override string ToString() => $"{nameof(FieldContactPersonEntry)} {{ Role = {Role} }}";
}

/// <summary>A vehicle on a contact as a form sends it (D5): a vehicle record, or the plate seen or a description.</summary>
public sealed record FieldContactVehicleEntry
{
    /// <summary>In a change, the contact's line this vehicle already has, as <see cref="FieldContactPersonEntry.LineId"/>.</summary>
    public Guid? LineId { get; init; }

    public Guid? VehicleId { get; init; }
    public string? PlateNumber { get; init; }

    /// <summary>The plate's state (postal code).</summary>
    public string? PlateStateCode { get; init; }
    public string? Description { get; init; }

    public override string ToString() => nameof(FieldContactVehicleEntry);
}

/// <summary>
/// What every change of a contact answers: where the contact stands now, and the version the next change sends back.
/// </summary>
/// <param name="AwaitsReview">Submitted, not reviewed, and of the kinds the agency sends to its reviewers (D11).</param>
/// <param name="Version">The contact's content version (1.25 PR 5).</param>
public sealed record FieldContactSavedDto(
    Guid Id, long RecordNumber, FieldContactStatus Status, bool IsReviewed, bool AwaitsReview, Guid Version);

/// <summary>The contact's edit lock as it stands.</summary>
public sealed record FieldContactLockDto(bool IsLocked, Guid? LockedByUserId);

/// <summary>What a field contact form offers the agency (D24).</summary>
/// <param name="Kinds">The fixed kinds (D2), each with whether the agency asks for its legal basis and reviews it.</param>
/// <param name="PersonRoles">The fixed roles (D4) under the agency's labels.</param>
public sealed record FieldContactOptionsDto(
    IReadOnlyList<FieldContactKindOptionDto> Kinds,
    IReadOnlyList<FieldContactOptionDto> Reasons,
    IReadOnlyList<FieldContactRoleOptionDto> PersonRoles,
    IReadOnlyList<FieldContactActionOptionDto> Actions);

public sealed record FieldContactKindOptionDto(FieldContactKind Value, bool NeedsLegalBasis, bool GoesToReview);

public sealed record FieldContactOptionDto(Guid Id, string Value, string Label);

public sealed record FieldContactRoleOptionDto(FieldContactPersonRole Value, string Label);

/// <param name="NeedsBasis">A frisk or a search: it needs its own basis before the contact is submitted (D7).</param>
public sealed record FieldContactActionOptionDto(Guid Id, string Value, string Label, bool NeedsBasis);

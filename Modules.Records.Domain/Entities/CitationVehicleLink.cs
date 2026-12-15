using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>The states of a <see cref="CitationVehicleLink"/> (roadmap 1.9, D16 and D17).</summary>
public static class CitationVehicleLinkStates
{
    /// <summary>Waiting for the indexer: a user handed the citation back (DELETE on the link).</summary>
    public const string Pending = "Pending";

    /// <summary>Linked to an index vehicle, by the indexer or a user.</summary>
    public const string Linked = "Linked";

    /// <summary>Two or more candidates, a make or year conflict, or the plate current on another vehicle: for a person.</summary>
    public const string Ambiguous = "Ambiguous";

    /// <summary>The citation's vehicle has no plate, so there is nothing to look it up by.</summary>
    public const string NotIndexable = "NotIndexable";

    /// <summary>The indexer could not index it; <see cref="CitationVehicleLink.FailureCode"/> says why. Not retried until the row changes.</summary>
    public const string Failed = "Failed";

    /// <summary>The agency's <c>VehicleIndexFromCitations</c> was <c>Off</c> when the indexer reached it (D17).</summary>
    public const string Off = "Off";

    public static readonly IReadOnlyList<string> All = [Pending, Linked, Ambiguous, NotIndexable, Failed, Off];

    /// <summary>The states a person is asked to resolve: the list of links to make by hand.</summary>
    public static readonly IReadOnlyList<string> ToLink = [Ambiguous, Failed];

    public const int MaxLength = 20;
}

/// <summary>Who made a <see cref="CitationVehicleLink"/> what it is.</summary>
public static class CitationVehicleLinkers
{
    public const string Indexer = "Indexer";
    public const string User = "User";

    public const int MaxLength = 10;
}

/// <summary>Why the indexer left a citation <see cref="CitationVehicleLinkStates.Ambiguous"/> or <see cref="CitationVehicleLinkStates.Failed"/>.</summary>
public static class CitationVehicleLinkReasons
{
    /// <summary>Two or more vehicles carry the plate on the issue date.</summary>
    public const string Candidates = "candidates";

    /// <summary>The one vehicle carrying the plate has a make or model year that contradicts the citation's.</summary>
    public const string Conflict = "conflict";

    /// <summary>No vehicle carried the plate on the issue date, but it is current on one now.</summary>
    public const string PlateCurrentElsewhere = "plate-current-elsewhere";

    /// <summary>The citation gives no plate state, and a vehicle carries the plate in some state.</summary>
    public const string StateUnknown = "state-unknown";

    /// <summary>The plate is not one a vehicle record can hold (too long once normalised).</summary>
    public const string PlateInvalid = "plate-invalid";

    /// <summary>The plate state names no item of the agency's State picklist.</summary>
    public const string PlateStateMissing = "plate-state-missing";

    /// <summary>A vehicle could not be made from the citation's values.</summary>
    public const string VehicleRefused = "vehicle-refused";

    /// <summary>Anything else; the log has the citation id.</summary>
    public const string Error = "error";

    public const int MaxLength = 40;
}

/// <summary>
/// The citation vehicle values a <see cref="CitationVehicleLink"/> was made from. The indexer compares them, in SQL, with the
/// citation's <see cref="CitationVehicle"/> row to find the rows that changed since.
/// </summary>
public sealed record CitationVehicleValues(string? PlateNumber, Guid? PlateStateId, string? Make, int? ModelYear)
{
    public static CitationVehicleValues From(CitationVehicle row) => new(row.PlateNumber, row.PlateStateId, row.Make, row.ModelYear);
}

/// <summary>
/// Which index vehicle an issued citation's vehicle is (roadmap 1.9, D16). One per citation, its agency's own (the agency
/// filter keeps it there), beside the citation rather than in it: the citation, its <see cref="CitationVehicle"/> row,
/// every citation DTO and the print never change because of it. The link is never printed, filed or released. Made by the
/// citation vehicle indexer or by a user; the indexer never touches a user's link.
/// </summary>
public sealed class CitationVehicleLink : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int PlateNumberReadMaxLength = 20;
    public const int MakeReadMaxLength = 50;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid CitationId { get; private set; }

    /// <summary>The index vehicle; null unless <see cref="State"/> is <see cref="CitationVehicleLinkStates.Linked"/>.</summary>
    public Guid? VehicleId { get; private set; }

    public string State { get; private set; } = CitationVehicleLinkStates.Pending;

    /// <summary>A <see cref="CitationVehicleLinkReasons"/> value for an ambiguous or failed link; null otherwise.</summary>
    public string? FailureCode { get; private set; }

    public string LinkedBy { get; private set; } = CitationVehicleLinkers.Indexer;

    /// <summary>The user who linked it; null when the indexer did.</summary>
    public Guid? LinkedByUserId { get; private set; }

    public DateTime LinkedAtUtc { get; private set; }

    // The citation's values when the link was last made. Never in an event, a log or the audit criteria (D21).
    public string? PlateNumberRead { get; private set; }
    public Guid? PlateStateIdRead { get; private set; }
    public string? MakeRead { get; private set; }
    public int? ModelYearRead { get; private set; }

    public bool IsUsers => LinkedBy == CitationVehicleLinkers.User;

    private CitationVehicleLink() { } // EF Core materialization: must not raise events.

    private CitationVehicleLink(Guid jurisdictionId, Guid agencyId, Guid citationId)
    {
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("Agency is required.", nameof(agencyId));
        if (citationId == Guid.Empty)
            throw new ArgumentException("Citation is required.", nameof(citationId));

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        CitationId = citationId;
    }

    /// <summary>The indexer's first look at a citation.</summary>
    public static CitationVehicleLink ByIndexer(
        Guid jurisdictionId, Guid agencyId, Guid citationId, CitationVehicleValues read, string state, Guid? vehicleId, string? failureCode)
    {
        var link = new CitationVehicleLink(jurisdictionId, agencyId, citationId);
        link.Index(read, state, vehicleId, failureCode, created: true);
        return link;
    }

    /// <summary>A user links a citation the indexer has not reached.</summary>
    public static CitationVehicleLink ByUser(
        Guid jurisdictionId, Guid agencyId, Guid citationId, CitationVehicleValues read, Guid vehicleId, Guid userId)
    {
        var link = new CitationVehicleLink(jurisdictionId, agencyId, citationId);
        link.Apply(read, CitationVehicleLinkStates.Linked, vehicleId, null, CitationVehicleLinkers.User, userId, created: true);
        return link;
    }

    /// <summary>
    /// The indexer's result for a citation it reached again (the row changed, the link was handed back, or the agency switched
    /// the indexer back on). A user's link is not the indexer's to change.
    /// </summary>
    public void Index(CitationVehicleValues read, string state, Guid? vehicleId, string? failureCode) =>
        Index(read, state, vehicleId, failureCode, created: false);

    private void Index(CitationVehicleValues read, string state, Guid? vehicleId, string? failureCode, bool created)
    {
        if (IsUsers)
            throw new DomainException("citation.vehicle-link.user", "A user linked this citation's vehicle; the indexer leaves it alone.");
        Apply(read, state, vehicleId, failureCode, CitationVehicleLinkers.Indexer, userId: null, created);
    }

    /// <summary>A user links or relinks the citation to a vehicle. From then on the indexer leaves it alone.</summary>
    public void LinkByUser(CitationVehicleValues read, Guid vehicleId, Guid userId) =>
        Apply(read, CitationVehicleLinkStates.Linked, vehicleId, null, CitationVehicleLinkers.User, userId, created: false);

    /// <summary>Gives the citation back to the indexer, which looks at it again on its next pass. A vehicle it made stays.</summary>
    public void HandBack(Guid userId)
    {
        if (State == CitationVehicleLinkStates.Pending)
            return;

        State = CitationVehicleLinkStates.Pending;
        VehicleId = null;
        FailureCode = null;
        LinkedBy = CitationVehicleLinkers.Indexer;
        LinkedByUserId = null;
        LinkedAtUtc = DateTime.UtcNow;
        AddDomainEvent(new CitationVehicleLinkStateChangedDomainEvent(Id, CitationId, State, null, LinkedBy, userId));
    }

    /// <summary>Links are kept as the history of what the citation was linked to; they are never deleted.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("citation.vehicle-link.delete", "A citation's vehicle link is handed back to the indexer, not deleted.");

    private void Apply(
        CitationVehicleValues read, string state, Guid? vehicleId, string? failureCode, string linkedBy, Guid? userId, bool created)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (!CitationVehicleLinkStates.All.Contains(state) || state == CitationVehicleLinkStates.Pending)
            throw new ArgumentException($"'{state}' is not a state a link is made in.", nameof(state));
        if ((state == CitationVehicleLinkStates.Linked) != vehicleId.HasValue || vehicleId == Guid.Empty)
            throw new ArgumentException("A linked citation names its vehicle, and only a linked one does.", nameof(vehicleId));
        var needsReason = state is CitationVehicleLinkStates.Ambiguous or CitationVehicleLinkStates.Failed;
        if (needsReason != !string.IsNullOrWhiteSpace(failureCode))
            throw new ArgumentException("An ambiguous or failed link says why, and only such a link does.", nameof(failureCode));
        if (failureCode?.Length > CitationVehicleLinkReasons.MaxLength)
            throw new ArgumentException("The reason code is too long.", nameof(failureCode));

        var sameOutcome = !created && State == state && VehicleId == vehicleId && FailureCode == failureCode
                          && LinkedBy == linkedBy && LinkedByUserId == userId;

        PlateNumberRead = Truncate(read.PlateNumber, PlateNumberReadMaxLength);
        PlateStateIdRead = read.PlateStateId;
        MakeRead = Truncate(read.Make, MakeReadMaxLength);
        ModelYearRead = read.ModelYear;
        if (sameOutcome)
            return;

        State = state;
        VehicleId = vehicleId;
        FailureCode = failureCode;
        LinkedBy = linkedBy;
        LinkedByUserId = userId;
        LinkedAtUtc = DateTime.UtcNow;

        var who = userId ?? Guid.Empty;
        if (state == CitationVehicleLinkStates.Linked)
            AddDomainEvent(new CitationVehicleLinkedDomainEvent(Id, CitationId, vehicleId!.Value, linkedBy, who));
        else
            AddDomainEvent(new CitationVehicleLinkStateChangedDomainEvent(Id, CitationId, state, failureCode, linkedBy, who));
    }

    // The citation's columns are no longer than these, so nothing is cut in practice; a longer value would only stop matching.
    private static string? Truncate(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}

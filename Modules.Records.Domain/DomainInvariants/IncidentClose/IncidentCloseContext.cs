using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.DomainInvariants.IncidentClose;

/// <summary>An incident about to close and every arrest and citation linked to it.</summary>
/// <param name="Arrests">Every linked arrest, whatever the closer can read: a linked record still blocks the close.</param>
/// <param name="Citations">Every linked citation, whatever the closer can read.</param>
/// <param name="Reader">What the closer can read of them (roadmap 1.3); null when no user is closing (everything).</param>
public sealed record IncidentCloseContext(
    Incident Incident,
    IReadOnlyList<Arrest> Arrests,
    IReadOnlyList<Citation> Citations,
    IncidentCloseReader? Reader = null)
{
    /// <summary>The closer's view, <see cref="IncidentCloseReader.Everything"/> when none is given.</summary>
    public IncidentCloseReader ReadBy => Reader ?? IncidentCloseReader.Everything;
}

/// <summary>
/// Which linked record types the user closing an incident can read (roadmap 1.3: a module the agency switched off, or
/// a read permission the user's roles lack). The checks still count every linked record, because closing finalises
/// the report whoever closes it. While the closer cannot read a linked type, no unfinished linked record is named by its
/// type or a count, the readable type's included (<see cref="WithheldLinkedRecords"/>, once), so the refusal tells them
/// neither that the unreadable records exist nor, by elimination, which type it is about.
/// </summary>
public sealed record IncidentCloseReader(bool CanReadArrests, bool CanReadCitations)
{
    public static readonly IncidentCloseReader Everything = new(true, true);
}

/// <summary>The refusal for linked records the closer cannot read: no type, no count.</summary>
public static class WithheldLinkedRecords
{
    public const string Code = "incident.close.linked_records.unfinished";

    public const string Reason =
        "This incident has linked records that must be finished before it can be closed. Ask someone who can see them.";

    public static DomainInvariantResult Fail() => DomainInvariantResult.Fail(Code, Reason);
}

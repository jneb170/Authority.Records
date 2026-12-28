namespace Modules.Records.Application.Geofile;

/// <summary>
/// <c>AreaWorkQueue</c>: a location whose areas are to be worked out again (roadmap 1.12, D18), because it was saved. One row is for every
/// agency of the jurisdiction, so the save does not wait for their layers. <see cref="AreaWork"/> works it off and deletes it.
/// </summary>
public sealed class AreaWorkQueueEntry
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid LocationId { get; private set; }
    public DateTime QueuedAtUtc { get; private set; }

    private AreaWorkQueueEntry() { } // EF

    public AreaWorkQueueEntry(Guid jurisdictionId, Guid locationId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        (JurisdictionId, LocationId, QueuedAtUtc) = (jurisdictionId, locationId, nowUtc);
    }
}

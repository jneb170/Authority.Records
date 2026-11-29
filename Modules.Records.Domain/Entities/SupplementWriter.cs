namespace Modules.Records.Domain.Entities;

/// <summary>
/// Someone who saved a change to a supplement's text (roadmap 1.1 PR 6), recorded by the save-time freeze. With its
/// creator they are its writers, who don't decide its review unless the agency allows self-approval. Owned by the
/// supplement's <see cref="NarrativeLink"/>; never removed.
/// </summary>
public sealed class SupplementWriter
{
    public Guid Id { get; private set; }
    public Guid NarrativeLinkId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime FirstChangedAtUtc { get; private set; }

    private SupplementWriter() { } // EF

    internal SupplementWriter(Guid narrativeLinkId, Guid userId, DateTime nowUtc)
    {
        Id                = Guid.NewGuid();
        NarrativeLinkId   = narrativeLinkId;
        UserId            = userId;
        FirstChangedAtUtc = nowUtc;
    }
}

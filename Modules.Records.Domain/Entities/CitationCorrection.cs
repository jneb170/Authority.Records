namespace Modules.Records.Domain.Entities;

/// <summary>
/// A change saved to an issued citation: who, when and why. An issued citation is the charging document the defendant
/// holds, and a change to it does not change their copy, so each save that changes it after issue is kept here, as an
/// approved incident report keeps its amendments. The reason is required unless the agency's
/// <c>CitationCorrectionReason</c> setting makes it optional, and is then null when none was given. Owned by
/// <see cref="Citation"/>; part of the citation's history and never removed, except by sealing and expunction (1.20),
/// which must reach <see cref="Reason"/>.
/// </summary>
public sealed class CitationCorrection
{
    public Guid Id { get; private set; }
    public Guid CitationId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime CorrectedAtUtc { get; private set; }

    /// <summary>Why the issued citation was changed, as typed; null when the agency lets a correction go without one.</summary>
    public string? Reason { get; private set; }

    private CitationCorrection() { } // EF

    internal CitationCorrection(Guid citationId, Guid userId, DateTime nowUtc, string? reason)
    {
        Id             = Guid.NewGuid();
        CitationId     = citationId;
        UserId         = userId;
        CorrectedAtUtc = nowUtc;
        Reason         = reason;
    }
}

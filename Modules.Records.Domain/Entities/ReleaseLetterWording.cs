using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// An agency's own opening and closing for one kind of letter to a requester, and its attorney's review of the whole wording
/// (roadmap 3.4, post-MVP item 17). One row per agency and kind; an empty opening or closing means the text supplied with the
/// system (<see cref="ReleaseLetters.Supplied"/>). The statements the law requires are not here: they are printed from code and
/// cannot be changed. The review is kept as the fingerprint of the text that was reviewed
/// (<see cref="ReleaseLetters.WordingFingerprint"/>), so it stands only while the opening, the closing and every fixed sentence
/// between them read as they did then.
/// </summary>
public sealed class ReleaseLetterWording : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>One of <see cref="ReleaseLetters.Kinds"/>.</summary>
    public string Kind { get; private set; } = ReleaseLetters.Clarification;

    /// <summary>The agency's opening; null prints the supplied one.</summary>
    public string? Opening { get; private set; }

    /// <summary>The agency's closing; null prints the supplied one.</summary>
    public string? Closing { get; private set; }

    /// <summary>The fingerprint of the wording an administrator marked as reviewed by the agency's attorney; null when none is marked.</summary>
    public string? ReviewedFingerprint { get; private set; }

    public Guid? ReviewedByUserId { get; private set; }
    public DateTime? ReviewedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }
    public Guid UpdatedByUserId { get; private set; }

    private ReleaseLetterWording() { } // EF Core materialization: must not raise events.

    /// <summary>The row of a kind for an agency, with nothing of its own yet.</summary>
    public static ReleaseLetterWording For(Guid jurisdictionId, Guid agencyId, string kind, Guid byUserId, DateTime nowUtc)
    {
        if (agencyId == Guid.Empty) throw new ArgumentException("Wording belongs to an agency.", nameof(agencyId));
        if (!ReleaseLetters.Kinds.Contains(kind))
            throw new DomainException("release.letter.kind", $"'{kind}' is not a kind of letter.");
        return new ReleaseLetterWording
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Kind = kind,
            UpdatedAtUtc = nowUtc,
            UpdatedByUserId = byUserId,
        };
    }

    /// <summary>The opening and closing a letter prints: the agency's own, else the supplied text.</summary>
    public static (string Opening, string Closing) Effective(ReleaseLetterWording? wording, string kind, StateProfile state)
    {
        var supplied = ReleaseLetters.Supplied(kind, state);
        return (wording?.Opening ?? supplied.Opening, wording?.Closing ?? supplied.Closing);
    }

    /// <summary>Whether the wording as it reads now is the one marked as reviewed.</summary>
    public bool IsReviewed(StateProfile state)
    {
        var (opening, closing) = Effective(this, Kind, state);
        return ReviewedFingerprint is { } marked && marked == ReleaseLetters.WordingFingerprint(Kind, state, opening, closing);
    }

    /// <summary>Sets the agency's own text; blank goes back to the supplied text. A change takes the review mark off.</summary>
    /// <returns>Whether anything changed.</returns>
    public bool SetText(string? opening, string? closing, Guid byUserId, DateTime nowUtc)
    {
        var (newOpening, newClosing) = (Trim(opening), Trim(closing));
        if (newOpening == Opening && newClosing == Closing)
            return false;
        Opening = newOpening;
        Closing = newClosing;
        ReviewedFingerprint = null;
        ReviewedByUserId = null;
        ReviewedAtUtc = null;
        UpdatedAtUtc = nowUtc;
        UpdatedByUserId = byUserId;
        AddDomainEvent(new ReleaseLetterWordingChangedDomainEvent(Id, Kind, "wording changed; the attorney's review no longer stands"));
        return true;
    }

    /// <summary>Marks the wording, as it reads now in the state, as reviewed by the agency's attorney.</summary>
    /// <param name="reviewed">The fingerprint of the wording that was reviewed: refused when the wording no longer is that one.</param>
    public void MarkReviewed(StateProfile state, string reviewed, Guid byUserId, DateTime nowUtc)
    {
        EnsureIs(state, reviewed);
        ReviewedFingerprint = reviewed;
        ReviewedByUserId = byUserId;
        ReviewedAtUtc = nowUtc;
        AddDomainEvent(new ReleaseLetterWordingChangedDomainEvent(Id, Kind, "wording marked as reviewed by the agency's attorney"));
    }

    /// <summary>Refuses a step taken on a wording that was changed since it was read.</summary>
    /// <param name="read">The fingerprint of the wording as it was read.</param>
    public void EnsureIs(StateProfile state, string read)
    {
        var (opening, closing) = Effective(this, Kind, state);
        if (!string.Equals(ReleaseLetters.WordingFingerprint(Kind, state, opening, closing), read, StringComparison.Ordinal))
            throw new RecordVersionConflictException("wording");
    }

    /// <summary>Takes the review mark off.</summary>
    public void ClearReview(Guid byUserId, DateTime nowUtc)
    {
        if (ReviewedFingerprint is null)
            return;
        ReviewedFingerprint = null;
        ReviewedByUserId = null;
        ReviewedAtUtc = null;
        UpdatedAtUtc = nowUtc;
        UpdatedByUserId = byUserId;
        AddDomainEvent(new ReleaseLetterWordingChangedDomainEvent(Id, Kind, "the attorney's review mark was taken off"));
    }

    private static string? Trim(string? value)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is { Length: > ReleaseLetters.WordingMaxLength })
            throw new DomainException("release.too-long", $"At most {ReleaseLetters.WordingMaxLength} characters.");
        return trimmed;
    }
}

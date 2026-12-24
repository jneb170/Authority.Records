using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// Two names in the Master Name Index that the background duplicate scan thinks may be the same
/// person or business, waiting for someone to review them (LEITSC section 2). The pair is
/// stored once, with the smaller id first, whichever name was scanned.
/// <para>
/// The scan opens, refreshes and closes pairs without events: it is upkeep of a work queue, not a
/// change to a record. A reviewer's decision raises an event, so it is audited. A pair marked
/// "not the same" stays that way when later scans find it again; merging (phase 2c) resolves the
/// rest (2c). Evidence is stored as catalogue codes only (<see cref="NameMatchEvidence"/>), never as
/// the compared values.
/// </para>
/// </summary>
public sealed class NameDuplicateCandidate : AggregateRoot, IMultiTenant
{
    public const int EvidenceCodesMaxLength = 500;

    public Guid JurisdictionId { get; private set; }
    public Guid FirstNameId { get; private set; }
    public Guid SecondNameId { get; private set; }

    /// <summary>See <see cref="NameDuplicateStatuses"/>.</summary>
    public string Status { get; private set; } = NameDuplicateStatuses.Open;

    /// <summary>Why the scan closed the pair, while <see cref="Status"/> is Closed. See <see cref="NameDuplicateClosedReasons"/>.</summary>
    public string? ClosedReason { get; private set; }

    public int Score { get; private set; }
    public MatchStrength Strength { get; private set; }

    /// <summary>The evidence codes, comma separated, strongest first.</summary>
    public string EvidenceCodes { get; private set; } = string.Empty;

    public DateTime FirstFoundAtUtc { get; private set; }
    public DateTime LastFoundAtUtc { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }
    public DateTime? ReviewedAtUtc { get; private set; }

    private NameDuplicateCandidate()
    {
    }

    /// <summary>A pair the scan found for the first time.</summary>
    public static NameDuplicateCandidate Found(
        Guid jurisdictionId,
        Guid nameId,
        Guid otherNameId,
        NameMatchResult result,
        DateTime foundAtUtc)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (jurisdictionId == Guid.Empty)
            throw new DomainException("duplicate.jurisdiction", "A possible duplicate needs a jurisdiction.");

        var (first, second) = Order(nameId, otherNameId);
        var candidate = new NameDuplicateCandidate
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            FirstNameId = first,
            SecondNameId = second,
            Status = NameDuplicateStatuses.Open,
            FirstFoundAtUtc = foundAtUtc,
            LastFoundAtUtc = foundAtUtc
        };
        candidate.Apply(result);
        return candidate;
    }

    /// <summary>The two ids in stored order: the smaller first.</summary>
    public static (Guid First, Guid Second) Order(Guid nameId, Guid otherNameId)
    {
        if (nameId == Guid.Empty || otherNameId == Guid.Empty)
            throw new DomainException("duplicate.name", "A possible duplicate needs two names.");
        if (nameId == otherNameId)
            throw new DomainException("duplicate.same", "A name cannot be a duplicate of itself.");

        return nameId.CompareTo(otherNameId) < 0 ? (nameId, otherNameId) : (otherNameId, nameId);
    }

    public bool Involves(Guid nameId) => FirstNameId == nameId || SecondNameId == nameId;

    public Guid OtherThan(Guid nameId) => FirstNameId == nameId ? SecondNameId : FirstNameId;

    /// <summary>
    /// The scan found the pair again: keep the latest evidence. A pair the scan had closed opens
    /// again; a pair a reviewer dismissed stays dismissed.
    /// </summary>
    public void FoundAgain(NameMatchResult result, DateTime foundAtUtc)
    {
        ArgumentNullException.ThrowIfNull(result);
        Apply(result);
        LastFoundAtUtc = foundAtUtc;

        if (Status == NameDuplicateStatuses.Closed)
        {
            Status = NameDuplicateStatuses.Open;
            ClosedReason = null;
        }
    }

    /// <summary>
    /// A court order removed a detail from one of the names (roadmap 1.20): the pair says only what the two still match on. Where it stands,
    /// and when it was found, stay as they were.
    /// </summary>
    public void MatchedAgain(NameMatchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Apply(result);
    }

    /// <summary>The scan no longer finds the pair, or a name was deleted. Only an open pair closes.</summary>
    public void Close(string reason)
    {
        if (!NameDuplicateClosedReasons.IsSupported(reason))
            throw new DomainException("duplicate.reason", "Unknown reason for closing a possible duplicate.");
        if (Status != NameDuplicateStatuses.Open)
            return;

        Status = NameDuplicateStatuses.Closed;
        ClosedReason = reason;
    }

    /// <summary>A reviewer decided the two names are different people or businesses.</summary>
    public void Dismiss(Guid userId, DateTime nowUtc)
    {
        if (Status != NameDuplicateStatuses.Open)
            throw new DomainException("duplicate.not-open", "Only an open possible duplicate can be marked as not the same.");

        Status = NameDuplicateStatuses.Dismissed;
        ReviewedByUserId = userId;
        ReviewedAtUtc = nowUtc;
        AddDomainEvent(new NameDuplicateDismissedDomainEvent(Id, JurisdictionId, FirstNameId, SecondNameId, userId));
    }

    /// <summary>A reviewer takes back a "not the same" decision; the pair goes back on the queue.</summary>
    public void Reopen(Guid userId, DateTime nowUtc)
    {
        if (Status != NameDuplicateStatuses.Dismissed)
            throw new DomainException("duplicate.not-dismissed", "Only a pair marked as not the same can be put back on the queue.");

        Status = NameDuplicateStatuses.Open;
        ReviewedByUserId = userId;
        ReviewedAtUtc = nowUtc;
        AddDomainEvent(new NameDuplicateReopenedDomainEvent(Id, JurisdictionId, FirstNameId, SecondNameId, userId));
    }

    /// <summary>
    /// The two names were merged. Whatever the pair's status, it is resolved; it is the merge
    /// record, not this pair, that carries the event and the audit entry.
    /// </summary>
    public void MarkMerged(Guid userId, DateTime nowUtc)
    {
        Status = NameDuplicateStatuses.Merged;
        ClosedReason = null;
        ReviewedByUserId = userId;
        ReviewedAtUtc = nowUtc;
    }

    /// <summary>The merge was undone: the pair goes back on the queue for a fresh decision.</summary>
    public void ReturnAfterUnmerge(Guid userId, DateTime nowUtc)
    {
        if (Status != NameDuplicateStatuses.Merged)
            return;

        Status = NameDuplicateStatuses.Open;
        ReviewedByUserId = userId;
        ReviewedAtUtc = nowUtc;
    }

    public override void SoftDelete(Guid userId) =>
        throw new DomainException("duplicate.delete", "Possible duplicates are closed or dismissed, not deleted.");

    private void Apply(NameMatchResult result)
    {
        Score = result.Score;
        Strength = result.Strength;

        var codes = string.Join(',', result.Evidence.Select(e => e.Code));
        EvidenceCodes = codes.Length <= EvidenceCodesMaxLength ? codes : codes[..codes.LastIndexOf(',', EvidenceCodesMaxLength)];
    }
}

/// <summary>Where a possible duplicate stands.</summary>
public static class NameDuplicateStatuses
{
    /// <summary>Waiting for review.</summary>
    public const string Open = "Open";

    /// <summary>A reviewer said the names are not the same.</summary>
    public const string Dismissed = "Dismissed";

    /// <summary>The scan stopped finding the pair, or one of the names was deleted or merged into a third.</summary>
    public const string Closed = "Closed";

    /// <summary>A reviewer merged the two names.</summary>
    public const string Merged = "Merged";

    public static readonly IReadOnlyList<string> All = [Open, Dismissed, Closed, Merged];

    public static bool IsSupported(string? status) => status is not null && All.Contains(status);
}

public static class NameDuplicateClosedReasons
{
    public const string NoLongerMatches = "NoLongerMatches";
    public const string NameDeleted = "NameDeleted";
    public const string NameMerged = "NameMerged";

    public static bool IsSupported(string? reason) => reason is NoLongerMatches or NameDeleted or NameMerged;

    public static string Describe(string? reason) => reason switch
    {
        NoLongerMatches => "The names no longer match",
        NameDeleted => "One of the names was deleted",
        NameMerged => "One of the names was merged into another record",
        _ => string.Empty
    };
}

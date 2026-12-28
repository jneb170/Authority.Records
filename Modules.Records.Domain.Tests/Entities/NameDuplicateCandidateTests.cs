using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class NameDuplicateCandidateTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);

    private static readonly NameMatchResult Strong = new(60, MatchStrength.Strong, [NameMatchEvidence.SameNameAndDateOfBirth]);
    private static readonly NameMatchResult Definitive = new(100, MatchStrength.Definitive,
        [NameMatchEvidence.SameStateId, NameMatchEvidence.SameNameAndDateOfBirth, NameMatchEvidence.MatchedOnAlias]);

    private static (Guid Low, Guid High) TwoIds()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        return a.CompareTo(b) < 0 ? (a, b) : (b, a);
    }

    [Fact]
    public void Found_StoresThePairInOrder_WithEvidenceCodes_AndNoEvent()
    {
        var (low, high) = TwoIds();

        var pair = NameDuplicateCandidate.Found(Jurisdiction, high, low, Definitive, Now);

        Assert.Equal((low, high), (pair.FirstNameId, pair.SecondNameId));
        Assert.Equal(NameDuplicateStatuses.Open, pair.Status);
        Assert.Equal(100, pair.Score);
        Assert.Equal(MatchStrength.Definitive, pair.Strength);
        Assert.Equal("SID,NAME_DOB,ALIAS", pair.EvidenceCodes);
        Assert.Equal(high, pair.OtherThan(low));
        Assert.Empty(pair.DomainEvents);
    }

    [Fact]
    public void Found_RefusesANameWithItself()
    {
        var id = Guid.NewGuid();
        Assert.Throws<DomainException>(() => NameDuplicateCandidate.Found(Jurisdiction, id, id, Strong, Now));
        Assert.Throws<DomainException>(() => NameDuplicateCandidate.Found(Jurisdiction, id, Guid.Empty, Strong, Now));
    }

    /// <summary>A court order removed a detail one of the names had (roadmap 1.20): only what was matched on changes.</summary>
    [Fact]
    public void MatchedAgain_UpdatesTheEvidence_AndNothingElse()
    {
        var (a, b) = TwoIds();
        var pair = NameDuplicateCandidate.Found(Jurisdiction, a, b, Definitive, Now);
        pair.Close(NameDuplicateClosedReasons.NoLongerMatches);

        pair.MatchedAgain(Strong);

        Assert.Equal((Strong.Score, Strong.Strength), (pair.Score, pair.Strength));
        Assert.Equal(string.Join(',', Strong.Evidence.Select(e => e.Code)), pair.EvidenceCodes);
        Assert.Equal((NameDuplicateStatuses.Closed, NameDuplicateClosedReasons.NoLongerMatches, Now, Now),
            (pair.Status, pair.ClosedReason, pair.FirstFoundAtUtc, pair.LastFoundAtUtc));
        Assert.Empty(pair.DomainEvents);
    }

    [Fact]
    public void FoundAgain_UpdatesTheEvidence_AndReopensAClosedPair()
    {
        var (a, b) = TwoIds();
        var pair = NameDuplicateCandidate.Found(Jurisdiction, a, b, Strong, Now);
        pair.Close(NameDuplicateClosedReasons.NoLongerMatches);
        Assert.Equal(NameDuplicateStatuses.Closed, pair.Status);

        pair.FoundAgain(Definitive, Now.AddHours(1));

        Assert.Equal(NameDuplicateStatuses.Open, pair.Status);
        Assert.Null(pair.ClosedReason);
        Assert.Equal(100, pair.Score);
        Assert.Equal(Now.AddHours(1), pair.LastFoundAtUtc);
        Assert.Equal(Now, pair.FirstFoundAtUtc);
    }

    [Fact]
    public void FoundAgain_LeavesADismissedPairDismissed()
    {
        var (a, b) = TwoIds();
        var pair = NameDuplicateCandidate.Found(Jurisdiction, a, b, Strong, Now);
        pair.Dismiss(Guid.NewGuid(), Now);

        pair.FoundAgain(Definitive, Now.AddHours(1));

        Assert.Equal(NameDuplicateStatuses.Dismissed, pair.Status);
    }

    [Fact]
    public void Close_OnlyClosesAnOpenPair()
    {
        var (a, b) = TwoIds();
        var pair = NameDuplicateCandidate.Found(Jurisdiction, a, b, Strong, Now);
        pair.Dismiss(Guid.NewGuid(), Now);

        pair.Close(NameDuplicateClosedReasons.NameDeleted);

        Assert.Equal(NameDuplicateStatuses.Dismissed, pair.Status);
        Assert.Throws<DomainException>(() => pair.Close("Because"));
    }

    [Fact]
    public void DismissAndReopen_RecordTheReviewer_AndRaiseEvents()
    {
        var (a, b) = TwoIds();
        var reviewer = Guid.NewGuid();
        var pair = NameDuplicateCandidate.Found(Jurisdiction, a, b, Strong, Now);

        pair.Dismiss(reviewer, Now);
        Assert.Throws<DomainException>(() => pair.Dismiss(reviewer, Now));
        pair.Reopen(reviewer, Now.AddMinutes(5));
        Assert.Throws<DomainException>(() => pair.Reopen(reviewer, Now));

        Assert.Equal(NameDuplicateStatuses.Open, pair.Status);
        Assert.Equal(reviewer, pair.ReviewedByUserId);
        Assert.Equal(Now.AddMinutes(5), pair.ReviewedAtUtc);
        Assert.Collection(pair.DomainEvents,
            e => Assert.Equal((a, b, reviewer), Ids(Assert.IsType<NameDuplicateDismissedDomainEvent>(e))),
            e => Assert.IsType<NameDuplicateReopenedDomainEvent>(e));

        static (Guid, Guid, Guid) Ids(NameDuplicateDismissedDomainEvent e) => (e.FirstNameId, e.SecondNameId, e.UserId);
    }
}

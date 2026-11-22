using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Tests.Common.History;

public sealed class DatedHistoryTests
{
    private static readonly Guid TestJurisdictionId = Guid.NewGuid();
    private static readonly Guid TestSubjectId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 22, 15, 0, 0, DateTimeKind.Utc);

    /// <summary>A test-only history: a person's eye colour code over time.</summary>
    private sealed class EyeColorEntry : DatedHistoryEntry
    {
        public string Code { get; }

        public EyeColorEntry(string code, DateTime effective, DateTime? recordedAt = null, SourceReport? source = null, Guid? subjectId = null)
            : base(TestJurisdictionId, subjectId ?? TestSubjectId, effective, UserId, source, recordedAt ?? Now)
        {
            Code = code;
        }

        public override bool HasSameValueAs(DatedHistoryEntry other) => other is EyeColorEntry e && e.Code == Code;
    }

    [Fact]
    public void Empty_HasNoCurrentValue()
    {
        var history = new DatedHistory<EyeColorEntry>([]);

        Assert.Null(history.Current);
        Assert.Null(history.AsOf(Now));
    }

    [Fact]
    public void Record_AppendsAndReturnsThePreviousValue()
    {
        var history = new DatedHistory<EyeColorEntry>([]);
        var first = new EyeColorEntry("BRO", new DateTime(2020, 1, 1));
        var second = new EyeColorEntry("HAZ", new DateTime(2024, 6, 1));

        var firstChange = history.Record(first);
        var secondChange = history.Record(second);

        Assert.True(firstChange.WasRecorded);
        Assert.Null(firstChange.Previous);
        Assert.True(secondChange.BecameCurrent);
        Assert.Same(first, secondChange.Previous);
        Assert.Same(second, history.Current);
        Assert.Same(first, history.PreviousOf(second));
        Assert.Null(history.PreviousOf(first));
    }

    [Fact]
    public void Record_SkipsAnUnchangedValue()
    {
        var first = new EyeColorEntry("BRO", new DateTime(2020, 1, 1));
        var history = new DatedHistory<EyeColorEntry>([first]);

        var change = history.Record(new EyeColorEntry("BRO", new DateTime(2025, 1, 1)));

        Assert.False(change.WasRecorded);
        Assert.Same(first, change.Previous);
        Assert.Single(history.Entries);
    }

    [Fact]
    public void AsOf_ReturnsTheValueInEffectOnADate()
    {
        var a = new EyeColorEntry("BRO", new DateTime(2020, 1, 1));
        var b = new EyeColorEntry("HAZ", new DateTime(2024, 6, 1));
        var history = new DatedHistory<EyeColorEntry>([b, a]);

        Assert.Null(history.AsOf(new DateTime(2019, 12, 31)));
        Assert.Same(a, history.AsOf(new DateTime(2024, 5, 31, 23, 0, 0)));
        Assert.Same(b, history.AsOf(new DateTime(2024, 6, 1)));
        Assert.Same(b, history.Current);
    }

    [Fact]
    public void Backdated_Entry_TakesItsPlace_WithoutDisplacingTheCurrentValue()
    {
        var a = new EyeColorEntry("BRO", new DateTime(2020, 1, 1));
        var c = new EyeColorEntry("GRN", new DateTime(2025, 1, 1));
        var history = new DatedHistory<EyeColorEntry>([a, c]);

        var b = new EyeColorEntry("HAZ", new DateTime(2022, 1, 1), recordedAt: Now.AddDays(1));
        var change = history.Record(b);

        Assert.True(change.WasRecorded);
        Assert.False(change.BecameCurrent);
        Assert.Same(a, change.Previous);
        Assert.Same(c, history.Current);
        Assert.Equal(["BRO", "HAZ", "GRN"], history.Entries.Select(e => e.Code));
        // The previous value is derived, so it is right after the backdated entry arrives.
        Assert.Same(b, history.PreviousOf(c));
    }

    [Fact]
    public void SameDayCorrection_RecordedLater_Wins()
    {
        var day = new DateTime(2025, 3, 3);
        var wrong = new EyeColorEntry("BLU", day, recordedAt: Now);
        var corrected = new EyeColorEntry("BRO", day, recordedAt: Now.AddHours(1));
        var history = new DatedHistory<EyeColorEntry>([corrected, wrong]);

        Assert.Same(corrected, history.Current);
        Assert.Same(wrong, history.PreviousOf(corrected));
    }

    [Fact]
    public void Entry_RejectsAFutureEffectiveDate_AndDropsTheTime()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new EyeColorEntry("BRO", Now.AddDays(1), recordedAt: Now));

        var entry = new EyeColorEntry("BRO", new DateTime(2024, 2, 3, 17, 45, 0), recordedAt: Now);
        Assert.Equal(new DateTime(2024, 2, 3), entry.EffectiveDate);
        Assert.Equal(Now, entry.RecordedAtUtc);
        Assert.Equal(UserId, entry.RecordedByUserId);
    }

    [Fact]
    public void Entry_CarriesItsSourceReport()
    {
        var arrestId = Guid.NewGuid();
        var entry = new EyeColorEntry("BRO", new DateTime(2024, 1, 1), source: new SourceReport(InvolvementOwnerTypes.Arrest, arrestId));

        Assert.Equal(InvolvementOwnerTypes.Arrest, entry.SourceOwnerType);
        Assert.Equal(arrestId, entry.SourceOwnerId);
        Assert.Equal(new SourceReport(InvolvementOwnerTypes.Arrest, arrestId), entry.Source);
        Assert.Null(new EyeColorEntry("BRO", new DateTime(2024, 1, 1)).Source);
    }

    [Fact]
    public void SourceReport_MustBeAReport()
    {
        Assert.Throws<ArgumentException>(() => new SourceReport("Name", Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new SourceReport(InvolvementOwnerTypes.Incident, Guid.Empty));
    }

    [Fact]
    public void History_HoldsOneSubject()
    {
        var other = new EyeColorEntry("BRO", new DateTime(2024, 1, 1), subjectId: Guid.NewGuid());

        Assert.Throws<ArgumentException>(() =>
            new DatedHistory<EyeColorEntry>([new EyeColorEntry("BRO", new DateTime(2024, 1, 1)), other]));

        var history = new DatedHistory<EyeColorEntry>([new EyeColorEntry("BRO", new DateTime(2024, 1, 1))]);
        Assert.Throws<ArgumentException>(() => history.Record(other));
    }

    [Fact]
    public void Record_RefusesTheSameEntryTwice()
    {
        var entry = new EyeColorEntry("BRO", new DateTime(2024, 1, 1));
        var history = new DatedHistory<EyeColorEntry>([entry]);

        Assert.Throws<InvalidOperationException>(() => history.Record(entry));
    }
}

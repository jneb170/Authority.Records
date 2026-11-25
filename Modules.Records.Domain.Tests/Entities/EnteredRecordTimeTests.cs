using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Specifications.Arrest;
using Modules.Records.Domain.Common.Specifications.Citation;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// #134 step 4: arrests and citations take a time the entry screen has already read (an <see cref="AgencyLocalTime"/>,
/// with any ambiguous or nonexistent wall-clock time settled) and an explicit "time unknown", and the "not in the
/// future" rules compare UTC instants.
/// </summary>
public sealed class EnteredRecordTimeTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
    private static readonly Guid UserId = Guid.NewGuid();

    private static DateTime Local(int month, int day, int hour, int minute = 0) => new(2025, month, day, hour, minute, 0, DateTimeKind.Unspecified);
    private static DateTime Utc(int month, int day, int hour, int minute = 0) => new(2025, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void Arrest_FromAnEnteredTime_StoresTheChosenOccurrence()
    {
        // 01:30 on the fall-back night, the first (CDT) occurrence: the old reading would have taken CST.
        var entered = AgencyLocalTime.FromLocal(Local(11, 2, 1, 30), Chicago, AmbiguousTimeChoice.Daylight);

        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), entered, timeUnknown: false, "AR-1");

        Assert.Equal(Local(11, 2, 1, 30), arrest.ArrestedAt);
        Assert.Equal(Utc(11, 2, 6, 30), arrest.ArrestedAtUtc);
        Assert.Equal((short)-300, arrest.ArrestedAtOffsetMinutes);
        Assert.Equal("America/Chicago", arrest.TimeZoneId);
        Assert.False(arrest.ArrestedAtTimeUnknown);
        var evt = Assert.Single(arrest.DomainEvents.OfType<ArrestCreatedDomainEvent>());
        Assert.Equal(Utc(11, 2, 6, 30), evt.ArrestedAtUtc);
    }

    [Fact]
    public void Arrest_FromAnEnteredTime_RecordsTimeUnknown_OnlyWhenSaid()
    {
        var midnight = AgencyLocalTime.FromLocal(Local(1, 10, 0), Chicago);

        var unknown = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), midnight, timeUnknown: true, "AR-1");
        var realMidnight = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), midnight, timeUnknown: false, "AR-2");

        Assert.True(unknown.ArrestedAtTimeUnknown);
        Assert.False(realMidnight.ArrestedAtTimeUnknown);
    }

    [Fact]
    public void Arrest_UpdateWithAnEnteredTime_ReplacesTheTime_AndMakesItKnown()
    {
        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            AgencyLocalTime.FromLocal(Local(1, 10, 0), Chicago), timeUnknown: true, "AR-1");
        var entered = AgencyLocalTime.FromLocal(Local(1, 10, 14, 5), Chicago);

        arrest.UpdateDetails(arrest.NameId, Local(1, 10, 14, 5), null, "AR-1", null, new UserModificationContext(UserId), Chicago, entered);

        Assert.Equal(Local(1, 10, 14, 5), arrest.ArrestedAt);
        Assert.Equal(Utc(1, 10, 20, 5), arrest.ArrestedAtUtc);
        Assert.False(arrest.ArrestedAtTimeUnknown);
    }

    [Fact]
    public void Arrest_UpdateWithoutAnEnteredTime_KeepsItsZone_AndItsTimeUnknownFlag()
    {
        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            AgencyLocalTime.FromLocal(Local(1, 10, 0), Chicago), timeUnknown: true, "AR-1");

        // The agency has since moved to Tokyo; the unchanged time keeps Chicago.
        arrest.UpdateDetails(arrest.NameId, arrest.ArrestedAt, null, "AR-2", null, new UserModificationContext(UserId), Tokyo);

        Assert.Equal("America/Chicago", arrest.TimeZoneId);
        Assert.Equal(Utc(1, 10, 6, 0), arrest.ArrestedAtUtc);
        Assert.True(arrest.ArrestedAtTimeUnknown);
    }

    [Fact]
    public void Arrest_UpdateWithoutAnEnteredTime_KeepsTheChosenOccurrence_OfARepeatedHour()
    {
        // 01:30 CDT, the first occurrence: reading the unchanged 01:30 again would take CST, an hour later.
        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            AgencyLocalTime.FromLocal(Local(11, 2, 1, 30), Chicago, AmbiguousTimeChoice.Daylight), timeUnknown: false, "AR-1");

        arrest.UpdateDetails(arrest.NameId, arrest.ArrestedAt, null, "AR-2", null, new UserModificationContext(UserId), Chicago);

        Assert.Equal(Utc(11, 2, 6, 30), arrest.ArrestedAtUtc);
        Assert.Equal((short)-300, arrest.ArrestedAtOffsetMinutes);
    }

    [Fact]
    public void Arrest_UpdateWithTheWallClockItsInstantNames_IsUnchanged()
    {
        // A legacy 02:30 in the spring-forward gap, backfilled as 03:30 CDT: the screen shows 03:30 and sends it back.
        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Local(3, 9, 2, 30), "AR-1");
        arrest.UpdateDetails(arrest.NameId, arrest.ArrestedAt, null, "AR-1", null, new UserModificationContext(UserId), Chicago);
        Assert.Equal(Utc(3, 9, 8, 30), arrest.ArrestedAtUtc);
        var shown = RecordTimeZone.StoredWallClock(arrest.ArrestedAt, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes);
        Assert.Equal(Local(3, 9, 3, 30), shown);

        // The agency has since moved to Tokyo; an unchanged time keeps Chicago and its instant.
        arrest.UpdateDetails(arrest.NameId, shown, null, "AR-2", null, new UserModificationContext(UserId), Tokyo);

        Assert.Equal(Utc(3, 9, 8, 30), arrest.ArrestedAtUtc);
        Assert.Equal("America/Chicago", arrest.TimeZoneId);
    }

    [Fact]
    public void Citation_UpdateWithoutAnEnteredTime_KeepsTheChosenOccurrence_OfARepeatedHour()
    {
        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding",
            AgencyLocalTime.FromLocal(Local(11, 2, 1, 30), Chicago, AmbiguousTimeChoice.Daylight), timeUnknown: false, "CT-1");

        citation.UpdateDetails("Speeding, 15 over", citation.IssueDate, null, "CT-1", null, new UserModificationContext(UserId), Chicago);

        Assert.Equal(Utc(11, 2, 6, 30), citation.IssuedAtUtc);
        Assert.Equal((short)-300, citation.IssuedAtOffsetMinutes);
    }

    [Fact]
    public void Citation_FromAnEnteredTime_StoresTheShiftedTime_AndGivesTheCourtTheSameZone()
    {
        // 02:30 on the spring-forward day does not exist; an agency that shifts it stores 03:30 CDT.
        var entered = AgencyLocalTime.FromLocal(Local(3, 9, 2, 30), Chicago);

        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding", entered, timeUnknown: false, "CT-1");

        Assert.Equal(Local(3, 9, 3, 30), citation.IssueDate);
        Assert.Equal(Utc(3, 9, 8, 30), citation.IssuedAtUtc);
        Assert.Equal("America/Chicago", citation.CourtAppearanceTimeZoneId);
        Assert.False(citation.IssuedAtTimeUnknown);
    }

    [Fact]
    public void Citation_UpdateWithAnEnteredTime_ReplacesTheTime()
    {
        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding",
            AgencyLocalTime.FromLocal(Local(7, 4, 0), Chicago), timeUnknown: true, "CT-1");
        var entered = AgencyLocalTime.FromLocal(Local(11, 2, 1, 30), Chicago, AmbiguousTimeChoice.Standard);

        citation.UpdateDetails("Speeding", Local(11, 2, 1, 30), null, "CT-1", null, new UserModificationContext(UserId), Chicago, enteredTime: entered);

        Assert.Equal(Utc(11, 2, 7, 30), citation.IssuedAtUtc);
        Assert.Equal((short)-360, citation.IssuedAtOffsetMinutes);
        Assert.False(citation.IssuedAtTimeUnknown);
    }

    [Fact]
    public void NotFutureSpecifications_CompareUtcInstants_NotTheAgencysCurrentZone()
    {
        // Entered at 14:30 CDT (19:30 UTC). Read in Tokyo's zone the old way, 14:30 would be 05:30 UTC, before "now";
        // the stored instant is after it.
        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            AgencyLocalTime.FromLocal(Local(7, 4, 14, 30), Chicago), timeUnknown: false, "AR-1");
        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding",
            AgencyLocalTime.FromLocal(Local(7, 4, 14, 30), Chicago), timeUnknown: false, "CT-1");
        var now = Utc(7, 4, 19, 0);

        Assert.False(new ArrestDateNotFutureSpecification(now, Tokyo).IsSatisfiedBy(arrest));
        Assert.False(new IssueDateNotFutureSpecification(now, Tokyo).IsSatisfiedBy(citation));
        Assert.True(new ArrestDateNotFutureSpecification(Utc(7, 4, 19, 30), Tokyo).IsSatisfiedBy(arrest));
        Assert.True(new IssueDateNotFutureSpecification(Utc(7, 4, 19, 30), Tokyo).IsSatisfiedBy(citation));
    }

    [Fact]
    public void NotFutureSpecifications_ReadARowNotYetBackfilled_InTheFallbackZone()
    {
        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Local(7, 4, 14, 30), "AR-1");
        Assert.Null(arrest.ArrestedAtUtc);

        Assert.True(new ArrestDateNotFutureSpecification(Utc(7, 4, 19, 30), Chicago).IsSatisfiedBy(arrest));
        Assert.False(new ArrestDateNotFutureSpecification(Utc(7, 4, 19, 29), Chicago).IsSatisfiedBy(arrest));
    }
}

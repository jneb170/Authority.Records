using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Audit;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// The audit message for a court appearance change (#219, roadmap 1.4): wall-clock times as stored, each with the
/// abbreviation of the zone it is read in (time-handling decision, display rule 5), and the zone's name for a time in
/// the repeated or skipped hour, which no single abbreviation describes.
/// </summary>
public sealed class CourtAppearanceAuditMessageTests
{
    private const string Central = "America/Chicago";

    [Fact]
    public void Times_CarryTheAbbreviationInForceOnTheirDate()
    {
        var message = Describe(new DateTime(2026, 12, 1, 9, 0, 0), new DateTime(2027, 7, 1, 13, 30, 0), Central);

        Assert.Equal("Court appearance changed from 2026-12-01 09:00 CST to 2027-07-01 13:30 CDT.", message);
    }

    [Fact]
    public void AnOtherZone_IsShownWithItsOwnAbbreviation()
    {
        var message = Describe(null, new DateTime(2026, 12, 1, 9, 0, 0), "America/Denver");

        Assert.Equal("Court appearance set to 2026-12-01 09:00 MST.", message);
    }

    [Fact]
    public void ATimeInTheRepeatedHour_NamesTheZone()
    {
        // 1 November 2026: 01:30 happens twice in US Central, once in CDT and once in CST.
        var message = Describe(new DateTime(2026, 11, 1, 1, 30, 0), null, Central);

        Assert.Equal("Court appearance removed (was 2026-11-01 01:30 (America/Chicago)).", message);
    }

    [Fact]
    public void ATimeInTheSkippedHour_NamesTheZone()
    {
        // 14 March 2027: US Central jumps from 02:00 CST to 03:00 CDT, so 02:30 does not exist there.
        var message = Describe(null, new DateTime(2027, 3, 14, 2, 30, 0), Central);

        Assert.Equal("Court appearance set to 2027-03-14 02:30 (America/Chicago).", message);
    }

    [Fact]
    public void WhenTheZoneMoved_EachTimeIsShownInItsOwn()
    {
        var change = new CitationCourtAppearanceChangedDomainEvent(
            Guid.NewGuid(), new DateTime(2026, 12, 1, 9, 0, 0), new DateTime(2026, 12, 8, 9, 0, 0), false, false,
            CourtAppearanceTimeZoneId: "America/Denver", PreviousCourtAppearanceTimeZoneId: Central);

        Assert.Equal(
            "Court appearance changed from 2026-12-01 09:00 CST to 2026-12-08 09:00 MST.",
            AuditLogEntryFactory.DescribeCourtAppearanceChange(change));
    }

    [Fact]
    public void WithoutAZone_TheTimeIsShownAsStored()
    {
        var message = Describe(null, new DateTime(2026, 12, 1, 9, 0, 0), null);

        Assert.Equal("Court appearance set to 2026-12-01 09:00.", message);
    }

    [Fact]
    public void BothChanges_AreNamed_TimeFirst()
    {
        var change = new CitationCourtAppearanceChangedDomainEvent(
            Guid.NewGuid(), null, new DateTime(2026, 12, 1, 9, 0, 0), false, true, Central);

        Assert.Equal(
            "Court appearance set to 2026-12-01 09:00 CST. Defendant demanded an earlier hearing (minimum days to appearance waived).",
            AuditLogEntryFactory.DescribeCourtAppearanceChange(change));
    }

    [Fact]
    public void AnOldTimeWithNoKnownZone_IsShownAsStored()
    {
        // A citation the #134 backfill has not reached has no zone for the old time; it is not given the new one.
        var change = new CitationCourtAppearanceChangedDomainEvent(
            Guid.NewGuid(), new DateTime(2026, 12, 1, 9, 0, 0), new DateTime(2026, 12, 8, 9, 0, 0), false, false,
            CourtAppearanceTimeZoneId: "America/Denver", PreviousCourtAppearanceTimeZoneId: null);

        Assert.Equal(
            "Court appearance changed from 2026-12-01 09:00 to 2026-12-08 09:00 MST.",
            AuditLogEntryFactory.DescribeCourtAppearanceChange(change));
    }

    private static string Describe(DateTime? previous, DateTime? appearance, string? zone) =>
        AuditLogEntryFactory.DescribeCourtAppearanceChange(
            new CitationCourtAppearanceChangedDomainEvent(Guid.NewGuid(), previous, appearance, false, false, zone, zone));
}

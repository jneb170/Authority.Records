using System.Text.Json;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Domain.Tests.FieldContacts;

/// <summary>
/// How long a field contact is kept (roadmap 1.17, D19): the cut-offs of an agency's two periods by its own calendar, the last day a contact
/// is within one, and the holds that keep it past that.
/// </summary>
public sealed class FieldContactRetentionTests
{
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly UserModificationContext ByManager = new(Manager);
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly DateOnly Today = new(2029, 8, 1);

    private static DateTime Utc(int year, int month, int day, int hour = 0, int minute = 0) => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    /// <summary>The instant of a wall-clock time in Texas.</summary>
    private static DateTime Texas(DateOnly day, int hour, int minute = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(hour, minute)), Central);

    private static FieldContact Contact()
    {
        var contact = new FieldContactFactory().Create(Guid.NewGuid(), Guid.NewGuid(),
            new FieldContactDetails
            {
                Kind = FieldContactKind.Consensual, ReasonId = Guid.NewGuid(), LocationId = Guid.NewGuid(),
                ContactedAt = AgencyLocalTime.FromLocal(new DateTime(2026, 7, 14, 22, 30, 0), Central),
                Persons = [new() { Role = FieldContactPersonRole.Contacted, DescriptionAtTime = "Tall, green jacket" }],
            }, Guid.NewGuid());
        contact.ClearDomainEvents();
        return contact;
    }

    // ---- The cut-offs ----

    [Fact]
    public void A_contact_is_past_its_period_from_the_start_of_the_next_day_on_the_agencys_calendar()
    {
        var made = Texas(new DateOnly(2026, 7, 14), 22, 30); // already the 15th in UTC
        // 11 PM on 14 July 2029 in Texas is within the period; midnight is not.
        var lastEvening = FieldContactCutoffs.At(Texas(new DateOnly(2029, 7, 14), 23), Central, 36, 12);
        var midnight = FieldContactCutoffs.At(Texas(new DateOnly(2029, 7, 15), 0), Central, 36, 12);

        Assert.Equal(new DateOnly(2029, 7, 14), lastEvening.Today);
        Assert.False(lastEvening.IsPast(made, juvenile: false));
        Assert.True(midnight.IsPast(made, juvenile: false));
        Assert.True(lastEvening.IsPast(made, juvenile: true));
    }

    [Theory]
    [InlineData(36, 12, 12)]
    [InlineData(12, 24, 12)] // a longer juvenile period changes nothing
    public void A_juveniles_contact_has_the_shorter_of_the_two_periods(int months, int juvenileMonths, int expected)
    {
        var cutoffs = FieldContactCutoffs.At(Utc(2029, 8, 1, 18), Central, months, juvenileMonths);

        Assert.Equal(AgencyTimeZone.DayStartUtc(Today.AddMonths(-expected), Central), cutoffs.JuvenileBeforeUtc);
        Assert.Equal(AgencyTimeZone.DayStartUtc(Today.AddMonths(-months), Central), cutoffs.BeforeUtc);
        Assert.True(cutoffs.JuvenileBeforeUtc >= cutoffs.BeforeUtc);
    }

    [Fact]
    public void Cut_offs_that_are_not_known_keep_nothing_and_none_expires_when_nobody_in_particular_reads()
    {
        var made = Utc(2029, 7, 31);
        Assert.True(FieldContactCutoffs.Unknown.IsPast(made, juvenile: false));
        Assert.False(FieldContactCutoffs.Never.IsPast(made, juvenile: true));
        // Nor does a hold stand by a day nobody knows.
        Assert.False(Contact().PlaceHold("Open appeal", Today, Today, ByManager).IsInForce(FieldContactCutoffs.Unknown.Today));
    }

    /// <summary>The day the queue shows is the day the cut-off reaches, for contacts of each day around the ends of the months.</summary>
    [Fact]
    public void The_last_day_shown_is_the_last_day_the_cut_off_keeps_the_contact()
    {
        foreach (var (months, juvenileMonths) in new[] { (12, 6), (13, 7), (36, 12) })
        {
            var retention = new FieldContactRetention(months, juvenileMonths, Central);
            foreach (var juvenile in new[] { false, true })
                for (var day = new DateOnly(2027, 1, 25); day < new DateOnly(2028, 3, 5); day = day.AddDays(1))
                {
                    var made = Texas(day, 13);
                    var last = retention.LastDayKept(made, juvenile);
                    Assert.False(retention.At(Texas(last, 12)).IsPast(made, juvenile), $"{day:O}, {months} and {juvenileMonths}: gone on {last:O}");
                    Assert.True(retention.At(Texas(last.AddDays(1), 12)).IsPast(made, juvenile), $"{day:O}, {months} and {juvenileMonths}: kept after {last:O}");
                }
        }
    }

    // ---- Holds ----

    [Fact]
    public void A_hold_keeps_to_its_review_date_and_says_who_placed_it_and_why()
    {
        var contact = Contact();
        var hold = contact.PlaceHold("  Named in an open appeal ", Today.AddMonths(3), Today, ByManager);

        Assert.Equal((contact.Id, contact.JurisdictionId, contact.AgencyId), (hold.FieldContactId, hold.JurisdictionId, hold.AgencyId));
        Assert.Equal(("Named in an open appeal", Today.AddMonths(3), Manager), (hold.Reason, hold.ReviewOn, hold.PlacedByUserId));
        Assert.True(hold.IsInForce(Today));
        Assert.True(hold.IsInForce(Today.AddMonths(3)));
        Assert.False(hold.IsInForce(Today.AddMonths(3).AddDays(1)));

        var placed = Assert.IsType<FieldContactHoldPlacedDomainEvent>(Assert.Single(contact.DomainEvents));
        Assert.Equal((hold.Id, Today.AddMonths(3), Manager), (placed.HoldId, placed.ReviewOn, placed.PlacedByUserId));
    }

    [Theory]
    [InlineData(-1, 0, "The hold's review date is already past.")]
    [InlineData(1, 12, "The hold's review date is at most 12 months ahead.")]
    public void A_hold_is_reviewed_within_twelve_months(int days, int months, string message)
    {
        var refused = Assert.Throws<DomainException>(() => Contact().PlaceHold("Open appeal", Today.AddMonths(months).AddDays(days), Today, ByManager));
        Assert.Equal((FieldContact.HoldCode, message), (refused.Code, refused.Message));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 12)]
    public void Today_and_twelve_months_ahead_are_both_review_dates(int days, int months) =>
        Assert.True(Contact().PlaceHold("Open appeal", Today.AddMonths(months).AddDays(days), Today, ByManager).IsInForce(Today));

    [Fact]
    public void A_hold_and_its_release_each_need_a_reason()
    {
        var contact = Contact();
        Assert.Equal(FieldContact.ReasonRequiredCode, Assert.Throws<DomainException>(() => contact.PlaceHold("  ", Today, Today, ByManager)).Code);
        var hold = contact.PlaceHold("Open appeal", Today, Today, ByManager);
        Assert.Equal(FieldContact.ReasonRequiredCode, Assert.Throws<DomainException>(() => contact.ReleaseHold(hold, " ", ByManager)).Code);
        Assert.Null(hold.ReleasedAtUtc);
    }

    [Fact]
    public void A_released_hold_keeps_nothing_and_is_released_once()
    {
        var contact = Contact();
        var hold = contact.PlaceHold("Open appeal", Today.AddMonths(3), Today, ByManager);
        contact.ClearDomainEvents();

        contact.ReleaseHold(hold, "The appeal was dismissed", ByManager);

        Assert.False(hold.IsInForce(Today));
        Assert.Equal(("The appeal was dismissed", (Guid?)Manager), (hold.ReleaseReason, hold.ReleasedByUserId));
        Assert.Equal(hold.Id, Assert.IsType<FieldContactHoldReleasedDomainEvent>(Assert.Single(contact.DomainEvents)).HoldId);
        Assert.Equal(FieldContact.HoldCode, Assert.Throws<DomainException>(() => contact.ReleaseHold(hold, "Again", ByManager)).Code);
        Assert.Throws<InvalidOperationException>(() => Contact().ReleaseHold(hold, "Another contact's", ByManager));
    }

    /// <summary>
    /// The reasons are in the events under the names the audit trail masks for a reader who may not see the contact, and nothing of the
    /// contact itself is.
    /// </summary>
    [Fact]
    public void The_events_carry_the_reasons_under_their_own_names_and_nothing_of_the_contact()
    {
        var contact = Contact();
        contact.ReleaseHold(contact.PlaceHold("Open appeal", Today, Today, ByManager), "Dismissed", ByManager);

        using var placed = JsonDocument.Parse(JsonSerializer.Serialize((object)contact.DomainEvents.First()));
        using var released = JsonDocument.Parse(JsonSerializer.Serialize((object)contact.DomainEvents.Last()));
        Assert.Equal("Open appeal", placed.RootElement.GetProperty(nameof(FieldContactHoldPlacedDomainEvent.HoldReason)).GetString());
        Assert.Equal("Dismissed", released.RootElement.GetProperty(nameof(FieldContactHoldReleasedDomainEvent.ReleaseReason)).GetString());
        Assert.DoesNotContain("green jacket", placed.RootElement.GetRawText() + released.RootElement.GetRawText(), StringComparison.Ordinal);
    }
}

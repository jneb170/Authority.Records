using FluentValidation;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.UpdateArrestDetails;
using Modules.Records.Application.Arrests.Validators;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Validators;

namespace Modules.Records.Application.Tests.Common;

/// <summary>
/// Arrest and citation times are agency wall-clock time, so the "not in the future" rules compare
/// them with the agency's clock. Comparing with UTC let a Central agency save a record up to six
/// hours ahead (#134).
/// </summary>
public sealed class AgencyFutureDateValidationTests
{
    // 18:00 UTC on 24 Nov 2026 is 12:00 CST (UTC-6) in a Central agency.
    private static readonly DateTime NowUtc = new(2026, 11, 24, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime AgencyNoon = new(2026, 11, 24, 12, 0, 0);

    public static TheoryData<DateTime, bool> Cases => new()
    {
        { AgencyNoon, true },                       // exactly now
        { AgencyNoon.AddMinutes(-1), true },        // a minute ago
        { new DateTime(2026, 11, 24), true },       // today, date only (the create screens)
        { AgencyNoon.AddMinutes(1), false },        // a minute ahead of the agency clock
        { AgencyNoon.AddHours(5), false },          // 17:00 local: still before UTC "now", but in the future
        { new DateTime(2026, 11, 25), false },      // tomorrow, date only
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task CreateArrest_ComparesWithAgencyClock(DateTime arrestedAt, bool valid)
    {
        IValidator<CreateArrestCommand> sut = new CreateArrestCommandValidator(TestAgencyClocks.Central(NowUtc));

        var result = await sut.ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), arrestedAt, []));

        Assert.Equal(valid, result.IsValid);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task UpdateArrestDetails_ComparesWithAgencyClock(DateTime arrestedAt, bool valid)
    {
        IValidator<UpdateArrestDetailsCommand> sut = new UpdateArrestDetailsCommandValidator(TestAgencyClocks.Central(NowUtc));

        var result = await sut.ValidateAsync(new UpdateArrestDetailsCommand(Guid.NewGuid(), Guid.NewGuid(), arrestedAt, null));

        Assert.Equal(valid, result.IsValid);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task SaveArrestPage_ComparesWithAgencyClock(DateTime arrestedAt, bool valid)
    {
        IValidator<SaveArrestPageCommand> sut = new SaveArrestPageCommandValidator(TestAgencyClocks.Central(NowUtc));

        var result = await sut.ValidateAsync(new SaveArrestPageCommand(
            ArrestId: Guid.NewGuid(),
            NameId: Guid.NewGuid(),
            ArrestedAt: arrestedAt,
            ArrestTypeId: null,
            ArrestNum: "AR-100"));

        Assert.Equal(valid, result.IsValid);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task CreateCitation_ComparesWithAgencyClock(DateTime issueDate, bool valid)
    {
        IValidator<CreateCitationCommand> sut = new CreateCitationCommandValidator(TestAgencyClocks.Central(NowUtc));

        var result = await sut.ValidateAsync(new CreateCitationCommand("Traffic stop", issueDate, []));

        Assert.Equal(valid, result.IsValid);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task SaveCitationPage_ComparesWithAgencyClock(DateTime issueDate, bool valid)
    {
        IValidator<SaveCitationPageCommand> sut = new SaveCitationPageCommandValidator(TestAgencyClocks.Central(NowUtc));

        var result = await sut.ValidateAsync(new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: null,
            Description: "Traffic stop",
            IssueDate: issueDate,
            CourtId: null,
            CitationNum: "CT-100"));

        Assert.Equal(valid, result.IsValid);
    }

    // A page left open across a change to the agency's zone sends the zone it converted with, and the save handler
    // reads the time in that zone, so the "not in the future" rule must judge it there too. At 18:00 UTC it is
    // 12:00 in Chicago and 13:00 in New York.
    public static TheoryData<string, string, DateTime, bool> ZoneChangeCases => new()
    {
        // Agency moved from Eastern to Central: 13:00 entered in Eastern is now, not an hour ahead.
        { "America/Chicago", "America/New_York", new DateTime(2026, 11, 24, 13, 0, 0), true },
        { "America/Chicago", "America/New_York", new DateTime(2026, 11, 24, 13, 1, 0), false },
        // Agency moved from Central to Eastern: 12:30 entered in Central is half an hour ahead, not in the past.
        { "America/New_York", "America/Chicago", new DateTime(2026, 11, 24, 12, 30, 0), false },
        { "America/New_York", "America/Chicago", new DateTime(2026, 11, 24, 12, 0, 0), true },
        // No zone sent, or one the host doesn't know (refused by its own rule): the agency's zone.
        { "America/Chicago", "", new DateTime(2026, 11, 24, 12, 30, 0), false },
    };

    [Theory]
    [MemberData(nameof(ZoneChangeCases))]
    public async Task SaveArrestPage_ComparesInTheZoneTheTimeWasEnteredIn(string agencyZone, string entryZone, DateTime arrestedAt, bool valid)
    {
        IValidator<SaveArrestPageCommand> sut = new SaveArrestPageCommandValidator(TestAgencyClocks.InZone(agencyZone, NowUtc));

        var result = await sut.ValidateAsync(new SaveArrestPageCommand(
            ArrestId: Guid.NewGuid(),
            NameId: Guid.NewGuid(),
            ArrestedAt: arrestedAt,
            ArrestTypeId: null,
            ArrestNum: "AR-100",
            EntryTimeZoneId: entryZone));

        Assert.Equal(valid, result.IsValid);
    }

    [Theory]
    [MemberData(nameof(ZoneChangeCases))]
    public async Task SaveCitationPage_ComparesInTheZoneTheTimeWasEnteredIn(string agencyZone, string entryZone, DateTime issueDate, bool valid)
    {
        IValidator<SaveCitationPageCommand> sut = new SaveCitationPageCommandValidator(TestAgencyClocks.InZone(agencyZone, NowUtc));

        var result = await sut.ValidateAsync(new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: null,
            Description: "Traffic stop",
            IssueDate: issueDate,
            CourtId: null,
            CitationNum: "CT-100",
            EntryTimeZoneId: entryZone));

        Assert.Equal(valid, result.IsValid);
    }

    [Fact]
    public async Task CentralAgency_LateEvening_UtcTomorrowIsStillTheFuture()
    {
        // 03:00 UTC on 25 Nov is 21:00 CST on 24 Nov: UTC has rolled over, the agency has not.
        var sut = new CreateArrestCommandValidator(TestAgencyClocks.Central(new DateTime(2026, 11, 25, 3, 0, 0, DateTimeKind.Utc)));

        Assert.True((await sut.ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), new DateTime(2026, 11, 24, 20, 59, 0), []))).IsValid);
        Assert.False((await sut.ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), new DateTime(2026, 11, 24, 22, 0, 0), []))).IsValid);
        Assert.False((await sut.ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), new DateTime(2026, 11, 25), []))).IsValid);
    }
}

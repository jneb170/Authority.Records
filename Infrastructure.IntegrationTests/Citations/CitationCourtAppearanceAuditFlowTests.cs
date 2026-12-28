using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Citations;

/// <summary>
/// #219 (roadmap 1.4) end to end against in-memory SQLite: a change to a citation's court appearance time or to the
/// defendant's demand for an earlier hearing is written to the audit trail with both values, even when nothing else
/// on the citation changed in that save, and a save that changes neither writes no such row.
/// </summary>
public sealed class CitationCourtAppearanceAuditFlowTests : IDisposable
{
    private static readonly DateTime IssuedAt = DateTime.UtcNow.Date.AddDays(-1).AddHours(14);
    private static readonly DateTime FirstAppearance = IssuedAt.Date.AddDays(21).AddHours(9);
    private static readonly DateTime SecondAppearance = IssuedAt.Date.AddDays(28).AddHours(13).AddMinutes(30);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _courtId;
    private readonly Guid _locationId;
    private readonly Guid _violationSourceTypeId;
    private readonly Guid _courtLocationId;

    public CitationCourtAppearanceAuditFlowTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext, TestCurrentUser>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<IUserLookupService>(_ => new TestUserNames(new Dictionary<Guid, string>()));
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
        (_courtId, _violationSourceTypeId, _locationId, _courtLocationId) = TestCitationChoices.Seed(db, _jurisdictionId, _agencyId);
    }

    [Fact]
    public async Task ChangingOnlyTheCourtAppearance_IsAudited_WithBothTimes()
    {
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        await Send(Save(citationId, SecondAppearance));

        var rows = await AppearanceRowsAsync(citationId);
        Assert.Equal(2, rows.Count);
        Assert.Equal($"Court appearance set to {Central(FirstAppearance)}.", rows[0].Message);

        var changed = rows[1];
        Assert.Equal($"Court appearance changed from {Central(FirstAppearance)} to {Central(SecondAppearance)}.", changed.Message);
        Assert.Equal("Citation", changed.RecordType);
        Assert.Equal(_userId, changed.UserId);
        Assert.Equal(_agencyId, changed.AgencyId);
        Assert.Equal(_jurisdictionId, changed.JurisdictionId);
    }

    [Fact]
    public async Task WhenTheSaveMovesTheZone_TheOldTimeKeepsItsOwnZone()
    {
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        // The agency moves to Mountain time: the next appearance typed is read there, and the citation's court zone
        // moves with it, but the old time was set in Central and is shown as it was.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "America/Denver"));
        await Send(Save(citationId, SecondAppearance));

        var rows = await AppearanceRowsAsync(citationId);
        Assert.Equal(2, rows.Count);
        Assert.Equal(
            $"Court appearance changed from {Central(FirstAppearance)} to {InZone(SecondAppearance, "America/Denver", "MDT", "MST")}.",
            rows[1].Message);
    }

    [Fact]
    public async Task SavingTheSameAppearanceAgain_WritesNoAppearanceRow()
    {
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        await Send(Save(citationId, FirstAppearance));

        Assert.Single(await AppearanceRowsAsync(citationId));
    }

    [Fact]
    public async Task TheDemandForAnEarlierHearing_IsAudited_WhenMadeAndWithdrawn()
    {
        // The agency's state defaults to Texas, whose law lets the demand lift the minimum days, so it is kept.
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        await Send(Save(citationId, FirstAppearance, demandedEarlierHearing: true));
        await Send(Save(citationId, FirstAppearance, demandedEarlierHearing: false));

        var rows = await AppearanceRowsAsync(citationId);
        Assert.Equal(3, rows.Count);
        Assert.Equal("Defendant demanded an earlier hearing (minimum days to appearance waived).", rows[1].Message);
        Assert.Equal("Defendant's demand for an earlier hearing no longer recorded (minimum days to appearance apply).", rows[2].Message);
    }

    [Fact]
    public async Task ClearingTheOffenseDetails_IsAudited_AsTheAppearanceRemoved()
    {
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        await Send(Save(citationId, FirstAppearance) with { OffenseDetails = null });

        var rows = await AppearanceRowsAsync(citationId);
        Assert.Equal(2, rows.Count);
        Assert.Equal($"Court appearance removed (was {Central(FirstAppearance)}).", rows[1].Message);
    }

    [Fact]
    public async Task ClearingOnlyTheTime_IsAudited_AsTheAppearanceRemoved()
    {
        // The offense details stay; only the appearance time is cleared, through the update rather than the removal.
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        var withoutTime = Save(citationId, FirstAppearance);
        await Send(withoutTime with { OffenseDetails = withoutTime.OffenseDetails! with { CourtAppearanceDateTime = null } });

        var rows = await AppearanceRowsAsync(citationId);
        Assert.Equal(2, rows.Count);
        Assert.Equal($"Court appearance removed (was {Central(FirstAppearance)}).", rows[1].Message);
    }

    [Fact]
    public async Task AFirstSaveWithTimeAndDemand_NamesBoth()
    {
        var citationId = await CreateCitationAsync();

        await Send(Save(citationId, FirstAppearance, demandedEarlierHearing: true));

        var row = Assert.Single(await AppearanceRowsAsync(citationId));
        Assert.Equal(
            $"Court appearance set to {Central(FirstAppearance)}. Defendant demanded an earlier hearing (minimum days to appearance waived).",
            row.Message);
    }

    [Fact]
    public async Task ClearingTheOffenseDetails_WithADemand_NamesBoth()
    {
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance, demandedEarlierHearing: true));

        await Send(Save(citationId, FirstAppearance) with { OffenseDetails = null });

        var rows = await AppearanceRowsAsync(citationId);
        Assert.Equal(
            $"Court appearance removed (was {Central(FirstAppearance)}). Defendant's demand for an earlier hearing no longer recorded (minimum days to appearance apply).",
            rows[1].Message);
    }

    [Fact]
    public async Task InAStateWhereTheDemandWaivesNothing_ADemandWritesNoRow()
    {
        // Only a state whose law lets the demand lift the minimum days keeps it (StateProfile), so elsewhere the
        // audit must not say "minimum days to appearance waived".
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        await Send(Save(citationId, FirstAppearance, demandedEarlierHearing: true));

        var row = Assert.Single(await AppearanceRowsAsync(citationId));
        Assert.DoesNotContain("earlier hearing", row.Message);
    }

    [Fact]
    public async Task ADemandKeptUnderTexasLaw_IsRecordedAsNoLongerKept_WhenTheAgencyMovesState()
    {
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance, demandedEarlierHearing: true));

        // The next save drops the demand, because the new state's law does not let it waive the minimum. Nobody
        // withdrew it, so the entry says it is no longer recorded.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await Send(Save(citationId, FirstAppearance, demandedEarlierHearing: true));

        var rows = await AppearanceRowsAsync(citationId);
        Assert.Equal(2, rows.Count);
        Assert.Equal("Defendant's demand for an earlier hearing no longer recorded (minimum days to appearance apply).", rows[1].Message);
    }

    [Fact]
    public async Task TheEvent_IsSaved_WhenNothingElseOnTheCitationChanged()
    {
        // The save page always updates the citation too, so this saves the event by itself: raising it moves the
        // citation's mapped Version, which is what gets an otherwise unchanged citation and its event saved.
        var citationId = await CreateCitationAsync();

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var citation = await db.Citations.SingleAsync(c => c.Id == citationId);
            citation.RecordCourtAppearanceChange(null, FirstAppearance, false, false, citation.TimeZoneId);
            await db.SaveChangesAsync();
        }

        var row = Assert.Single(await AppearanceRowsAsync(citationId));
        Assert.StartsWith($"Court appearance set to {FirstAppearance:yyyy-MM-dd HH:mm}", row.Message);
    }

    private SaveCitationPageCommand Save(Guid citationId, DateTime appearance, bool demandedEarlierHearing = false) => Versioned(new SaveCitationPageCommand(
        CitationId: citationId,
        DefendantNameId: null,
        Description: "Open container of alcohol in a vehicle",
        IssueDate: IssuedAt,
        CourtId: _courtId,
        CitationNum: "CT-2026-000219",
        LocationId: _locationId,
        AtTimeOfName: new NameSnapshotInput(NameTypes.Person, "Doyle", "Kevin"),
        OfficerProfile: new CitationOfficerProfileInput(null, null, "M. Chen", "Police Officer", "231", "2B21"),
        OffenseDetails: new CitationOffenseDetailsInput(
            ViolationSourceTypeId: _violationSourceTypeId,
            ViolationSection: "PC 49.031",
            CourtAppearanceDateTime: appearance,
            CourtAppearanceLocationId: _courtLocationId,
            DefendantDemandedEarlierHearing: demandedEarlierHearing)));

    /// <summary>
    /// The appearance as the audit entry shows it for an agency in the default zone, US Central: the wall-clock time as
    /// stored, then "CST" or "CDT" for that date.
    /// </summary>
    private static string Central(DateTime wallClock) => InZone(wallClock, "America/Chicago", "CDT", "CST");

    private static string InZone(DateTime wallClock, string zoneId, string daylight, string standard)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var abbreviation = zone.IsDaylightSavingTime(DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified)) ? daylight : standard;
        return $"{wallClock.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)} {abbreviation}";
    }

    private async Task<List<AuditLogReadModel>> AppearanceRowsAsync(Guid citationId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AggregateId == citationId && a.ActionType == "CourtAppearanceChanged")
            .OrderBy(a => a.AggregateVersion)
            .ToListAsync();
    }

    private async Task<Guid> CreateCitationAsync()
    {
        var recordNumber = await Send(new CreateCitationCommand("Open container of alcohol in a vehicle", IssuedAt, []));
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Citations.Where(c => c.RecordNumber == recordNumber).Select(c => c.Id).SingleAsync();
    }

    /// <summary>The save at its record's present version (<see cref="TestRecordVersions"/>).</summary>
    private T Versioned<T>(T command) where T : class => TestRecordVersions.Current(_provider, command);

    private async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task Send(IRequest request)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}

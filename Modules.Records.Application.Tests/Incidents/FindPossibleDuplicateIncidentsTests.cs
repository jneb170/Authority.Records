using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Incidents;

/// <summary>
/// The possible-duplicate warning on incident create (roadmap 2.7): the same CFS number, or the
/// same location within the agency's window, in the same agency, not deleted or voided.
/// </summary>
public sealed class FindPossibleDuplicateIncidentsTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid OtherAgency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Noon = new(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc);

    private readonly RecordPageSaveTestDbContext _db = RecordPageSaveTestDbContextFactory.Create();
    private readonly Guid _location = Guid.NewGuid();
    private long _nextNumber = 10_000;

    private Incident Add(string cfs = "", Guid? location = null, DateTime? occurred = null, Guid? agency = null, string? number = null)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Jurisdiction,
            AgencyId = agency ?? Agency,
            Details = new IncidentDetails { IncidentNum = number ?? $"26-{_nextNumber}", LocalNum = "", CFSNum = cfs }
        });
        var context = new UserModificationContext(User);
        incident.UpdateDetails(incident.Details, occurred, context);
        incident.SetLocation(location, context);
        typeof(Incident).GetProperty(nameof(Incident.RecordNumber))!.SetValue(incident, _nextNumber++);
        _db.Incidents.Add(incident);
        _db.SaveChanges();
        return incident;
    }

    private Task<IReadOnlyList<PossibleDuplicateIncidentDto>> Find(
        string? cfs, Guid? location = null, DateTime? occurred = null, Guid? exclude = null, Guid? agency = null) =>
        new FindPossibleDuplicateIncidentsHandler(_db, new TestTenantProvider(Jurisdiction, agency ?? Agency, User), new Reader())
            .Handle(new FindPossibleDuplicateIncidentsQuery(cfs, location, occurred, exclude), CancellationToken.None);

    private sealed class Reader : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool IsDemoUser => false;
    }

    private void SetWindow(string minutes)
    {
        _db.AgencyConfigurations.Add(new AgencyConfiguration(Jurisdiction, Agency, ConfigurationKeys.IncidentDuplicateWindowMinutes, minutes));
        _db.SaveChanges();
    }

    [Fact]
    public async Task SameCfsNumber_IsFlagged_IgnoringCaseAndSpaces()
    {
        var existing = Add(cfs: "CFS-26-0412");

        var match = Assert.Single(await Find(" cfs-26-0412 "));

        Assert.Equal(existing.Id, match.IncidentId);
        Assert.Equal(existing.RecordNumber, match.RecordNumber);
        Assert.True(match.SameCfsNumber);
        Assert.False(match.SameLocationNearTime);
    }

    [Fact]
    public async Task DifferentCfsNumber_OrNone_IsNotFlagged()
    {
        Add(cfs: "CFS-1");
        Add(cfs: "");

        Assert.Empty(await Find("CFS-2"));
        Assert.Empty(await Find(""));
        Assert.Empty(await Find(null));
    }

    [Fact]
    public async Task SameLocation_WithinTheDefaultHour_IsFlagged_WithMinutesApart()
    {
        Add(location: _location, occurred: Noon.AddMinutes(-45));

        var match = Assert.Single(await Find(null, _location, Noon));

        Assert.True(match.SameLocationNearTime);
        Assert.Equal(45, match.MinutesApart);
        Assert.Equal(ConfigurationKeys.DefaultIncidentDuplicateWindowMinutes, 60);
    }

    [Fact]
    public async Task SameLocation_OutsideTheWindow_OrElsewhere_OrWithoutATime_IsNotFlagged()
    {
        Add(location: _location, occurred: Noon.AddMinutes(-61));
        Add(location: _location, occurred: Noon.AddMinutes(75));
        Add(location: Guid.NewGuid(), occurred: Noon);
        Add(location: _location, occurred: null);

        Assert.Empty(await Find(null, _location, Noon));
    }

    [Fact]
    public async Task LocationWithoutAnOccurredTime_IsNotChecked()
    {
        Add(location: _location, occurred: Noon);

        Assert.Empty(await Find(null, _location, null));
    }

    [Fact]
    public async Task TheAgencysWindow_IsUsed()
    {
        Add(location: _location, occurred: Noon.AddHours(-3));
        Assert.Empty(await Find(null, _location, Noon));

        SetWindow("240");

        Assert.Equal(180, Assert.Single(await Find(null, _location, Noon)).MinutesApart);
    }

    [Fact]
    public async Task WindowZero_ChecksTheCfsNumberOnly()
    {
        SetWindow("0");
        Add(cfs: "CFS-9", location: _location, occurred: Noon);

        Assert.Empty(await Find(null, _location, Noon));
        Assert.Single(await Find("CFS-9", _location, Noon));
    }

    [Theory]
    [InlineData("-5")]
    [InlineData("5000")]
    [InlineData("an hour")]
    public async Task UnreadableWindow_FallsBackToTheDefault(string stored)
    {
        SetWindow(stored);
        Add(location: _location, occurred: Noon.AddMinutes(30));

        Assert.Single(await Find(null, _location, Noon));
    }

    [Fact]
    public async Task OtherAgencysIncidents_AreNeverFlagged()
    {
        Add(cfs: "CFS-7", location: _location, occurred: Noon, agency: OtherAgency);

        Assert.Empty(await Find("CFS-7", _location, Noon));
        Assert.Single(await Find("CFS-7", agency: OtherAgency));
    }

    [Fact]
    public async Task DeletedAndVoidedIncidents_AreNotFlagged()
    {
        var deleted = Add(cfs: "CFS-5");
        deleted.SoftDelete(User);
        var voided = Add(cfs: "CFS-5");
        voided.Open(new UserModificationContext(User), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        voided.Void("Duplicate of another report", new UserModificationContext(User), TimeSpan.FromMinutes(30));
        _db.SaveChanges();

        Assert.Empty(await Find("CFS-5"));
    }

    [Fact]
    public async Task TheIncidentBeingEdited_IsLeftOut()
    {
        var self = Add(cfs: "CFS-3");
        var other = Add(cfs: "CFS-3");

        var match = Assert.Single(await Find("CFS-3", exclude: self.Id));

        Assert.Equal(other.Id, match.IncidentId);
    }

    [Fact]
    public async Task BothReasons_AreReported_AndSortFirst()
    {
        var cfsOnly = Add(cfs: "CFS-8");
        var placeOnly = Add(location: _location, occurred: Noon.AddMinutes(10));
        var both = Add(cfs: "CFS-8", location: _location, occurred: Noon.AddMinutes(20));

        var matches = await Find("CFS-8", _location, Noon);

        Assert.Equal([both.Id, cfsOnly.Id, placeOnly.Id], matches.Select(m => m.IncidentId));
        Assert.True(matches[0].SameCfsNumber && matches[0].SameLocationNearTime);
    }

    [Fact]
    public async Task AtMostTenCandidates_AreListed()
    {
        for (var i = 0; i < 14; i++)
            Add(cfs: "CFS-BUSY");

        Assert.Equal(FindPossibleDuplicateIncidentsQuery.MaxResults, (await Find("CFS-BUSY")).Count);
    }

    // ── The setting ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("0", true)]
    [InlineData("60", true)]
    [InlineData("1440", true)]
    [InlineData(" 90 ", true)]
    [InlineData("-1", false)]
    [InlineData("1441", false)]
    [InlineData("sixty", false)]
    [InlineData("", false)]
    public void WindowSetting_IsValidated(string value, bool valid)
    {
        var result = new SetAgencyConfigurationCommandValidator()
            .Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.IncidentDuplicateWindowMinutes, value));

        Assert.Equal(valid, result.IsValid);
    }

    [Fact]
    public void LongCfsNumber_IsRefused()
    {
        Assert.False(new FindPossibleDuplicateIncidentsQueryValidator()
            .Validate(new FindPossibleDuplicateIncidentsQuery(new string('9', 31))).IsValid);
    }
}

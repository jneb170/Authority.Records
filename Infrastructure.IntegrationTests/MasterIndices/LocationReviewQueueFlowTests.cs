using Authority.Records.Testing;
using FluentValidation;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.Geofile;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Commands.SoftDeleteLocation;
using Modules.Records.Application.Locations.Commands.VerifyLocation;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Verifying a location and the queue of those to look at (roadmap 1.12 PR 7, D8 and D26) through the real pipeline: why each is there, what takes it
/// out again, that a report the caller may not open puts none there, and what the audit log says of both.
/// </summary>
public sealed class LocationReviewQueueFlowTests : AreaFlowHarness
{
    private static readonly DateOnly Past = new(2025, 1, 1);
    private static readonly DateTime ReportedAt = new(2025, 3, 10, 18, 0, 0, DateTimeKind.Utc);
    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);

    private static IReadOnlySet<string> Without(params string[] permissions) => Permissions.Agency.Except(permissions).ToHashSet();

    // AddApplication() registers no domain factory.
    protected override void ConfigureServices(IServiceCollection services) => services.AddScoped<IncidentFactory>();

    private async Task<Guid> ReportAsync(Guid place)
    {
        var details = new IncidentDetails { IncidentNum = NextIncidentNumber("26-R"), LocalNum = string.Empty, Description = "Disturbance" };
        var record = await Send(new CreateIncidentCommand(details, ReportedAt, LocationId: place));
        await using var db = CreateDb();
        return await db.Incidents.Where(i => i.RecordNumber == record).Select(i => i.Id).SingleAsync();
    }

    private async Task EnteredDaysAgoAsync(Guid incident, int days)
    {
        await using var db = CreateDb();
        await db.IncidentReadModels.IgnoreQueryFilters().Where(i => i.Id == incident)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.CreatedAtUtc, DateTime.UtcNow.AddDays(-days)));
    }

    private Task<PagedResult<LocationReviewQueueItemDto>> QueueAsync(params string[] reasons) => Send(new GetLocationReviewQueueQuery(reasons, PageSize: 100));

    /// <summary>Why the location is in the whole queue; empty when it is not there.</summary>
    private async Task<IReadOnlyList<string>> WhyAsync(Guid place)
    {
        var queue = await QueueAsync();
        Assert.Equal(queue.Items.Count, queue.TotalCount);
        var row = queue.Items.SingleOrDefault(i => i.Location.Id == place);
        // Each reason asked for alone finds it exactly when the row gives it.
        foreach (var reason in LocationReviewReasons.All)
            Assert.Equal(row?.Reasons.Contains(reason) == true, (await QueueAsync(reason)).Items.Any(i => i.Location.Id == place));
        Assert.NotEqual(0, row?.Reasons.Count);
        return row?.Reasons ?? [];
    }

    private async Task VerifyAsync(Guid place) => await Send(new VerifyLocationCommand(place, (await Send(new GetLocationByIdQuery(place)))!.Version));

    private async Task<Guid> OnStreetAsync(string street, string? number = null)
    {
        var location = new LocationFactory().Create(JurisdictionId, street, "Plano", streetNumber: number);
        await using var db = CreateDb();
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    }

    // ---- Why a location is there ----

    [Fact]
    public async Task A_location_nobody_verified_is_there_while_a_report_of_the_last_90_days_uses_it()
    {
        Guid used = await PlaceAsync("100", -96.75), unused = await PlaceAsync("200", -96.65);
        var report = await ReportAsync(used);

        Assert.Equal([LocationReviewReasons.Unverified], await WhyAsync(used));
        Assert.Empty(await WhyAsync(unused));

        await EnteredDaysAgoAsync(report, 89);
        Assert.NotEmpty(await WhyAsync(used));
        await EnteredDaysAgoAsync(report, 91);
        Assert.Empty(await WhyAsync(used));

        await EnteredDaysAgoAsync(report, 1);
        await VerifyAsync(used);
        Assert.Empty(await WhyAsync(used));
    }

    [Fact]
    public async Task An_arrest_a_citation_and_a_field_contact_use_a_location_as_an_incident_does()
    {
        Guid arrested = await PlaceAsync("1", -96.75), cited = await PlaceAsync("2", -96.75), contacted = await PlaceAsync("3", -96.75);
        var person = await CreateNameAsync("Sample", "Jordan", new DateTime(1988, 2, 2));
        await Send(new CreateArrestCommand(person, new DateTime(2025, 3, 11, 9, 0, 0), [], LocationId: arrested));
        await Send(new CreateCitationCommand("Speeding", new DateTime(2025, 3, 12, 9, 0, 0), [], LocationId: cited));
        var contact = await Send(new CreateFieldContactCommand(new FieldContactEntry
        {
            Kind = FieldContactKind.Consensual, ReasonId = (await Send(new GetFieldContactOptionsQuery())).Reasons[0].Id,
            ContactedAt = new DateTimeOffset(ReportedAt), LocationId = contacted,
            Persons = [new() { Role = FieldContactPersonRole.Contacted, DescriptionAtTime = "Tall, green jacket" }],
        }));

        Assert.All((await QueueAsync()).Items, i => Assert.Equal([LocationReviewReasons.Unverified], i.Reasons));
        Assert.Equal(new[] { contacted, cited, arrested }, (await QueueAsync()).Items.Select(i => i.Location.Id));

        // Each only for who reads that kind of report.
        ActWith(Without(Permissions.ArrestRead));
        Assert.DoesNotContain(arrested, (await QueueAsync()).Items.Select(i => i.Location.Id));
        ActWith(Without(Permissions.CitationRead));
        Assert.DoesNotContain(cited, (await QueueAsync()).Items.Select(i => i.Location.Id));
        ActWith(Without(Permissions.FieldContactRead));
        Assert.DoesNotContain(contacted, (await QueueAsync()).Items.Select(i => i.Location.Id));

        // Nor one that was deleted, not even for who may read a deleted one.
        ActWith(Holder);
        await Send(new SoftDeleteFieldContactCommand(contact.Id, "Entered twice"));
        Assert.Equal(new[] { cited, arrested }, (await QueueAsync()).Items.Select(i => i.Location.Id));
    }

    [Fact]
    public async Task What_the_agencys_own_streets_match_needs_nobody_and_what_only_its_shapes_place_does()
    {
        Guid matched = await PlaceAsync("101", null), inAShape = await PlaceAsync("500", -96.75);
        await ReportAsync(matched);
        await ReportAsync(inAShape);
        await InForceAsync(await LayerAsync(), Past, "Main,St,1,199,Both,Plano,75074,101\n");
        await InForceAsync(await LayerAsync("Districts", AreaLayerKinds.District), Past, Shapes(-96.8, "D1"));
        await RunWorkerAsync();

        // The table has the address; the shapes cannot place it without a point, which is another matter.
        Assert.Equal([LocationReviewReasons.NoCoordinates], await WhyAsync(matched));
        Assert.Equal([LocationReviewReasons.Unverified], await WhyAsync(inAShape));

        // Another agency's table says nothing to this one.
        ActAs(UserB, AgencyB);
        await ReportAsync(matched);
        Assert.Equal([LocationReviewReasons.Unverified], await WhyAsync(matched));
        Assert.Empty(await WhyAsync(inAShape));
    }

    [Fact]
    public async Task A_used_location_whose_beat_is_not_known_is_there_however_long_ago()
    {
        Guid noPoint = await PlaceAsync("300", null), outside = await PlaceAsync("400", -96), idle = await PlaceAsync("500", null), idleOutside = await PlaceAsync("600", -96);
        foreach (var place in new[] { noPoint, outside })
            await EnteredDaysAgoAsync(await ReportAsync(place), 800);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101", "102"));
        await RunWorkerAsync();

        Assert.Equal([LocationReviewReasons.NoCoordinates], await WhyAsync(noPoint));
        Assert.Equal([LocationReviewReasons.OutsideAreas], await WhyAsync(outside));
        Assert.Empty(await WhyAsync(idle));
        Assert.Empty(await WhyAsync(idleOutside));

        // A person who says it is right settles that it lies outside, and gives no point where there is none.
        await VerifyAsync(noPoint);
        await VerifyAsync(outside);
        Assert.Equal([LocationReviewReasons.NoCoordinates], await WhyAsync(noPoint));
        Assert.Empty(await WhyAsync(outside));
    }

    [Fact]
    public async Task A_location_in_any_of_the_agencys_areas_is_not_outside_them()
    {
        var place = await PlaceAsync("400", -96);
        await EnteredDaysAgoAsync(await ReportAsync(place), 800);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101", "102"));
        await RunWorkerAsync();
        Assert.Equal([LocationReviewReasons.OutsideAreas], await WhyAsync(place));

        await InForceAsync(await LayerAsync("Council", AreaLayerKinds.CouncilDistrict), Past, Shapes(-96.1, "1", "2"));
        await RunWorkerAsync();
        Assert.Empty(await WhyAsync(place));
    }

    [Theory]
    [InlineData("15th St & K Ave", null, true)]
    [InlineData("15th/K", null, true)]
    [InlineData("15TH AND K", " ", true)]
    [InlineData("15th at K", null, true)]
    [InlineData("15th St & K Ave", "100", false)]
    [InlineData("Anderson Pkwy", null, false)]
    [InlineData("Atwater Grand", null, false)]
    public async Task An_address_with_no_number_on_what_reads_as_two_streets_may_be_an_intersection(string street, string? number, bool asked)
    {
        var place = await OnStreetAsync(street, number);
        Assert.Equal(asked ? [LocationReviewReasons.PossibleIntersection] : [], await WhyAsync(place));

        await VerifyAsync(place);
        Assert.Empty(await WhyAsync(place));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Coordinates_nobody_can_read_stay_there_until_somebody_gives_the_point_or_takes_them_away(bool dismissed)
    {
        var place = await OnStreetAsync("Main", "100");
        await using (var db = CreateDb())
        {
            await db.Locations.Where(l => l.Id == place).ExecuteUpdateAsync(s => s.SetProperty(l => l.Coordinates, "behind the store").SetProperty(l => l.CoordinatesUnreadable, true));
            await db.LocationReadModels.Where(l => l.Id == place).ExecuteUpdateAsync(s => s.SetProperty(l => l.Coordinates, "behind the store").SetProperty(l => l.CoordinatesUnreadable, true));
        }
        Assert.Equal([LocationReviewReasons.CoordinatesUnreadable], await WhyAsync(place));

        await VerifyAsync(place);
        Assert.Equal([LocationReviewReasons.CoordinatesUnreadable], await WhyAsync(place));

        var save = new SaveLocationCommand(place, LocationKinds.Address, "Main", "Plano", "100");
        await Send(Versioned(save with { Comments = "Gate" }));
        Assert.Equal([LocationReviewReasons.CoordinatesUnreadable], await WhyAsync(place));
        // A point sent as text is refused beside the dismissal too, and is not lost without a word.
        Assert.Equal(nameof(SaveLocationCommand.Coordinates), Assert.Single((await Assert.ThrowsAsync<ValidationException>(async () =>
            await Send(Versioned(save with { Coordinates = "33.05, -96.7", DismissUnreadCoordinates = dismissed })))).Errors).PropertyName);
        Assert.Equal([LocationReviewReasons.CoordinatesUnreadable], await WhyAsync(place));
        // The recorded text sent back with it, as a client that returns what it read does, says nothing.
        await Send(Versioned(dismissed ? save with { Coordinates = "behind the store", DismissUnreadCoordinates = true }
            : save with { Latitude = 33.05, Longitude = -96.7, CoordinateSource = CoordinateSources.MapPin }));
        Assert.DoesNotContain(LocationReviewReasons.CoordinatesUnreadable, await WhyAsync(place));
        await using (var db = CreateDb())
            Assert.Equal(dismissed ? null : "33.05,-96.7", await db.Locations.Where(l => l.Id == place).Select(l => l.Coordinates).SingleAsync());
    }

    // ---- Hazard notes ----

    private async Task<Guid> NoteAsync(Guid place, int dueDaysAgo, Guid? report = null)
    {
        var note = await Send(new WritePremiseNoteCommand(place, "Dog", "Gate code 4417", report is null ? PremiseNoteSources.Officer : PremiseNoteSources.Report,
            report is null ? null : InvolvementOwnerTypes.Incident, report));
        using var scope = Provider.CreateScope();
        var today = DateOnly.FromDateTime(scope.ServiceProvider.GetRequiredService<IAgencyWallClock>().Now);
        await using var db = CreateDb();
        await db.PremiseNotes.IgnoreQueryFilters().Where(n => n.Id == note).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReviewOn, today.AddDays(-dueDaysAgo)));
        return note;
    }

    private async Task DogsAsync(params Guid[] agencies)
    {
        await using var db = CreateDb();
        foreach (var agency in agencies)
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, agency, PicklistTypes.PremiseHazard, "Dog", "Dog", 1, isSystemDefault: true));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_hazard_note_past_its_review_day_brings_its_place_first_and_tells_nothing_of_the_note()
    {
        await DogsAsync(AgencyA, AgencyB);
        Guid due = await OnStreetAsync("First", "1"), lapsed = await OnStreetAsync("Second", "2"), today = await OnStreetAsync("Third", "3"),
            both = await OnStreetAsync("Fourth", "4"), newest = await PlaceAsync("5", -96.75);
        await NoteAsync(due, 1);
        await NoteAsync(lapsed, 90);
        await NoteAsync(today, 0);
        await NoteAsync(both, 89);
        await NoteAsync(both, 400);
        await ReportAsync(newest);

        var queue = await QueueAsync();
        Assert.Equal(
            [(both, "NoteLapsed,NoteDue"), (lapsed, "NoteLapsed"), (due, "NoteDue"), (newest, "Unverified")],
            queue.Items.Select(i => (i.Location.Id, string.Join(',', i.Reasons))));
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(queue), "4417");
        Assert.Empty(await WhyAsync(today));

        // The agency's own clerks have them to review, not another's.
        ActAs(UserB, AgencyB);
        Assert.Empty((await QueueAsync()).Items);

        // Verifying the place reviews no note; reviewing it, or taking it out, does.
        ActAs(UserA, AgencyA);
        await VerifyAsync(due);
        Assert.Equal([LocationReviewReasons.NoteDue], await WhyAsync(due));
        var note = Assert.Single((await Send(new GetPremiseNotesQuery(due)))!.Notes);
        await Send(new ChangePremiseNoteCommand(due, note.Id, note.CategoryCode, note.Remarks, note.Version));
        Assert.Empty(await WhyAsync(due));
        note = Assert.Single((await Send(new GetPremiseNotesQuery(lapsed, IncludePast: true)))!.Notes);
        await Send(new RemovePremiseNoteCommand(lapsed, note.Id, "The dog died", note.Version));
        Assert.Empty(await WhyAsync(lapsed));
    }

    [Fact]
    public async Task A_note_from_a_report_a_court_sealed_or_removed_brings_its_place_to_the_custodian_alone()
    {
        await DogsAsync(AgencyA);
        Guid place = await OnStreetAsync("First", "1"), elsewhere = await PlaceAsync("5", -96.75);
        var report = await ReportAsync(elsewhere);
        await NoteAsync(place, 1, report);
        Assert.Equal([LocationReviewReasons.NoteDue], await WhyAsync(place));

        // The same once an order removes the report, which empties the note's source.
        foreach (var close in new Func<Task>[] { () => SealAsync(RestrictableRecordTypes.Incident, report), SourceRemovedAsync })
        {
            await close();
            ActWith(Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet());
            Assert.Empty(await WhyAsync(place));
            Assert.Empty((await Send(new GetPremiseNotesQuery(place)))!.Notes);
            ActWith(Permissions.All.ToHashSet()); // the custodian of records
            Assert.Equal([LocationReviewReasons.NoteDue], await WhyAsync(place));
        }

        async Task SourceRemovedAsync()
        {
            await using var db = CreateDb();
            await db.PremiseNotes.IgnoreQueryFilters().ExecuteUpdateAsync(n => n
                .SetProperty(x => x.SourceOwnerType, (string?)null).SetProperty(x => x.SourceOwnerId, (Guid?)null));
        }
    }

    // ---- Who learns what ----

    [Theory]
    [InlineData(RecordRestrictions.Sensitive)]
    [InlineData(RecordRestrictions.Juvenile)]
    [InlineData(RecordRestrictions.Sealed)]
    public async Task A_report_the_caller_may_not_open_brings_no_location(RecordRestrictions restriction)
    {
        Guid recent = await PlaceAsync("100", -96.75), noPoint = await PlaceAsync("300", null), outside = await PlaceAsync("400", -96);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101", "102"));
        await RunWorkerAsync();
        List<Guid> reports = [await ReportAsync(recent), await ReportAsync(noPoint), await ReportAsync(outside)];
        ActWith(Without(Permissions.RestrictedSensitive, Permissions.RestrictedJuvenile, Permissions.RestrictedSealed));
        Assert.Equal(3, (await QueueAsync()).TotalCount);

        await using (var db = CreateDb())
        {
            foreach (var report in reports)
                db.Set<RestrictedRecord>().Add(new RestrictedRecord(report, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, restriction, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Without(Permissions.RestrictedSensitive, Permissions.RestrictedJuvenile, Permissions.RestrictedSealed));
        Assert.Equal((0, 0), ((await QueueAsync()).TotalCount, (await QueueAsync()).Items.Count));
    }

    [Fact]
    public async Task A_deleted_report_or_one_of_another_agency_brings_no_location()
    {
        Guid deleted = await PlaceAsync("100", -96.75), theirs = await PlaceAsync("200", -96.75);
        await Send(new SoftDeleteIncidentCommand(await ReportAsync(deleted)));
        ActAs(UserB, AgencyB);
        await ReportAsync(theirs);
        ActAs(UserA, AgencyA);

        Assert.Empty((await QueueAsync()).Items);
    }

    [Fact]
    public async Task The_queue_and_the_act_are_for_who_may_change_locations()
    {
        var place = await PlaceAsync("100", -96.75);
        var version = (await Send(new GetLocationByIdQuery(place)))!.Version;
        ActWith(Without(Permissions.LocationWrite));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => QueueAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new VerifyLocationCommand(place, version)));
    }

    [Fact]
    public async Task The_queue_is_read_in_pages_by_the_reasons_asked_for_and_each_row_says_all_of_its_own()
    {
        var places = new List<Guid>();
        for (var n = 0; n < 5; n++)
            places.Insert(0, await OnStreetAsync($"{n}th St & K Ave"));
        await ReportAsync(places[1]);

        var second = await Send(new GetLocationReviewQueueQuery([LocationReviewReasons.PossibleIntersection, LocationReviewReasons.NoteDue], 2, 2));
        Assert.Equal((5, 2, places[2], places[3]), (second.TotalCount, second.PageNumber, second.Items[0].Location.Id, second.Items[1].Location.Id));
        var recent = Assert.Single((await QueueAsync(LocationReviewReasons.Unverified)).Items);
        Assert.Equal([LocationReviewReasons.Unverified, LocationReviewReasons.PossibleIntersection], recent.Reasons);
        Assert.Equal((5, 5), ((await Send(new GetLocationReviewQueueQuery(null))).TotalCount, (await Send(new GetLocationReviewQueueQuery([]))).TotalCount));

        await Assert.ThrowsAsync<ValidationException>(() => QueueAsync("Haunted"));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetLocationReviewQueueQuery(PageSize: ListPaging.MaxPageSize + 1)));
    }

    // ---- Verifying ----

    [Fact]
    public async Task Verifying_shows_every_agency_that_it_was_and_when_until_the_place_moves()
    {
        var place = await PlaceAsync("100", -96.75);
        var asked = DateTime.UtcNow;
        var read = (await Send(new GetLocationByIdQuery(place)))!;
        Assert.Equal((LocationVerificationStatuses.Unverified, null), (read.VerificationStatus, read.VerifiedAtUtc));

        await VerifyAsync(place);

        ActAs(UserB, AgencyB);
        var updated = read.UpdatedAtUtc;
        read = (await Send(new GetLocationByIdQuery(place)))!;
        Assert.Equal(LocationVerificationStatuses.Verified, read.VerificationStatus);
        Assert.InRange(read.VerifiedAtUtc!.Value, asked, DateTime.UtcNow);
        // Nor does the last change to the place say who: it is still the one before, and once somebody has changed it, theirs.
        Assert.Equal((null, updated), (read.ModifiedBy, read.UpdatedAtUtc));
        await Send(Versioned(new SaveLocationCommand(place, LocationKinds.Address, "Main St", "Plano", "100", Zip: "75074", PlaceNames: ["Corner store"])));
        ActAs(UserA, AgencyA);
        await VerifyAsync(place);
        Assert.Equal(UserB, (await Send(new GetLocationByIdQuery(place)))!.ModifiedBy);
        ActAs(UserB, AgencyB);

        await Send(Versioned(new SaveLocationCommand(place, LocationKinds.Address, "Main St", "Plano", "102", Zip: "75074")));
        read = (await Send(new GetLocationByIdQuery(place)))!;
        Assert.Equal((LocationVerificationStatuses.Unverified, null), (read.VerificationStatus, read.VerifiedAtUtc));
    }

    [Fact]
    public async Task What_somebody_changed_since_or_is_changing_now_is_not_what_was_checked()
    {
        var place = await PlaceAsync("100", -96.75);
        var before = (await Send(new GetLocationByIdQuery(place)))!.Version;
        await Assert.ThrowsAsync<ValidationException>(() => Send(new VerifyLocationCommand(place, null)));

        await Send(Versioned(new SaveLocationCommand(place, LocationKinds.Address, "Main St", "Plano", "102", Zip: "75074")));
        await Assert.ThrowsAnyAsync<RecordVersionConflictException>(() => Send(new VerifyLocationCommand(place, before)));

        ActAs(UserB, AgencyB);
        await Send(new AcquireLocationLockCommand(place));
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAnyAsync<DomainException>(() => VerifyAsync(place));
        Assert.Equal(LocationVerificationStatuses.Unverified, (await Send(new GetLocationByIdQuery(place)))!.VerificationStatus);

        // One that is not there, or no longer is.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new VerifyLocationCommand(Guid.NewGuid(), before)));
        var deleted = await PlaceAsync("200", -96.75);
        var version = (await Send(new GetLocationByIdQuery(deleted)))!.Version;
        await ReportAsync(deleted);
        await Send(new SoftDeleteLocationCommand(deleted));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new VerifyLocationCommand(deleted, version)));
        Assert.DoesNotContain(deleted, (await QueueAsync()).Items.Select(i => i.Location.Id));
    }

    /// <summary>Who may not see a protected person's name is given another version of the place, by the queue as by its own page, and verifies it with that.</summary>
    [Fact]
    public async Task A_place_with_a_hidden_name_is_verified_as_it_is_shown_and_keeps_the_name()
    {
        ActWith(Holder);
        var place = await PlaceAsync("100", -96.75);
        await Send(Versioned(new SaveLocationCommand(place, LocationKinds.Address, "Main St", "Plano", "100", Zip: "75074", Comments: "Ask Alma Quellinger")));
        var victim = await CreateNameAsync("Quellinger", "Alma", new DateTime(1980, 6, 1));
        await Send(new AcquireNameLockCommand(victim));
        await Send(new SaveNameAddressCommand(victim, null, place, null, null, null));
        await Send(new ReleaseNameLockCommand(victim));
        var incident = await ReportAsync(place);
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var recorded = Assert.Single((await QueueAsync()).Items).Location;

        ActWith(Without(Permissions.RecordsPseudonym));
        var shown = Assert.Single((await QueueAsync()).Items).Location;
        Assert.Equal(("Ask Alma Quellinger", "Ask [Withheld]"), (recorded.Comments, shown.Comments));
        Assert.NotEqual(recorded.Version, shown.Version);
        Assert.Equal((await Send(new GetLocationByIdQuery(place)))!.Version, shown.Version);
        await Assert.ThrowsAnyAsync<RecordVersionConflictException>(() => Send(new VerifyLocationCommand(place, recorded.Version)));
        await Send(new VerifyLocationCommand(place, shown.Version));

        ActWith(Holder);
        var read = (await Send(new GetLocationByIdQuery(place)))!;
        Assert.Equal((LocationVerificationStatuses.Verified, "Ask Alma Quellinger"), (read.VerificationStatus, read.Comments));
    }

    [Fact]
    public async Task A_lock_that_ran_out_is_not_shown_in_the_queue_as_held()
    {
        var place = await PlaceAsync("100", -96.75);
        await ReportAsync(place);
        await Send(new AcquireLocationLockCommand(place));
        var held = Assert.Single((await QueueAsync()).Items).Location;
        Assert.Equal((true, (Guid?)UserA), (held.IsLocked, held.LockedByUserId));

        await using (var db = CreateDb())
            await db.Locations.Where(l => l.Id == place).ExecuteUpdateAsync(s => s.SetProperty(l => l.LockedAtUtc, DateTime.UtcNow.AddDays(-1)));
        var free = Assert.Single((await QueueAsync()).Items).Location;
        Assert.Equal((false, (Guid?)null), (free.IsLocked, free.LockedByUserId));
    }

    // ---- The audit log ----

    private Task<AuditLogQueryResult> LogAsync(AuditLogSearchRequest search) =>
        Send(new GetJurisdictionAuditLogsQuery(search with { FromUtc = DateTime.UtcNow.AddDays(-15), ToUtc = DateTime.UtcNow.AddDays(15), PageSize = 100 }));

    [Fact]
    public async Task The_log_says_who_verified_a_location()
    {
        var place = await PlaceAsync("100", -96.75);
        await VerifyAsync(place);

        // The log of every agency, as with the other changes to a place they share.
        ActAs(UserB, AgencyB);
        var number = (await Send(new GetLocationByIdQuery(place)))!.RecordNumber;
        var row = Assert.Single((await LogAsync(new() { RecordNumber = number, SubjectRecordType = AuditSubjects.Location })).Items, r => r.ActionType == "Verified");
        Assert.Equal((AuditSubjects.Location, UserA, place, "Location verified."), (row.RecordType, row.UserId, row.AggregateId, row.Message));
    }

    /// <summary>A location is in the reader of the queue's own because of a report: that it was listed would tell who reads the log that there is one.</summary>
    [Fact]
    public async Task The_log_says_that_the_queue_was_read_and_not_which_locations_it_listed()
    {
        Guid first = await PlaceAsync("100", -96.75), second = await PlaceAsync("200", -96.75);
        await ReportAsync(first);
        await ReportAsync(second);
        Assert.Equal(2, (await QueueAsync(LocationReviewReasons.Unverified)).TotalCount);
        Assert.Equal(0, (await QueueAsync(LocationReviewReasons.NoteDue)).TotalCount);
        ActWith(Without(Permissions.LocationWrite));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => QueueAsync());
        ActWith(Holder);

        var rows = (await LogAsync(new())).Items.Where(r => r.EventType == nameof(GetLocationReviewQueueQuery)).ToList();
        var read = Assert.Single(rows, r => r.Outcome == AuditOutcomes.Succeeded && r.Payload.Contains(LocationReviewReasons.Unverified));
        Assert.Equal((null, Guid.Empty, null, AuditLogLocationReviews.WithheldMessage), (read.RecordNumber, read.AggregateId, read.NavigationUrl, read.Message));
        // One that listed nothing reads alike, but for what was asked and when.
        var empty = Assert.Single(rows, r => r.Outcome == AuditOutcomes.Succeeded && r.Payload.Contains(LocationReviewReasons.NoteDue));
        Assert.Equal(read with { Id = empty.Id, OccurredOnUtc = empty.OccurredOnUtc, Payload = empty.Payload, CorrelationId = empty.CorrelationId }, empty);
        // One that was refused listed nothing, and says that it was refused.
        Assert.NotEqual(AuditLogLocationReviews.WithheldMessage, Assert.Single(rows, r => r.Outcome != AuditOutcomes.Succeeded).Message);

        await using var db = CreateDb();
        var stored = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Include(r => r.Subjects).SingleAsync(r => r.Id == read.Id);
        Assert.Equal(new[] { first, second }.Order(), stored.Subjects.Select(s => s.RecordId!.Value).Order());

        // Nor does either's number, or the text the row has in the table, find it.
        foreach (var number in stored.Subjects.Select(s => s.RecordNumber))
            Assert.DoesNotContain(read.Id, (await LogAsync(new() { RecordNumber = number })).Items.Select(r => r.Id));
        foreach (var search in new AuditLogSearchRequest[]
        {
            new() { SearchText = stored.Message }, new() { RecordType = AuditSubjects.Location }, new() { SortField = AuditLogSortFields.RecordType },
        })
            Assert.DoesNotContain((await LogAsync(search)).Items, r => r.Id == read.Id || r.Id == empty.Id);
    }

    /// <summary>Among reads of lists alone, where no change to a location offers the type.</summary>
    [Fact]
    public async Task What_the_log_can_be_filtered_by_does_not_say_whether_the_queue_listed_a_location()
    {
        await ReportAsync(await PlaceAsync("100", -96.75));
        // First one that lists a place, then one that lists none.
        Assert.Equal(1, (await QueueAsync(LocationReviewReasons.Unverified)).TotalCount);
        var before = await LogAsync(new() { Category = AuditCategories.Of(AuditKind.List) });
        Assert.Equal(0, (await QueueAsync(LocationReviewReasons.NoteDue)).TotalCount);
        var after = await LogAsync(new() { Category = AuditCategories.Of(AuditKind.List) });

        Assert.Equal((1, 2), (before.TotalCount, after.TotalCount));
        Assert.Empty(before.AvailableRecordTypes);
        Assert.Empty(after.AvailableRecordTypes);
        Assert.Equal(before.AvailableActionTypes, after.AvailableActionTypes);
        Assert.Equal(before.AvailableSeverities, after.AvailableSeverities);
    }
}

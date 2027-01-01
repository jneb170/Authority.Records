using Modules.Records.Application.Abstractions;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Configurations.Commands;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo dataset on a fresh database, through the real host (roadmap 1.1). Each seeding step only logs its
/// failure, so a rule that refuses a step (as report review would refuse opening a report directly) leaves the
/// demo quietly broken. Here a failed step fails the build, and the seeded reports are where review put them.
/// </summary>
public sealed class DemoDatasetSeedTests : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    private readonly SeededHost _host;

    public DemoDatasetSeedTests(SeededHost host) => _host = host;

    [Fact]
    public void Every_seeding_step_succeeds()
    {
        var failures = _host.Logs.Warnings
            .Where(m => m.StartsWith("Demo dataset", StringComparison.Ordinal) || m.StartsWith("Demo seeding", StringComparison.Ordinal))
            .ToList();
        Assert.True(failures.Count == 0, "Demo seeding logged: " + string.Join(" | ", failures));
    }

    [Fact]
    public async Task Seeded_reports_were_approved_and_two_wait_for_review()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var incidents = await db.Incidents.IgnoreQueryFilters().AsNoTracking().ToListAsync();

        Assert.NotEmpty(incidents);
        var opened = incidents.Where(i => i.Status is RecordStatus.Open or RecordStatus.Closed).ToList();
        Assert.NotEmpty(opened);
        Assert.All(opened, i => Assert.Equal(ReviewStatuses.Approved, i.ReviewStatus));
        // Each by somebody who did not write it, before its later edits: nothing on it reads as changed since.
        Assert.All(opened, i =>
        {
            Assert.False(i.ApprovalWasSelf);
            Assert.NotEqual(i.CreatedBy, i.ApprovedByUserId);
            Assert.InRange(i.ApprovedAtUtc!.Value, i.CreatedAt, i.ModifiedAt ?? DateTime.MaxValue);
            var review = Assert.Single(i.Reviews);
            Assert.Equal((i.CreatedBy, i.ApprovedByUserId, i.ApprovedAtUtc), (review.SubmittedByUserId, review.DecidedByUserId, review.DecidedAtUtc));
            Assert.InRange(review.SubmittedAtUtc, i.CreatedAt, i.ApprovedAtUtc.Value);
        });
        var approved = opened.ToDictionary(i => i.Id, i => i.ApprovedAtUtc!.Value);
        Assert.All(await db.IncidentContributors.IgnoreQueryFilters().AsNoTracking().Where(c => approved.Keys.Contains(c.IncidentId)).ToListAsync(),
            c => Assert.True(c.LastChangedAtUtc <= approved[c.IncidentId], $"{c.IncidentId} was changed after its approval."));

        var pending = incidents.Where(i => i.ReviewStatus == ReviewStatuses.Pending).ToList();
        Assert.Equal(2, pending.Count);
        Assert.All(pending, i => Assert.Equal(RecordStatus.Draft, i.Status));
        Assert.All(pending, i => Assert.Equal(i.CreatedBy, Assert.Single(i.Reviews).SubmittedByUserId));
        // The first of them is a crime with its offense named, so it is no "No offense listed yet".
        var first = pending.MinBy(i => i.Reviews.Single().SubmittedAtUtc)!;
        Assert.Equal("26-004590", first.IncidentNum);
        Assert.True(await db.IncidentChargeLinks.IgnoreQueryFilters().AnyAsync(l => l.IncidentId == first.Id));
        Assert.Equal(IncidentOffender.UnknownSequenceNumber, Assert.Single(first.Offenders).SequenceNumber);

        Assert.Contains(incidents, i => i.Status == RecordStatus.Draft && i.ReviewStatus == ReviewStatuses.NotSubmitted);
        // Every opened report has its case, opened by the approval.
        var withCase = await db.Cases.IgnoreQueryFilters().AsNoTracking().Select(c => c.IncidentId).ToListAsync();
        Assert.All(opened, i => Assert.Contains(i.Id, withCase));
    }

    /// <summary>The seeded numbers keep their year, and the crawl finds a report numbered at seeding by its sequence in any later one.</summary>
    [Fact]
    public async Task Reports_numbered_at_seeding_follow_the_seeded_sequence_whatever_the_year()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var numbers = await db.Incidents.IgnoreQueryFilters().AsNoTracking().Select(i => i.IncidentNum).ToListAsync();

        Assert.Contains(numbers, n => n.EndsWith("-004596", StringComparison.Ordinal));
        Assert.DoesNotContain(numbers, n => n.EndsWith("-000001", StringComparison.Ordinal));
    }

    /// <summary>Roadmap 1.12, D3: found by either street, and never listed as an address that may be an intersection.</summary>
    [Fact]
    public async Task The_two_corners_are_seeded_as_intersections_with_their_reports()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var corners = await db.Locations.IgnoreQueryFilters().AsNoTracking().Where(l => l.Kind == LocationKinds.Intersection).ToListAsync();

        Assert.Equal([("14th", "H", "14th St & H Ave, Plano, TX 75074"), ("15th", "K", "15th St & K Ave, Plano, TX 75074")],
            corners.Select(l => (l.StreetAddress, l.CrossStreetName, l.Address)).Order());
        Assert.All(corners, l => Assert.True(l is { StreetTypeId: not null, CrossStreetTypeId: not null, Latitude: not null }));
        Assert.False(await db.Locations.IgnoreQueryFilters().AnyAsync(l => l.StreetAddress.Contains("&")));
        var used = await db.Incidents.IgnoreQueryFilters().AsNoTracking().Select(i => i.LocationId).ToListAsync();
        Assert.All(corners, l => Assert.Contains(l.Id, used));
    }

    [Fact]
    public void Seeded_reports_were_opened_when_they_were_written_not_at_start_up()
    {
        // The reports' approved date (roadmap 1.21, D3) is the first opening: backdated with the reports (issue #99),
        // so the demo's daily activity and blotter are spread over the dataset's weeks, not all on the seed day.
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var incidents = db.Incidents.IgnoreQueryFilters().AsNoTracking().ToList();

        var opened = incidents.Where(i => i.Status is RecordStatus.Open or RecordStatus.Closed).ToList();
        Assert.All(opened, i =>
        {
            Assert.NotNull(i.FirstOpenedAtUtc);
            Assert.True(i.FirstOpenedAtUtc >= i.CreatedAt, $"Incident {i.RecordNumber} opened before it was written.");
            Assert.True(i.ModifiedAt is null || i.FirstOpenedAtUtc <= i.ModifiedAt, $"Incident {i.RecordNumber} opened after its last edit.");
        });
        Assert.True(opened.Select(i => i.FirstOpenedAtUtc!.Value.Date).Distinct().Count() > 1,
            "Every seeded report was opened on the same day.");
        Assert.All(incidents.Where(i => i.Status == RecordStatus.Draft), i => Assert.Null(i.FirstOpenedAtUtc));
    }

    [Fact]
    public async Task Seeded_reports_and_arrests_name_the_demo_officers_and_the_served_warrant_names_its_arrest()
    {
        // Post-MVP item 1, PR 2 (the Records Administrator review's L5): the officers the narratives speak of are accounts of
        // the agency, with their badges, named on the reports and arrests; the burglary warrant was served with arrest 10000.
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var officers = await DemoOfficers.FindAsync(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
        Assert.Equal(["castellano", "chen", "ramirez", "thompson"], officers.Keys.Order());
        var named = await db.OfficersOfRecord.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        var ids = officers.Values.ToHashSet();

        var burglary = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.IncidentNum == "26-004512");
        var reporting = Assert.Single(named, o => o.OwnerId == burglary.Id);
        Assert.Equal((OfficerOfRecordRoles.Reporting, officers["ramirez"], "Jordan Ramirez", "214"),
            (reporting.Role, reporting.UserId!.Value, reporting.Name, reporting.BadgeNumber));
        // The seeded weeks' reports and arrests: the year of history is not written in this host (DemoHistoryTests).
        var weeksIncidents = DemoOfficers.ForIncidents.Where(p => !DemoHistory.IsKey(p.Key)).ToList();
        var weeksArrests = DemoOfficers.ForArrests.Where(p => !DemoHistory.IsKey(p.Key)).ToList();
        // And the family violence report's and the stalking report's, which are no reports of the weeks (DemoFamilyViolence, DemoRelease).
        Assert.Equal(weeksIncidents.Count + 2,
            named.Count(o => o.OwnerType == RestrictableRecordTypes.Incident && o.Role == OfficerOfRecordRoles.Reporting && ids.Contains(o.UserId!.Value)));
        Assert.Equal(weeksIncidents.Sum(p => p.Value.Assisting.Length),
            named.Count(o => o.OwnerType == RestrictableRecordTypes.Incident && o.Role == OfficerOfRecordRoles.Assisting));

        // And three that are none of the weeks': the juvenile's (DemoJuvenileCustody) and the two for the simulated jail (DemoCountyJail).
        Assert.Equal(weeksArrests.Count + 3,
            named.Count(o => o.OwnerType == RestrictableRecordTypes.Arrest && o.Role == OfficerOfRecordRoles.Arresting && ids.Contains(o.UserId!.Value)));
        Assert.Equal(2, named.Count(o => o.OwnerType == RestrictableRecordTypes.Arrest && o.Role == OfficerOfRecordRoles.Transporting));

        var first = await db.Arrests.IgnoreQueryFilters().AsNoTracking().OrderBy(a => a.RecordNumber).FirstAsync();
        Assert.Equal((10000L, true, RecordStatus.Open), (first.RecordNumber, first.IsFinalized, first.Status));
        Assert.Equal(officers["ramirez"],
            Assert.Single(named, o => o.OwnerId == first.Id && o.Role == OfficerOfRecordRoles.Arresting).UserId);
        var served = await db.Warrants.IgnoreQueryFilters().AsNoTracking().Include(w => w.Services)
            .SingleAsync(w => w.WarrantNumber == "W-26-00871");
        var service = Assert.Single(served.Services);
        Assert.Equal((first.Id, DemoOfficers.WarrantServedBy), (service.ArrestId, service.ByText));
    }

    /// <summary>The burglary a visitor is walked through has its whole story: who, what, the arrest, the warrant, the evidence and the filing.</summary>
    [Fact]
    public async Task The_burglary_has_its_whole_story()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var burglary = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.IncidentNum == "26-004512");
        Assert.Equal((10000L, RecordStatus.Open, ReviewStatuses.Approved), (burglary.RecordNumber, burglary.Status, burglary.ReviewStatus));

        var persons = await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && i.OwnerId == burglary.Id)
            .Join(db.Names.IgnoreQueryFilters(), i => i.NameId, n => n.Id, (i, n) => new { i.RoleId, n.LastOrBusinessName })
            .Join(db.PicklistItems.IgnoreQueryFilters(), x => x.RoleId, p => p.Id, (x, p) => new { p.Value, x.LastOrBusinessName })
            .OrderBy(x => x.Value).ToListAsync();
        Assert.Equal([("ReportingParty", "Alvarez"), ("Suspect", "Carter")], persons.Select(p => (p.Value, p.LastOrBusinessName)));
        Assert.Equal(10000L, await db.Arrests.IgnoreQueryFilters().Where(a => a.PrimaryIncidentId == burglary.Id).Select(a => a.RecordNumber).SingleAsync());
        var items = db.PropertyInvolvements.IgnoreQueryFilters()
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && i.OwnerId == burglary.Id).Select(i => i.PropertyItemId);
        Assert.True(await db.EvidenceItems.IgnoreQueryFilters().AnyAsync(e => items.Contains(e.PropertyItemId)));
        var caseId = await db.Cases.IgnoreQueryFilters().Where(c => c.IncidentId == burglary.Id).Select(c => c.Id).SingleAsync();
        var filing = await db.CaseFilings.IgnoreQueryFilters().AsNoTracking().SingleAsync(f => f.CaseId == caseId);
        Assert.Equal(CaseFilings.Filed, filing.Status);

        // In the order it happened, whenever the demo was reset: the report, the prints, the warrant, the arrest, the bag, the filing.
        var arrest = await db.Arrests.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.PrimaryIncidentId == burglary.Id);
        var warrant = await db.Warrants.IgnoreQueryFilters().AsNoTracking().Include(w => w.Services).SingleAsync(w => w.WarrantNumber == "W-26-00871");
        var log = await db.CaseActivities.IgnoreQueryFilters().AsNoTracking().Where(a => a.CaseId == caseId).ToListAsync();
        var caseRecord = await db.Cases.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == caseId);
        var bag = await db.EvidenceItems.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => items.Contains(e.PropertyItemId));
        var bagTaken = await db.EvidenceCustodyEvents.IgnoreQueryFilters().Where(e => e.EvidenceItemId == bag.Id).MinAsync(e => e.OccurredAtUtc);
        DateTime[] steps =
        [
            burglary.CreatedAt, burglary.ApprovedAtUtc!.Value, caseRecord.OpenedAtUtc, caseRecord.AssignedAtUtc!.Value,
            log.Single(a => a.TypeCode == "LabSubmission").PerformedOnUtc, log.Single(a => a.TypeCode == "ArrestWarrant").PerformedOnUtc,
            arrest.ArrestedAtUtc!.Value, bagTaken, filing.FiledAtUtc!.Value,
        ];
        Assert.Equal(steps.Order(), steps);
        Assert.Equal(arrest.ArrestedAtUtc, Assert.Single(warrant.Services).ServedAtUtc);
        // The warrant, the custody record and the case's log say the same of when it was signed.
        var custody = await db.ArrestCustodies.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.ArrestId == arrest.Id);
        Assert.Equal(DemoBurglary.WarrantSignedUtc(arrest.ArrestedAtUtc.Value), custody.ProbableCauseAtUtc);
        Assert.Equal(custody.ProbableCauseAtUtc, log.Single(a => a.TypeCode == "ArrestWarrant").PerformedOnUtc);
        Assert.Equal(DemoBurglary.LocalDate(custody.ProbableCauseAtUtc!.Value), warrant.IssuedOn);
        Assert.True(caseRecord.StatusChangedAtUtc > arrest.ArrestedAtUtc);
    }

    /// <summary>
    /// The story's times at every half hour the demo may be seeded at, in winter and in summer: reported at 0640, the case assigned within
    /// seven hours, then the prints, the warrant, the arrest and the magistrate, who sees him within the two days a felony allows.
    /// </summary>
    [Theory]
    [InlineData("2026-01-14T00:00:00Z")]
    [InlineData("2026-07-15T00:00:00Z")]
    public void The_burglarys_times_are_in_order_at_every_hour_of_seeding(string firstUtc)
    {
        var first = DateTime.Parse(firstUtc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);
        for (var half = 0; half < 48; half++)
        {
            var now = first.AddMinutes(30 * half);
            var assigned = DemoBurglary.LocalDate(now - DemoBurglary.OccurredAgo).ToDateTime(new TimeOnly(13, 40));
            var arrested = now - DemoBurglary.ArrestedAgo;
            DateTime[] steps =
            [
                TimeZoneInfo.ConvertTimeToUtc(assigned, DemoBurglary.Zone), DemoBurglary.LabMatchUtc(arrested), DemoBurglary.WarrantSignedUtc(arrested),
                arrested, DemoBurglary.SeenByMagistrateUtc(arrested), now,
            ];
            Assert.Equal(steps.Order(), steps);
            Assert.True(steps[4] - arrested < TimeSpan.FromHours(48), $"Seeded at {now:u}, he waited {steps[4] - arrested}.");
        }
    }

    /// <summary>The possible duplicate names queue has its pair at once, found by the scan the seed asks for.</summary>
    [Fact]
    public async Task One_person_is_entered_twice_for_the_duplicate_names_queue()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var pair = Assert.Single(await db.NameDuplicateCandidates.IgnoreQueryFilters().AsNoTracking().ToListAsync());
        var names = await db.Names.IgnoreQueryFilters().AsNoTracking().Where(n => n.LastOrBusinessName == DemoDuplicateNames.LastName).Select(n => n.Id).ToListAsync();
        Assert.Equal(names.Order(), new[] { pair.FirstNameId, pair.SecondNameId }.Order());
    }

    /// <summary>
    /// Post-MVP item 7: a visitor meets one report with its family violence section begun and the written notice still owed, whenever the demo
    /// was reset. Every other seeded report that waits or is open owes none.
    /// </summary>
    [Fact]
    public async Task One_seeded_draft_owes_the_written_notice_of_its_family_violence_section()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var incidents = await db.Incidents.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        var report = Assert.Single(incidents, i => i.CFSNum == DemoFamilyViolence.Cfs);
        Assert.Equal((RecordStatus.Draft, FamilyViolenceAnswers.Yes), (report.Status, report.FamilyViolenceAnswer));

        var section = await db.IncidentFamilyViolences.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        var entry = section.Entry(report.FamilyViolenceAnswer);
        Assert.False(entry.IsComplete);
        Assert.Equal((true, FamilyViolenceInjuries.Visible, null), (entry.VictimList.Single().BreathingImpeded, entry.VictimList.Single().Injury, entry.VictimList.Single().InjuriesPhotographed));
        // Its victim's relationship and its charge are signs too, so the report needs the section even with the answer taken back.
        Assert.True(FamilyViolenceCall.IsSignaled(report, [], arrestShows: false, StateProfile.Texas));
        Assert.Equal(
            "22.01(b)(2)(B)",
            await (from link in db.IncidentChargeLinks.IgnoreQueryFilters() where link.IncidentId == report.Id
                   join charge in db.Charges.IgnoreQueryFilters() on link.ChargeId equals charge.Id
                   select charge.StatuteCitation).SingleAsync());
        // No other has a sign of any kind (FamilyViolenceCall.IsSignaled): a relationship, a charge by its own statute, or an arrest's mark.
        Assert.All(incidents.Where(i => i.Id != report.Id), i => Assert.False(FamilyViolenceCall.IsSignaled(i, [], arrestShows: false, StateProfile.Texas)));
        var charges = await (from link in db.IncidentChargeLinks.IgnoreQueryFilters() where link.IncidentId != report.Id
                             join charge in db.Charges.IgnoreQueryFilters() on link.ChargeId equals charge.Id
                             select new { charge.State, charge.StatuteCode, charge.StatuteCitation }).ToListAsync();
        Assert.NotEmpty(charges);
        Assert.DoesNotContain(charges, c => FamilyViolenceCall.IsFamilyViolence(new StatuteSection(c.State, c.StatuteCode, c.StatuteCitation)));
        var arrested = await (from link in db.IncidentArrestLinks.IgnoreQueryFilters()
                              join line in db.ArrestChargeLinks.IgnoreQueryFilters() on link.ArrestId equals line.ArrestId
                              join charge in db.Charges.IgnoreQueryFilters() on line.ChargeId equals charge.Id
                              select new { line.FamilyViolence, charge.State, charge.StatuteCode, charge.StatuteCitation }).ToListAsync();
        Assert.NotEmpty(arrested);
        Assert.DoesNotContain(arrested, c => c.FamilyViolence == true
                                             || FamilyViolenceCall.IsFamilyViolence(new StatuteSection(c.State, c.StatuteCode, c.StatuteCitation)));
    }

    [Fact]
    public async Task Seeded_arrests_carry_their_nibrs_arrestee_fields()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var arrests = await db.Arrests.IgnoreQueryFilters().AsNoTracking()
            .Where(a => !a.IsDeleted && a.Status != RecordStatus.Voided)
            .ToListAsync();

        // DE 46 and DE 51 as seeded; the rest from each arrest's own suggestions (roadmap 1.2 PR 8).
        Assert.NotEmpty(arrests);
        Assert.All(arrests, a =>
        {
            Assert.Equal([new NibrsWeapon("01")], a.NibrsArrestee.ArmedWith);
            Assert.Equal("R", a.NibrsArrestee.ResidentStatus);
            Assert.False(a.IsLocked);
        });
        // The rest came from the arrests' own suggestions: the type of arrest, the person's descriptors, and an arrest
        // offense where the charges give one.
        Assert.All(arrests, a => Assert.NotNull(a.NibrsArrestee.Age));
        Assert.Contains(arrests, a => a.NibrsArrestee.TypeOfArrest is not null && a.NibrsArrestee.ArrestOffenseCode is not null);
    }

    /// <summary>
    /// Post-MVP item 5, PR 4: a visitor always meets a clock that runs, whenever the demo was reset. The first arrest, the burglary's, shows
    /// no limit passed; the juvenile's does (<see cref="One_juvenile_is_at_the_processing_office_with_nobody_told_yet"/>).
    /// </summary>
    [Fact]
    public async Task The_seeded_arrests_say_where_each_person_went_with_one_clock_running()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var custody = await db.ArrestCustodies.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(c => c.ArrestId);
        var arrests = await db.Arrests.IgnoreQueryFilters().AsNoTracking().OrderBy(a => a.RecordNumber).Take(4).ToListAsync();
        var texas = new ArrestCustodyLimits(48, 24, 48, 24, 6, ReleaseCountsFromMedicalRelease: true);

        var clocks = arrests.Select((a, i) => ArrestCustodyClocks.For(
            custody[a.Id].Entry, a.ArrestedAtUtc!.Value, felony: i < 2, onWarrant: i == 0, texas, DateTime.UtcNow)).ToList();

        Assert.Equal(
            [ArrestCustodyAnswers.Jail, ArrestCustodyAnswers.Jail, ArrestCustodyAnswers.Jail, ArrestCustodyAnswers.ReleasedWithoutCharges],
            arrests.Select(a => custody[a.Id].Answer));
        // The burglary warrant's: a magistrate saw him the next morning.
        Assert.Equal(ArrestClockState.Met, clocks[0].Single(c => c.Kind == ArrestClockKind.Magistrate).State);
        Assert.DoesNotContain(clocks[0], c => c.State == ArrestClockState.Past);
        // The robbery's, six hours old, for both limits.
        Assert.Equal([ArrestClockState.Running, ArrestClockState.Running], clocks[1].Select(c => c.State));
        Assert.All(clocks[2], c => Assert.Equal(ArrestClockState.Met, c.State));
        Assert.Empty(clocks[3]);
        var jails = await db.PicklistItems.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.PicklistType == PicklistTypes.BookingFacility && !p.IsDeleted).Select(p => p.Id).ToListAsync();
        Assert.Equal(2, jails.Count);
        Assert.All(arrests.Take(3), a => Assert.Contains(custody[a.Id].FacilityId!.Value, jails));
    }

    [Fact]
    public async Task One_juvenile_is_at_the_processing_office_with_nobody_told_yet()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var person = await db.Names.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.LastOrBusinessName == DemoJuvenileCustody.LastName);
        var arrest = await db.Arrests.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.NameId == person.Id);
        // After the four the demo's guides name, and restricted by the person's age.
        Assert.True(arrest.RecordNumber > 10003);
        Assert.Equal(RecordStatus.Open, arrest.Status);
        Assert.Equal(RecordRestrictions.Juvenile, (await db.RestrictedRecords.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.RecordId == arrest.Id)).Flags);

        var custody = (await db.ArrestCustodies.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.ArrestId == arrest.Id)).Entry;
        Assert.Equal(ArrestCustodyAnswers.ProcessingOffice, custody.Answer);
        Assert.Equal(PicklistTypes.JuvenileProcessingOffice,
            (await db.PicklistItems.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == custody.Juvenile!.ProcessingOfficeId)).PicklistType);
        // As it was three hours after the arrest, whenever this runs: the office's and the referral's time runs, and nobody was told in two hours.
        var clocks = JuvenileCustodyClocks.For(custody, arrest.ArrestedAtUtc!.Value, AgencyTimeZone.FromConfigValue(ConfigurationKeys.DefaultTimeZoneId),
            new(6, 1, 2, 10, 3), arrest.ArrestedAtUtc.Value.AddHours(3));
        Assert.Equal(
            [(ArrestClockKind.Processing, ArrestClockState.Running), (ArrestClockKind.ParentTold, ArrestClockState.Past), (ArrestClockKind.Referral, ArrestClockState.Running)],
            clocks.Select(c => (c.Kind, c.State)));
    }

    [Fact]
    public async Task The_stolen_pickup_names_its_vehicle_record_which_holds_its_VIN()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var truck = await db.PropertyItems.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.PropertyDescriptionCode == "37");

        // Roadmap 1.9 D24: the VIN, make and model are the vehicle's, recorded once.
        Assert.NotNull(truck.VehicleId);
        Assert.Null(truck.SerialNumber);
        Assert.Null(truck.Make);
        var vehicle = await db.Vehicles.IgnoreQueryFilters().AsNoTracking().Include(v => v.Plates).SingleAsync(v => v.Id == truck.VehicleId);
        Assert.Equal("1FTEW1E56KFA12345", vehicle.Vin);
        Assert.Null(vehicle.VinWarnings);
        Assert.Equal((2019, "FORD", "F-150", "PK", "WHI"),
            (vehicle.ModelYear!.Value, vehicle.MakeCode, vehicle.Model, vehicle.StyleCode, vehicle.PrimaryColorCode));

        // The vehicle index's own demo seed (1.9 PR 4) finds it by VIN and adds its plate, owner and status.
        Assert.Equal("BXR4518", Assert.Single(vehicle.Plates).Number);
        Assert.Null(vehicle.OwnerAppliedNumber);
        Assert.Null(vehicle.CreatedFromOwnerId);
        Assert.Single(await db.Vehicles.IgnoreQueryFilters().AsNoTracking().Where(v => v.Vin == vehicle.Vin).ToListAsync());
        Assert.Equal(VehiclePersonRoles.RegisteredOwner, Assert.Single(await db.VehiclePersonLinks.IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.VehicleId == vehicle.Id).Select(l => l.Role).ToListAsync()));
        Assert.Single(await db.VehicleStatusEntries.IgnoreQueryFilters().AsNoTracking().Where(e => e.VehicleId == vehicle.Id).ToListAsync());
    }

    /// <summary>A dog and a gate, so a place's notes show one that holds and one that is due for its review (roadmap 1.12 PR 7a).</summary>
    [Fact]
    public async Task Two_places_have_a_hazard_note_and_one_of_them_is_due_for_review()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var notes = await db.PremiseNotes.IgnoreQueryFilters().AsNoTracking()
            .Join(db.Locations.IgnoreQueryFilters(), n => n.LocationId, l => l.Id, (n, l) => new { Note = n, l.CommonPlaceName }).ToListAsync();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal([("AccessCode", "Juniper Gate Storage", true), ("Dog", "Alder Flats Apartments", false)],
            notes.OrderBy(n => n.Note.CategoryCode).Select(n => (n.Note.CategoryCode, n.CommonPlaceName!, PremiseNote.IsDueOn(n.Note.ReviewOn, today))));
        Assert.All(notes, n => Assert.True(n.Note.ReviewOn > PremiseNote.LastLapsedReviewDay(today, ConfigurationKeys.DefaultPremiseNoteLapseDays)));
        // The kinds are on the agency's own list, for a visitor's note.
        Assert.Equal(PicklistDefaults.For(PicklistTypes.PremiseHazard).Count,
            await db.PicklistItems.IgnoreQueryFilters().CountAsync(p => p.PicklistType == PicklistTypes.PremiseHazard));
    }

    [Fact]
    public async Task Vehicles_are_on_the_collision_the_car_break_in_and_the_park_arrest_each_with_its_plate_seen()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var incidents = await db.Incidents.IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.IncidentNum == "26-004377" || i.IncidentNum == "26-004583" || i.IncidentNum == "26-004102")
            .ToDictionaryAsync(i => i.IncidentNum, i => i.Id);
        var onReports = await db.VehicleInvolvements.IgnoreQueryFilters().AsNoTracking().Where(v => !v.IsDeleted).ToListAsync();

        var collision = onReports.Where(v => v.OwnerId == incidents["26-004377"]).OrderBy(v => v.VehicleNumber).ToList();
        Assert.Equal([1, 2], collision.Select(v => v.VehicleNumber));
        Assert.All(collision, v => Assert.NotNull(v.DriverNameId));
        Assert.All(collision, v => Assert.NotNull(v.Damage));
        // Vehicle 1's plate changed before the crash: the report holds the plate seen, the vehicle the ended one too.
        Assert.Equal("KPX2290", collision[0].Snapshot!.PlateNumber);
        Assert.Equal(2, await db.VehiclePlates.IgnoreQueryFilters().CountAsync(p => p.VehicleId == collision[0].VehicleId));

        Assert.Equal("JVB3307", Assert.Single(onReports, v => v.OwnerId == incidents["26-004583"]).Snapshot!.PlateNumber);
        var towed = Assert.Single(onReports, v => v.OwnerId == incidents["26-004102"]);
        Assert.Single(await db.VehicleStatusEntries.IgnoreQueryFilters().AsNoTracking().Where(e => e.VehicleId == towed.VehicleId).ToListAsync());

        // No role is a property loss (D24): the stolen pickup is the vehicle-theft report's property entry only.
        var roleIds = onReports.Select(v => v.RoleId).Distinct().ToList();
        Assert.DoesNotContain(await db.PicklistItems.IgnoreQueryFilters().Where(p => roleIds.Contains(p.Id)).Select(p => p.Value).ToListAsync(),
            VehicleInvolvementRoles.IsPropertyLoss);
        // Nor does a fresh database hold either role, on or off: it gets the defaults after D24, and the
        // SwitchOffRetiredVehicleRoles data step finds nothing there to switch off.
        var roles = await db.PicklistItems.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.PicklistType == PicklistTypes.VehicleInvolvementRole).Select(p => p.Value).ToListAsync();
        Assert.NotEmpty(roles);
        Assert.DoesNotContain(roles, VehicleInvolvementRoles.IsPropertyLoss);
        Assert.Equal(4, onReports.Count);
    }

    [Fact]
    public async Task The_demo_organizations_carry_their_types_one_closed_and_one_left_for_the_review_list()
    {
        // Roadmap 1.13 PR 2, "How the demo keeps working".
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var organizations = await db.Names.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.NameType == NameTypes.Business && (n.OrganizationTypeCode != null || n.LastOrBusinessName == "Cedar Elm Credit Union"))
            .ToDictionaryAsync(n => n.LastOrBusinessName);

        Assert.Equal(
            new Dictionary<string, string?>
            {
                ["Cottonbell Pharmacy"] = OrganizationTypes.Business,
                ["Redbud Corner Store"] = OrganizationTypes.Business,
                ["Harvest Lane Market"] = OrganizationTypes.Business,
                ["Cedar Elm Public Library"] = OrganizationTypes.Government,
                ["Prairie Creek Community Bank"] = OrganizationTypes.FinancialInstitution,
                ["Prairie Creek High School"] = OrganizationTypes.School,
                ["Grace Fellowship Church"] = OrganizationTypes.Religious,
                ["Downtown Plano Video"] = OrganizationTypes.Business,
                ["Cedar Elm Credit Union"] = null,
            }.OrderBy(p => p.Key, StringComparer.Ordinal),
            organizations.Select(p => KeyValuePair.Create(p.Key, p.Value.OrganizationTypeCode)).OrderBy(p => p.Key, StringComparer.Ordinal));

        // One closed store, on a past date; every other one open.
        var closed = Assert.Single(organizations.Values, n => n.ClosedOn is not null);
        Assert.Equal("Downtown Plano Video", closed.LastOrBusinessName);
        Assert.Equal((8, 31), (closed.ClosedOn!.Value.Month, closed.ClosedOn.Value.Day));
        Assert.True(closed.ClosedOn.Value.Year < DateTime.UtcNow.Year);

        // Every seeded place has its point as numbers (roadmap 1.12, D4), so it is on the maps from the first start.
        var places = await db.Locations.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        Assert.NotEmpty(places);
        Assert.All(places, l =>
        {
            Assert.Equal((CoordinateSources.Geocoder, false), (l.CoordinateSource, l.CoordinatesUnreadable));
            Assert.NotNull(GeoCoordinates.Text(l.Latitude, l.Longitude));
            Assert.Null(l.LegacyCoordinatesText);
        });

        // The stores the reports name are at their seeded places.
        foreach (var store in new[] { "Cottonbell Pharmacy", "Redbud Corner Store", "Harvest Lane Market" })
        {
            var premises = organizations[store].PrimaryLocationId;
            Assert.NotNull(premises);
            Assert.Equal(store, await db.Locations.IgnoreQueryFilters().Where(l => l.Id == premises).Select(l => l.CommonPlaceName).SingleAsync());
        }

        // Their reports' business victims link them (roadmap 1.13 PR 6, D17), and read nothing from them.
        foreach (var (number, store) in new[] { ("26-004512", "Cottonbell Pharmacy"), ("26-004588", "Redbud Corner Store"), ("26-004571", "Harvest Lane Market") })
        {
            var incident = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.IncidentNum == number);
            var business = Assert.Single(incident.Victims, v => v.VictimType == "B");
            Assert.Equal(organizations[store].Id, business.NameId);
            Assert.Null(business.Age);
            Assert.Null(business.Sex);
        }

        // The review list's row: no type, and the suggestion a person can accept.
        var reviewRow = await db.NameReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == organizations["Cedar Elm Credit Union"].Id);
        Assert.Equal(OrganizationTypes.FinancialInstitution, reviewRow.ToDto().SuggestedOrganizationType);

        // The pharmacy's legal name and its dated trade name (roadmap 1.13 PR 3a, D6), of the agency's alias types.
        var pharmacy = organizations["Cottonbell Pharmacy"].Id;
        var otherNames = await db.Names.IgnoreQueryFilters().AsNoTracking().Where(n => n.Id == pharmacy).SelectMany(n => n.Aliases)
            .Join(db.PicklistItems.IgnoreQueryFilters(), a => a.AliasTypeId, t => (Guid?)t.Id, (a, t) => new { t.Value, a.LastOrBusinessName, a.FromDate, a.ToDate })
            .ToListAsync();
        Assert.Equal(
            new[] { (AliasTypes.LegalName, "Cottonbell Pharmacy Co.", (DateTime?)null, (DateTime?)null), (AliasTypes.TradeName, "Cottonbell Drugs", new DateTime(2012, 4, 1), null) },
            otherNames.Select(a => (a.Value, a.LastOrBusinessName, a.FromDate, a.ToDate)).OrderBy(a => a.Value, StringComparer.Ordinal));

        // Its key holder, reviewed today, and its emergency contact, recorded fourteen months ago and so due for review under
        // the default twelve months (roadmap 1.13 PR 4, D11, D13), each a person of the index.
        var contacts = await db.Names.IgnoreQueryFilters().AsNoTracking().Where(n => n.Id == pharmacy).SelectMany(n => n.OrganizationContacts)
            .Join(db.Names.IgnoreQueryFilters(), c => c.ContactNameId, p => p.Id,
                (c, p) => new { c.RoleCode, c.ReviewedOn, c.RecordedAtUtc, c.RemovedAtUtc, p.NameType, p.LastOrBusinessName })
            .ToListAsync();
        Assert.Equal(
            new[] { (OrganizationContactRoles.EmergencyContact, "Hutchins"), (OrganizationContactRoles.KeyHolder, "Ybarra") },
            contacts.Select(c => (c.RoleCode, c.LastOrBusinessName)).OrderBy(c => c.RoleCode, StringComparer.Ordinal));
        Assert.All(contacts, c => Assert.Equal((NameTypes.Person, (DateTime?)null), (c.NameType, c.RemovedAtUtc)));
        var keyHolder = contacts.Single(c => c.RoleCode == OrganizationContactRoles.KeyHolder);
        var emergency = contacts.Single(c => c.RoleCode == OrganizationContactRoles.EmergencyContact);
        Assert.NotNull(keyHolder.ReviewedOn);
        Assert.Null(emergency.ReviewedOn);
        Assert.True(emergency.RecordedAtUtc < DateTime.UtcNow.AddMonths(-13));
    }

    /// <summary>Roadmap 1.12 PR 5b: every seeded place falls where its story has it, and one block changed beats ten days ago.</summary>
    [Fact]
    public async Task Two_districts_and_four_beats_hold_every_seeded_place_but_one()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var layers = await db.AreaLayers.IgnoreQueryFilters().AsNoTracking().OrderBy(l => l.Name).ToListAsync();
        Assert.Equal([("Beat", "Patrol beats"), ("District", "Patrol districts")], layers.Select(l => (l.Kind, l.Name)));
        Assert.Equal(layers[1].Id, layers[0].ParentLayerId);
        var beats = await db.AreaLayerVersions.IgnoreQueryFilters().AsNoTracking().Where(v => v.LayerId == layers[0].Id).OrderBy(v => v.EffectiveOn).ToListAsync();
        Assert.Equal(20, beats[1].EffectiveOn.DayNumber - beats[0].EffectiveOn.DayNumber);

        var (before, now) = (await BeatsOfPlacesAsync(beats[0].Id), await BeatsOfPlacesAsync(beats[1].Id));

        Assert.Equal(["11", "12", "21", "22"], now.Values.OfType<string>().Distinct().Order());
        Assert.Equal(["Juniper Gate Storage"], now.Where(p => p.Value is null).Select(p => p.Key));
        Assert.Equal(["Marlow Court Apartments", "The Brass Finch Pub"], now.Where(p => p.Value != before[p.Key]).Select(p => p.Key).Order());
        Assert.Equal(("22", "21"), (before["The Brass Finch Pub"], now["The Brass Finch Pub"]));

        async Task<Dictionary<string, string?>> BeatsOfPlacesAsync(Guid versionId)
        {
            var areas = (await db.Areas.IgnoreQueryFilters().AsNoTracking().Where(a => a.VersionId == versionId).ToListAsync())
                .Select(a => new AreaWithShape(a.Code, AreaShape.Parse(a.GeometryJson!))).ToList();
            var places = await db.Locations.IgnoreQueryFilters().AsNoTracking()
                .Where(l => l.CommonPlaceName != null && l.Latitude != null)
                .Select(l => new { l.CommonPlaceName, l.Latitude, l.Longitude }).ToListAsync();
            return places.GroupBy(l => l.CommonPlaceName!).ToDictionary(g => g.Key, 
                g => AreaAssigner.Assign(new(Guid.Empty, null, null, null, null, g.First().Latitude, g.First().Longitude), [], areas).AreaCode);
        }
    }

    [Fact]
    public async Task Six_protection_orders_are_seeded_one_of_each_kind_a_reader_meets()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orders = await db.ProtectionOrders.IgnoreQueryFilters().AsNoTracking().ToListAsync();

        Assert.Equal(6, orders.Count);
        Assert.Single(orders, o => o.StandingTermination() is not null);
        Assert.Single(orders, o => o.LatestCustodyNotice() is not null);
        Assert.Single(orders, o => o.ExpiryKind == Modules.Records.Domain.ProtectionOrders.ProtectionOrderExpiryKind.NotStated);
        Assert.Contains(orders, o => o.ServiceState() == Modules.Records.Domain.ProtectionOrders.ProtectionOrderServiceState.NotServed);
        Assert.All(orders, o => Assert.False(o.HasConfidentialDetails()));
    }

    [Fact]
    public async Task The_stop_sign_citation_carries_its_three_traffic_charges_from_the_catalog_with_their_statutes()
    {
        // Post-MVP item 8: the seed's Class C traffic rows. A charge name missing from the catalog is only logged (and
        // fails Every_seeding_step_succeeds); this pins which rows the stop links and the statutes they cite.
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var citationId = await db.Citations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Description.StartsWith("Traffic stop for a stop sign violation"))
            .Select(c => c.Id)
            .SingleAsync();
        var charges = await (
            from link in db.CitationChargeLinks.IgnoreQueryFilters().AsNoTracking()
            join charge in db.Charges.IgnoreQueryFilters().AsNoTracking() on link.ChargeId equals charge.Id
            where link.CitationId == citationId
            select charge.OffenseName + " " + charge.StatuteCode + " " + charge.StatuteCitation)
            .ToListAsync();

        Assert.Equal(
            new[] { "Driving Without License TRC 521.021", "No Insurance (FMFR) TRC 601.191", "Ran Stop Sign TRC 544.010" },
            charges.Order(StringComparer.Ordinal));

        // The section the officer typed uses the same code as the catalog (TRC; on the DPS list TC is the Tax Code).
        var typed = await db.CitationOffenseDetails.IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.CitationId == citationId)
            .Select(d => d.ViolationSection)
            .SingleAsync();
        Assert.Equal("TRC 544.010; TRC 521.021; TRC 601.191", typed);
    }

    [Fact]
    public async Task Nine_warrants_are_seeded_one_of_each_case_a_reader_meets()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var warrants = await db.Warrants.IgnoreQueryFilters().AsNoTracking().ToListAsync();

        Assert.Equal(9, warrants.Count);
        Assert.Single(warrants, w => w.IsSealed);
        Assert.Single(warrants, w => w.StandingLocate() is not null);
        Assert.Single(warrants, w => w.WarrantStatus == Modules.Records.Domain.Warrants.WarrantStatus.Recalled);
        Assert.Single(warrants, w => w.StateClearPending());
        Assert.Single(warrants, w => w.StateFileOwner == Modules.Records.Domain.Warrants.WarrantStateFileOwner.OtherAgency);
        Assert.Equal(2, warrants.Count(w => w.WarrantStatus == Modules.Records.Domain.Warrants.WarrantStatus.Served));
        Assert.DoesNotContain(_host.Logs.Warnings, w => w.Contains("warrant", StringComparison.OrdinalIgnoreCase));

        // Switched on for the demo agency since its React screens (PR 5; DemoModules.WithoutScreens no longer lists it). A
        // module never switched off may have no row: no row is on.
        var module = await db.AgencyModules.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(m => m.AgencyId == warrants[0].AgencyId && m.ModuleKey == ModuleCatalog.Warrants);
        Assert.True(module?.IsEnabled ?? true);
    }

    [Fact]
    public async Task Six_field_contacts_are_seeded_one_of_each_case_a_reader_meets()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contacts = await db.FieldContacts.IgnoreQueryFilters().AsNoTracking().ToListAsync();

        Assert.Equal(6, contacts.Count);
        Assert.All(contacts, c => Assert.Equal(FieldContactStatus.Submitted, c.ContactStatus));
        Assert.All(contacts, c => Assert.False(c.IsLocked));
        var detention = Assert.Single(contacts, c => c.Kind == FieldContactKind.Detention);
        Assert.Equal(2, detention.Persons.Count);
        Assert.Contains(detention.Actions, a => a.Basis is not null);

        // The stop is the one the stop sign citation was written on: its driver, its place, linked to it, before it was issued.
        var stop = Assert.Single(contacts, c => c.Kind == FieldContactKind.MotorVehicleStop);
        var link = Assert.Single(stop.Links);
        var citation = await db.Citations.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == link.RecordId);
        Assert.Equal((InvolvementOwnerTypes.Citation, citation.DefendantNameId, citation.LocationId),
            (link.RecordType, Assert.Single(stop.Persons).NameId, stop.LocationId));
        Assert.True(stop.ContactedAtUtc < citation.IssuedAtUtc);
        // Its stop data is complete, and it is the only seeded citation that says it came from a stop, so none is shown as missing its data.
        Assert.Equal(("Citation", true), (stop.StopData!.Result, citation.FromMotorVehicleStop));
        Assert.Equal(citation.Id, Assert.Single(await db.Citations.IgnoreQueryFilters().AsNoTracking().Where(c => c.FromMotorVehicleStop == true).ToListAsync()).Id);

        // Each was submitted by its reporting officer (whose it is, with whoever seeded it), and its row is there to be listed.
        var officers = await db.OfficersOfRecord.IgnoreQueryFilters().AsNoTracking().Where(o => o.OwnerType == RestrictableRecordTypes.FieldContact).ToListAsync();
        Assert.All(contacts, c => Assert.Equal(c.SubmittedByUserId, Assert.Single(officers, o => o.OwnerId == c.Id).UserId));
        Assert.Equal(contacts.Select(c => c.Id).Order(), (await db.FieldContactReadModels.IgnoreQueryFilters().AsNoTracking().Select(c => c.Id).ToListAsync()).Order());

        // The teenager's is restricted though nobody knows who it was, and it alone.
        var restricted = await db.RestrictedRecords.IgnoreQueryFilters().AsNoTracking().Where(r => r.RecordType == RestrictableRecordTypes.FieldContact).ToListAsync();
        Assert.Equal(RecordRestrictions.Juvenile, Assert.Single(restricted).Flags);
        Assert.Equal(15, contacts.Single(c => c.Id == restricted[0].RecordId).Persons.Single().EstimatedAgeHigh);

        // Two are past the default period (roadmap 1.17 PR 6a), entered last; the records clerk keeps the second of them.
        var cutoffs = new FieldContactRetention(ConfigurationKeys.DefaultFieldContactRetentionMonths, ConfigurationKeys.DefaultFieldContactJuvenileRetentionMonths,
            AgencyTimeZone.FromConfigValue(ConfigurationKeys.DefaultTimeZoneId)).At(DateTime.UtcNow);
        var past = contacts.Where(c => cutoffs.IsPast(c.ContactedAtUtc, juvenile: false)).OrderBy(c => c.RecordNumber).ToList();
        Assert.Equal(contacts.OrderBy(c => c.RecordNumber).TakeLast(2).Select(c => c.Id), past.Select(c => c.Id));
        var hold = Assert.Single(await db.FieldContactHolds.IgnoreQueryFilters().AsNoTracking().ToListAsync());
        Assert.Equal((past[1].Id, true), (hold.FieldContactId, hold.IsInForce(cutoffs.Today)));

        // A visitor (a Supervisor) may open the retention queue they are on, which the role's defaults do not let it (PR 8b).
        Assert.DoesNotContain(Permissions.FieldContactManage, RolePermissions.For(RoleNames.Supervisor));
        var supervisor = await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(r => r.AgencyId == past[0].AgencyId && r.RoleName == RoleNames.Supervisor);
        Assert.Contains(Permissions.FieldContactManage, supervisor.EffectivePermissions(RolePermissions.For(RoleNames.Supervisor).ToArray()));
    }

    /// <summary>
    /// Roadmap 3.11 PR 6: the demo region has one default and one lock, which its agency then has, each change in the log
    /// every agency of the region reads. A second start changes nothing, and a value taken away since stays away.
    /// </summary>
    [Fact]
    public async Task The_region_has_a_default_and_a_lock_set_once()
    {
        const string limit = ConfigurationKeys.SessionAbsoluteLimitHours, closeRule = ConfigurationKeys.MustCloseAllArrests;
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var region = (await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Jurisdictions.AsNoTracking()
            .SingleAsync(j => j.Code == DemoUserDefaults.JurisdictionCode)).Id;

        var rows = await Held(db);
        Assert.Equal(("10", false), (rows.Current(limit)!.Value, rows.Current(limit)!.Locked));
        Assert.Equal(("Off", true), (rows.Current(closeRule)!.Value, rows.Current(closeRule)!.Locked));
        Assert.All(DemoRegion.Settings, s => Assert.Null(SettingsCatalog.Get(s.Key).Validate(s.Value)));

        var agencyId = await db.Incidents.IgnoreQueryFilters().Where(i => i.JurisdictionId == region).Select(i => i.AgencyId).FirstAsync();
        var agency = (await AgencySettings.ReadAgenciesAsync(db, [agencyId], [limit, closeRule], anyJurisdiction: true, CancellationToken.None))
            .For(region, agencyId);
        Assert.Equal(new SettingInUse("10", SettingSource.Region), agency.InUse(SettingsCatalog.Get(limit)));
        Assert.Equal(new SettingInUse("Off", SettingSource.Region), agency.InUse(SettingsCatalog.Get(closeRule)));
        Assert.Equal(2, await ChangeRows());

        rows.Set(limit, null, locked: false, Guid.NewGuid());
        await rows.SaveAsync(CancellationToken.None);
        try
        {
            await DemoSeeder.SeedAsync(_host.Services, scope.ServiceProvider.GetRequiredService<ILogger<DemoDatasetSeedTests>>());

            using var after = _host.Services.CreateScope();
            var kept = await Held(after.ServiceProvider.GetRequiredService<AppDbContext>());
            Assert.Null(kept.Current(limit));
            Assert.True(kept.Current(closeRule)!.Locked);
            Assert.Equal(2, await ChangeRows());
        }
        finally
        {
            rows.Set(limit, "10", locked: false, Guid.NewGuid());
            await rows.SaveAsync(CancellationToken.None);
        }

        Task<RegionSettingRows> Held(AppDbContext context) =>
            RegionSettingRows.LoadAsync(context, region, [limit, closeRule], CancellationToken.None);
        Task<int> ChangeRows() => db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .CountAsync(a => a.JurisdictionId == region && a.AgencyId == null && a.EventType == "RegionSettingChanged");
    }

    /// <summary>
    /// A database from when the demo was Riverbend: the places still at their old points move to downtown Plano, with the point as numbers
    /// (roadmap 1.12), whether theirs was read into numbers before or is still text. What the seed says nothing of stays, and a location
    /// that is anywhere else is left alone.
    /// </summary>
    [Fact]
    public async Task A_place_still_at_its_old_point_moves_to_its_current_one_and_keeps_what_the_seed_does_not_say()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var before = await Places(db);
        var (asText, asNumbers) = (before["Cedar Elm Library"], before["Juniper Gate Storage"]);
        // Before roadmap 1.12 an intersection was one street text.
        var corner = await db.Locations.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.StreetAddress == "15th" && l.CrossStreetName == "K");
        await db.Locations.IgnoreQueryFilters().Where(l => l.Id == corner.Id).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Kind, LocationKinds.Address).SetProperty(l => l.StreetAddress, "Main St & 5th St").SetProperty(l => l.City, "Riverbend")
            .SetProperty(l => l.StreetTypeId, (Guid?)null).SetProperty(l => l.CrossStreetName, (string?)null).SetProperty(l => l.CrossStreetTypeId, (Guid?)null)
            .SetProperty(l => l.Latitude, 30.0668).SetProperty(l => l.Longitude, -97.9405));

        await db.Locations.IgnoreQueryFilters().Where(l => l.Id == asText.Id).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.StreetAddress, "Riverbend").SetProperty(l => l.City, "Riverbend")
            .SetProperty(l => l.County, "Hays").SetProperty(l => l.PlaceDescription, "Behind the water tower")
            .SetProperty(l => l.LegacyCoordinatesText, "30.0651,-97.9377").SetProperty(l => l.CoordinateSource, (string?)null)
            .SetProperty(l => l.Latitude, (double?)null).SetProperty(l => l.Longitude, (double?)null));
        await db.Locations.IgnoreQueryFilters().Where(l => l.Id == asNumbers.Id).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.City, "Riverbend")
            .SetProperty(l => l.CoordinateSource, CoordinateSources.Legacy)
            .SetProperty(l => l.Latitude, 30.0782).SetProperty(l => l.Longitude, -97.9611));

        await DemoSeeder.SeedAsync(_host.Services, scope.ServiceProvider.GetRequiredService<ILogger<DemoDatasetSeedTests>>());

        using var after = _host.Services.CreateScope();
        var now = await Places(after.ServiceProvider.GetRequiredService<AppDbContext>());
        foreach (var was in new[] { asText, asNumbers })
        {
            var moved = now.Values.Single(l => l.Id == was.Id);
            Assert.Equal((was.StreetAddress, was.City, (string?)null), (moved.StreetAddress, moved.City, moved.LegacyCoordinatesText));
            Assert.Equal((was.Latitude, was.Longitude, CoordinateSources.Geocoder), (moved.Latitude, moved.Longitude, moved.CoordinateSource));
            Assert.Null(moved.LockedByUserId);
        }
        await using (var context = after.ServiceProvider.GetRequiredService<AppDbContext>())
        {
            var moved = await context.Locations.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == corner.Id);
            Assert.Equal((corner.Kind, corner.StreetAddress, corner.StreetTypeId, corner.CrossStreetName, corner.CrossStreetTypeId, corner.Address),
                (moved.Kind, moved.StreetAddress, moved.StreetTypeId, moved.CrossStreetName, moved.CrossStreetTypeId, moved.Address));
        }
        Assert.Equal(("Hays", "Behind the water tower"), (now["Cedar Elm Library"].County, now["Cedar Elm Library"].PlaceDescription));
        Assert.Equal(before["Cottonbell Pharmacy"].ContentVersion, now["Cottonbell Pharmacy"].ContentVersion);

        static async Task<Dictionary<string, Location>> Places(AppDbContext context) =>
            await context.Locations.IgnoreQueryFilters().AsNoTracking()
                .Where(l => l.CommonPlaceName == "Cedar Elm Library" || l.CommonPlaceName == "Juniper Gate Storage" || l.CommonPlaceName == "Cottonbell Pharmacy")
                .ToDictionaryAsync(l => l.CommonPlaceName!);
    }

    /// <summary>The real host with the demo seeder on, capturing warnings.</summary>
    public class SeededHost : ApiTestHost
    {
        public CapturingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        }
    }

    public sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _warnings = new();

        public IReadOnlyCollection<string> Warnings => _warnings.ToArray();

        public ILogger CreateLogger(string categoryName) => new Logger(_warnings);

        public void Dispose() { }

        private sealed class Logger(ConcurrentQueue<string> warnings) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Warning)
                    warnings.Enqueue(formatter(state, exception) + (exception is null ? string.Empty : $" ({exception.GetType().Name}: {exception.Message})"));
            }
        }
    }
}

using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// The report fact projections (roadmap 1.21 PR 3, <c>Documents/specs/1.21-reports.md</c>, D3, D10, D33 and D34) through
/// the real pipeline on SQLite: the projector and the worker's fill write the same rows; dates in the record's and the
/// agency's zones; what is queued rather than built; the refresh; readiness; and visibility by the lists' own rule.
/// </summary>
public sealed class ReportFactsFlowTests : MasterIndexHarness
{
    private static readonly DateTime ArrestedAt = new(2026, 6, 16, 10, 0, 0);
    private static readonly TimeZoneInfo Central = AgencyTimeZone.FromConfigValue("America/Chicago");
    private static readonly TimeZoneInfo Mountain = AgencyTimeZone.FromConfigValue("America/Denver");
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);

    // ---------------------------------------------------------------------------------------------
    // The projector and the rebuild
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_projector_and_the_worker_fill_write_the_same_rows_after_every_event()
    {
        var agency = await AgencyWithEverythingAsync();
        var survivor = await CreateNameAsync("FACTS", "KEPT", new DateTime(1980, 1, 1));
        var retired = await CreateNameAsync("FACTS", "GONE", new DateTime(1980, 1, 1));
        var mergedArrest = await ArrestAsync(retired, "AR-26-900", open: true, agency.IncidentId);

        // Events the projector builds in the save: a case activity; and those it only queues: a name merge, a charge
        // catalog change and a location correction. The worker works the queue off.
        await Send(new LogCaseActivityCommand(agency.CaseId, "Canvass", DateTime.UtcNow.AddHours(-2), "Canvassed the block."));
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));
        await ChangeChargeMappingAsync(agency.ChargeId, "120");
        await CorrectLocationAsync(agency.LocationId, zip: "78799");
        await RunWorkerAsync();

        await using (var db = CreateDb())
        {
            var arrest = await db.ArrestFacts.IgnoreQueryFilters().SingleAsync(f => f.ArrestId == mergedArrest);
            Assert.Equal(survivor, arrest.PersonNameId);
            Assert.Equal("120", (await db.ArrestChargeFacts.IgnoreQueryFilters().SingleAsync(f => f.ArrestId == agency.ArrestId)).NibrsCode);
            Assert.Equal("78799", (await db.IncidentFacts.IgnoreQueryFilters().SingleAsync(f => f.IncidentId == agency.IncidentId)).AreaZip);
            Assert.NotNull((await db.CaseFacts.IgnoreQueryFilters().SingleAsync(f => f.CaseId == agency.CaseId)).LastActivityDate);
        }

        var projected = await SnapshotAsync();
        await WipeFactsAsync();
        var pass = await RunWorkerAsync();
        var rebuilt = await SnapshotAsync();

        Assert.True(pass.FirstFillsStarted >= 1);
        Assert.Empty(pass.Failures);
        projected.AssertSameAs(rebuilt);
        Assert.NotEmpty(rebuilt.Incidents);
        Assert.NotEmpty(rebuilt.Offenses);
        Assert.NotEmpty(rebuilt.Victims);
        Assert.NotEmpty(rebuilt.Arrests);
        Assert.NotEmpty(rebuilt.ArrestCharges);
        Assert.NotEmpty(rebuilt.Citations);
        Assert.NotEmpty(rebuilt.Clearances);
        Assert.NotEmpty(rebuilt.Cases);
    }

    [Fact]
    public async Task A_draft_has_no_facts_opening_adds_them_and_voiding_removes_them_and_the_cases()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        await using (var db = CreateDb())
            Assert.False(await db.IncidentFacts.AnyAsync(f => f.IncidentId == incidentId));

        var before = DateTime.UtcNow;
        await OpenAsync(incidentId);
        var caseId = await Send(new OpenCaseCommand(incidentId));
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            Assert.NotNull(incident.FirstOpenedAtUtc);
            Assert.InRange(incident.FirstOpenedAtUtc!.Value, before.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
            var fact = await db.IncidentFacts.SingleAsync(f => f.IncidentId == incidentId);
            Assert.Equal("Open", fact.Status);
            Assert.Equal(LocalDate(incident.FirstOpenedAtUtc!.Value, Central), fact.ApprovedDate);
            Assert.Equal(LocalDate(incident.CreatedAt, Central), fact.EnteredDate);
            Assert.True(await db.CaseFacts.AnyAsync(f => f.CaseId == caseId));
        }

        await Send(new VoidIncidentCommand(incidentId, "Duplicate report."));
        await using (var db = CreateDb())
        {
            Assert.False(await db.IncidentFacts.AnyAsync(f => f.IncidentId == incidentId));
            Assert.False(await db.CaseFacts.AnyAsync(f => f.CaseId == caseId));
        }
    }

    [Fact]
    public async Task An_arrest_opened_after_it_was_linked_clears_the_incident_from_its_own_date()
    {
        var incidentId = await CreateIncidentAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("LINKED", "LATER"), "AR-26-100", open: false, incidentId);
        await using (var db = CreateDb())
        {
            Assert.False(await db.ClearanceFacts.AnyAsync(f => f.IncidentId == incidentId));
            Assert.False(await db.ArrestFacts.AnyAsync(f => f.ArrestId == arrestId));
        }

        await OpenArrestAsync(arrestId);

        await using (var check = CreateDb())
        {
            var clearance = await check.ClearanceFacts.SingleAsync(f => f.IncidentId == incidentId);
            Assert.Equal((arrestId, ReportFactRecordTypes.Arrest), (clearance.SourceId, clearance.SourceType));
            Assert.Equal(DateOnly.FromDateTime(ArrestedAt), clearance.ClearedDate);
        }
    }

    [Fact]
    public async Task After_every_event_the_projector_handles_the_rows_are_what_a_rebuild_writes()
    {
        var agency = await AgencyWithEverythingAsync();
        await AssertRowsAreTheRebuildsAsync("the fixture");

        // An incident with no case, so its exceptional clearance is changed directly.
        var plain = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(plain, null, "13B", Assault));
        await OpenAsync(plain);
        await AssertRowsAreTheRebuildsAsync("an incident opened");

        await Send(new SetExceptionalClearanceCommand(plain, "B", new DateOnly(2026, 6, 20), true, "The district attorney declined."));
        await AssertRowsAreTheRebuildsAsync("an exceptional clearance set");
        await using (var db = CreateDb())
        {
            var fact = await db.IncidentFacts.SingleAsync(f => f.IncidentId == plain);
            Assert.Equal(("B", new DateOnly(2026, 6, 20)), (fact.ExceptionalClearance, fact.ExceptionalClearanceDate));
        }
        await Send(new RemoveExceptionalClearanceCommand(plain, "Entered in error."));
        await AssertRowsAreTheRebuildsAsync("an exceptional clearance removed");

        // NIBRS edits under the editor's lock: an unfounded offense and the Texas family violence override.
        await Send(new AcquireIncidentLockCommand(plain));
        await Send(new SaveIncidentOffenseCommand(plain, null, "23H", Robbery with { AttemptedCompleted = "U", LocationType = "20", Weapons = [] }));
        await Send(new SetTexasFamilyViolenceCommand(plain, true));
        await Send(new ReleaseIncidentLockCommand(plain));
        await AssertRowsAreTheRebuildsAsync("an unfounded offense and the family violence override");
        await using (var db = CreateDb())
        {
            var fact = await db.IncidentFacts.SingleAsync(f => f.IncidentId == plain);
            Assert.True(fact.HasGroupAOffense);
            Assert.False(fact.AllOffensesUnfounded);
            Assert.True(fact.FamilyViolence);
            Assert.True((await db.OffenseFacts.SingleAsync(f => f.IncidentId == plain && f.OffenseCode == "23H")).Unfounded);
        }

        // The family violence section's answer (post-MVP item 7), once the officer's own is taken back.
        foreach (var (answer, expected) in new[] { ("Yes", true), ("Possible", false), ("No", false) })
        {
            await Send(new AcquireIncidentLockCommand(plain));
            await Send(new SetTexasFamilyViolenceCommand(plain, null));
            var version = (await Send(new GetFamilyViolenceQuery(plain)))!.Version;
            await Send(new SaveFamilyViolenceCommand(plain, version, new(answer, Victims: [])));
            await Send(new ReleaseIncidentLockCommand(plain));
            await AssertRowsAreTheRebuildsAsync($"the family violence section answered {answer}");
            await using var db = CreateDb();
            Assert.Equal(expected, (await db.IncidentFacts.SingleAsync(f => f.IncidentId == plain)).FamilyViolence);
        }

        // Closed, then reopened while approval is required: counted, and waiting for review again (D2).
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == plain);
            incident.Close(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()), force: true, approvalRequiredNow: false);
            await db.SaveChangesAsync();
            incident.Reopen("New evidence.", new UserModificationContext(UserA), TimeSpan.FromMinutes(15), approvalRequired: true);
            await db.SaveChangesAsync();
        }
        await AssertRowsAreTheRebuildsAsync("closed and reopened for review");
        await using (var db = CreateDb())
            Assert.True((await db.IncidentFacts.SingleAsync(f => f.IncidentId == plain)).AwaitingReview);

        // The arrest unlinked from the incident and linked again (clearance, D7).
        await Send(new AcquireArrestLockCommand(agency.ArrestId));
        await Send(new UnlinkArrestFromIncidentCommand(agency.ArrestId, agency.IncidentId));
        await AssertRowsAreTheRebuildsAsync("the arrest unlinked");
        await using (var db = CreateDb())
            Assert.DoesNotContain(agency.ArrestId, await db.ClearanceFacts.Where(f => f.IncidentId == agency.IncidentId).Select(f => f.SourceId).ToListAsync());
        await Send(new LinkArrestToIncidentCommand(agency.ArrestId, agency.IncidentId));
        await Send(new ReleaseArrestLockCommand(agency.ArrestId));
        await AssertRowsAreTheRebuildsAsync("the arrest linked again");

        // The arrest's date corrected after it was linked: the incident's clearance moves with it (D7).
        await using (var db = CreateDb())
        {
            var arrest = await db.Arrests.SingleAsync(a => a.Id == agency.ArrestId);
            var corrected = AgencyLocalTime.FromLocal(ArrestedAt.AddDays(3), Central);
            db.Entry(arrest).Property(a => a.ArrestedAt).CurrentValue = corrected.Local;
            db.Entry(arrest).Property(a => a.ArrestedAtUtc).CurrentValue = corrected.Utc;
            db.Entry(arrest).Property(a => a.ArrestedAtOffsetMinutes).CurrentValue = corrected.OffsetMinutes;
            await db.SaveChangesAsync();
        }
        await AssertRowsAreTheRebuildsAsync("the arrest's date corrected");
        await using (var db = CreateDb())
        {
            var clearance = await db.ClearanceFacts.SingleAsync(f => f.IncidentId == agency.IncidentId && f.SourceId == agency.ArrestId);
            Assert.Equal(DateOnly.FromDateTime(ArrestedAt.AddDays(3)), clearance.ClearedDate);
        }

        // A citation linked while a draft has no rows; issued, it has them and clears the incident (D2, D7).
        Guid draftCitation;
        await using (var db = CreateDb())
        {
            var citation = new Citation(JurisdictionId, AgencyA, "Citation", ArrestedAt, "CT-26-002");
            citation.UpdateDetails("Citation", ArrestedAt, Guid.NewGuid(), "CT-26-002", null, new UserModificationContext(UserA));
            db.Citations.Add(citation);
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, plain, citation.Id, UserA));
            await db.SaveChangesAsync();
            draftCitation = citation.Id;
        }
        await AssertRowsAreTheRebuildsAsync("a draft citation linked");
        await using (var db = CreateDb())
        {
            Assert.False(await db.CitationFacts.AnyAsync(f => f.CitationId == draftCitation));
            var citation = await db.Citations.SingleAsync(c => c.Id == draftCitation);
            var context = new UserModificationContext(UserA);
            citation.AcquireLock(context, TimeSpan.FromMinutes(15));
            citation.Issue(context, new CitationIssueFacts(
                HasDefendantName: true, HasDefendantAddress: true, HasOffense: true, HasOffenseLocation: true,
                HasOfficerName: true, HasCourtAddress: true,
                CourtAppearanceDateTime: ArrestedAt.Date.AddDays(30).AddHours(9),
                HasViolationStatute: true, HasOfficerIdentifier: true, HasOfficerUnit: true,
                HasDefendantDateOfBirth: true, HasDriversLicense: true, HasVehiclePlate: true,
                HasDefendantSignature: true), CitationIssuePolicy.Default);
            citation.ReleaseLock(context);
            await db.SaveChangesAsync();
        }
        await AssertRowsAreTheRebuildsAsync("the citation issued");
        await using (var db = CreateDb())
        {
            Assert.True(await db.CitationFacts.AnyAsync(f => f.CitationId == draftCitation));
            Assert.True(await db.ClearanceFacts.AnyAsync(f => f.IncidentId == plain && f.SourceId == draftCitation));
        }

        // The incident voided: its rows, its clearance and its case's row go.
        await Send(new VoidIncidentCommand(agency.IncidentId, "Duplicate report."));
        await AssertRowsAreTheRebuildsAsync("the incident voided");
        await using (var check = CreateDb())
        {
            Assert.False(await check.ClearanceFacts.AnyAsync(f => f.IncidentId == agency.IncidentId));
            Assert.False(await check.CaseFacts.AnyAsync(f => f.CaseId == agency.CaseId));
        }
    }

    [Fact]
    public async Task The_rows_hold_what_the_records_say()
    {
        var agency = await AgencyWithEverythingAsync();

        await using var db = CreateDb();
        var incident = await db.IncidentFacts.SingleAsync(f => f.IncidentId == agency.IncidentId);
        Assert.True(incident.HasGroupAOffense);
        Assert.False(incident.AllOffensesUnfounded);
        Assert.False(incident.BiasMotivation);
        Assert.True(incident.FirearmUsed);
        // A spouse (SE) among the victims of a crime against a person: family violence under the Texas addendum (D5).
        Assert.True(incident.FamilyViolence);
        Assert.Equal(("Open", false, "100 block of Congress", "AUSTIN"), (incident.Status, incident.AwaitingReview, incident.HundredBlock, incident.AreaCity));

        var offenses = await db.OffenseFacts.Where(f => f.IncidentId == agency.IncidentId).OrderBy(f => f.OffenseCode).ToListAsync();
        Assert.Equal([("120", NibrsOffenseGroups.Violent, "Property", true), ("13B", NibrsOffenseGroups.Other, "Person", false)],
            offenses.Select(o => (o.OffenseCode, o.FbiCategory, o.CrimeAgainst, o.FirearmUsed)).ToList());
        // DE 13's weapons and DE 12's criminal activity as entered (the builder groups them when it runs).
        Assert.Equal([("12", (string?)null), ("40", "G")], offenses.Select(o => (o.Weapons, o.CriminalActivities)).ToList());

        var victims = await db.VictimFacts.Where(f => f.IncidentId == agency.IncidentId).ToListAsync();
        Assert.Equal(3, victims.Count);
        Assert.All(victims.Where(v => v.AgeBand == ReportAgeBands.From35To44), v => Assert.Equal(ReportRelationshipCategories.IntimatePartner, v.RelationshipCategory));
        var child = Assert.Single(victims, v => v.AgeBand == ReportAgeBands.From10To17);
        Assert.Equal(("120", ReportRelationshipCategories.Stranger, false), (child.OffenseCode, child.RelationshipCategory, child.InjuryPresent));

        // No DE 45 recorded, so the most serious charge is the highest Texas level (D8).
        var arrest = await db.ArrestFacts.SingleAsync(f => f.ArrestId == agency.ArrestId);
        Assert.Equal((agency.ChargeId, "F2", "120", 1), (arrest.MostSeriousChargeId, arrest.MostSeriousLevel, arrest.MostSeriousNibrsCode, arrest.ChargeCount));
        Assert.Equal(ReportAgeBands.From35To44, arrest.AgeBand);
        var charge = await db.ArrestChargeFacts.SingleAsync(f => f.ArrestId == agency.ArrestId);
        Assert.Equal(("13990001", NibrsOffenseGroups.Violent), (charge.DpsOffenseCode, charge.FbiCategory));

        var clearances = await db.ClearanceFacts.Where(f => f.IncidentId == agency.IncidentId).ToListAsync();
        Assert.Equal(
            new[] { (agency.ArrestId, ReportFactRecordTypes.Arrest), (agency.CitationId, ReportFactRecordTypes.Citation) }.OrderBy(c => c.Item1),
            clearances.Select(c => (c.SourceId, c.SourceType)).OrderBy(c => c.Item1));

        var caseFact = await db.CaseFacts.SingleAsync(f => f.CaseId == agency.CaseId);
        Assert.NotNull(caseFact.LastActivityDate);
        Assert.Null(caseFact.AssignedDate);
        Assert.Null(caseFact.FirstActivityDate);
        Assert.Equal(1, (await db.CitationFacts.SingleAsync(f => f.CitationId == agency.CitationId)).ViolationCount);
    }

    // ---------------------------------------------------------------------------------------------
    // Dates (D3)
    // ---------------------------------------------------------------------------------------------

    [Theory]
    // A month and year end in the agency's zone: 23:30 CST on 31 December is 05:30 UTC on 1 January.
    [InlineData("2026-01-01T05:30:00Z", "America/Chicago", "2025-12-31", 23)]
    // The night daylight saving starts (8 March 2026, 02:00 CST becomes 03:00 CDT).
    [InlineData("2026-03-08T07:30:00Z", "America/Chicago", "2026-03-08", 1)]
    [InlineData("2026-03-08T08:30:00Z", "America/Chicago", "2026-03-08", 3)]
    // The night it ends (1 November 2026): 01:30 happens twice.
    [InlineData("2026-11-01T06:30:00Z", "America/Chicago", "2026-11-01", 1)]
    [InlineData("2026-11-01T07:30:00Z", "America/Chicago", "2026-11-01", 1)]
    // An incident entered in a zone other than the agency's keeps its own: 22:30 MST on 31 January, not 23:30 CST.
    [InlineData("2026-02-01T05:30:00Z", "America/Denver", "2026-01-31", 22)]
    // Exactly midnight local is a date entered with no time, as NIBRS DE 3 reads it: dated, with no hour.
    [InlineData("2026-06-15T05:00:00Z", "America/Chicago", "2026-06-15", null)]
    public async Task The_occurred_date_and_hour_are_read_in_the_incidents_own_zone(string occurredUtc, string zone, string expectedDate, int? expectedHour)
    {
        var incidentId = await CreateIncidentAsync(open: false);
        await SetOccurredAsync(incidentId, DateTime.Parse(occurredUtc, null, System.Globalization.DateTimeStyles.AdjustToUniversal), AgencyTimeZone.FromConfigValue(zone));
        await OpenAsync(incidentId);

        await using var db = CreateDb();
        var fact = await db.IncidentFacts.SingleAsync(f => f.IncidentId == incidentId);
        var date = DateOnly.Parse(expectedDate);
        Assert.Equal((date, date.Year, date.Month, date.DayNumber, expectedHour, false),
            (fact.OccurredDate, fact.OccurredYear, fact.OccurredMonth, fact.OccurredDay, fact.OccurredHour, fact.OccurredEstimated));
    }

    [Theory]
    // 23:30 MST on 31 January is 00:30 CST on 1 February: an arrest made in Denver is dated by Denver's calendar.
    [InlineData("2026-01-31T23:30:00", "America/Denver", false, "2026-01-31", 23)]
    // The night daylight saving starts, in the agency's zone.
    [InlineData("2026-03-08T03:30:00", "America/Chicago", false, "2026-03-08", 3)]
    // No time entered: dated, with no hour.
    [InlineData("2026-03-08T00:00:00", "America/Chicago", true, "2026-03-08", null)]
    public async Task An_arrest_and_a_citation_are_dated_in_their_own_zone(string wallClock, string zone, bool timeUnknown, string expectedDate, int? expectedHour)
    {
        var timeZone = AgencyTimeZone.FromConfigValue(zone);
        var local = DateTime.Parse(wallClock);
        var incidentId = await CreateIncidentAsync();
        Guid arrestId;
        await using (var db = CreateDb())
        {
            var arrest = new Arrest(JurisdictionId, AgencyA, null, AgencyLocalTime.FromLocal(local, timeZone), timeUnknown, "AR-26-777", null);
            db.Arrests.Add(arrest);
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrest.Id, UserA));
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
        }
        await OpenArrestAsync(arrestId);
        // A citation cannot be issued without a time: one with none entered is issued at noon on the same day.
        var citationId = await IssuedCitationAsync(await CreateNameAsync("CITED", "ZONE"), "CT-26-777", incidentId, await ChargeAsync(),
            timeUnknown ? local.AddHours(12) : local, timeZone);

        var date = DateOnly.Parse(expectedDate);
        await using var check = CreateDb();
        var arrestFact = await check.ArrestFacts.SingleAsync(f => f.ArrestId == arrestId);
        Assert.Equal((date, date.DayNumber, expectedHour), (arrestFact.ArrestDate, arrestFact.ArrestDay, arrestFact.ArrestHour));
        var citationFact = await check.CitationFacts.SingleAsync(f => f.CitationId == citationId);
        Assert.Equal(date, citationFact.IssueDate);
        Assert.Equal(date, (await check.ClearanceFacts.SingleAsync(f => f.SourceId == arrestId)).ClearedDate);
    }

    [Fact]
    public async Task An_arrest_and_a_citation_the_time_backfill_has_not_reached_keep_their_rows_when_it_fills_them()
    {
        // Rows saved before #134 hold only the wall clock. The startup backfill fills them with ExecuteUpdate and raises
        // no event, so the rows the first fill built before it reached them must already be what a build after it writes.
        var agency = await AgencyWithEverythingAsync();
        await using (var db = CreateDb())
        {
            await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == agency.ArrestId).ExecuteUpdateAsync(u => u
                .SetProperty(a => a.ArrestedAt, new DateTime(2026, 6, 14, 0, 0, 0))
                .SetProperty(a => a.ArrestedAtUtc, (DateTime?)null)
                .SetProperty(a => a.ArrestedAtOffsetMinutes, (short?)null)
                .SetProperty(a => a.TimeZoneId, (string?)null)
                .SetProperty(a => a.ArrestedAtTimeUnknown, false));
            await db.Citations.IgnoreQueryFilters().Where(c => c.Id == agency.CitationId).ExecuteUpdateAsync(u => u
                .SetProperty(c => c.IssueDate, new DateTime(2026, 6, 14, 22, 15, 0))
                .SetProperty(c => c.IssuedAtUtc, (DateTime?)null)
                .SetProperty(c => c.IssuedAtOffsetMinutes, (short?)null)
                .SetProperty(c => c.TimeZoneId, (string?)null)
                .SetProperty(c => c.IssuedAtTimeUnknown, false));
        }
        await WipeFactsAsync();
        await RunWorkerAsync();

        await using (var db = CreateDb())
        {
            var filled = await RecordTimeBackfill.RunAsync(db, NullLogger.Instance, RecordTimeBackfill.DefaultBatchSize);
            Assert.Equal((1, 1), (filled.Arrests.Filled, filled.Citations.Filled));
        }

        await AssertRowsAreTheRebuildsAsync("the time backfill");
        await using var check = CreateDb();
        var arrestFact = await check.ArrestFacts.SingleAsync(f => f.ArrestId == agency.ArrestId);
        Assert.Equal((new DateOnly(2026, 6, 14), (int?)null), (arrestFact.ArrestDate, arrestFact.ArrestHour));
        Assert.NotNull(arrestFact.ArrestedAtUtc);
        var citationFact = await check.CitationFacts.SingleAsync(f => f.CitationId == agency.CitationId);
        Assert.Equal((new DateOnly(2026, 6, 14), (int?)22), (citationFact.IssueDate, citationFact.IssueHour));
    }

    [Theory]
    // Entered before midnight in the agency's zone, on the last day of a month.
    [InlineData("2026-03-01T05:30:00Z", "2026-02-28", 23)]
    // The minute before daylight saving starts, and an hour after.
    [InlineData("2026-03-08T07:59:00Z", "2026-03-08", 1)]
    [InlineData("2026-03-08T09:00:00Z", "2026-03-08", 4)]
    public async Task An_unknown_occurrence_is_dated_by_the_agency_local_entered_date_and_says_so(string createdUtc, string expectedDate, int expectedHour)
    {
        var incidentId = await CreateIncidentAsync(open: true);
        await using (var db = CreateDb())
        {
            var created = DateTime.SpecifyKind(DateTime.Parse(createdUtc, null, System.Globalization.DateTimeStyles.AdjustToUniversal), DateTimeKind.Utc);
            await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.CreatedAt, created)
                .SetProperty(i => i.FirstOpenedAtUtc, (DateTime?)null));
        }
        await BuildAsync(ReportFactRecordTypes.Incident, incidentId);

        await using var check = CreateDb();
        var fact = await check.IncidentFacts.SingleAsync(f => f.IncidentId == incidentId);
        var date = DateOnly.Parse(expectedDate);
        Assert.True(fact.OccurredEstimated);
        Assert.Null(fact.OccurredHour);
        Assert.Equal((date, date), (fact.EnteredDate, fact.OccurredDate));
        Assert.Equal(expectedHour, fact.EnteredHour);
        // Opened before FirstOpenedAtUtc was recorded, with no approval: dated by its creation (D3).
        Assert.Equal(date, fact.ApprovedDate);
    }

    [Fact]
    public async Task An_unknown_occurrence_with_a_report_time_is_dated_by_the_day_it_was_reported_in_its_own_zone()
    {
        // Post-MVP item 2: reported at 23:30 CST on 28 February (already 1 March in UTC), entered four days later.
        var incidentId = await CreateIncidentAsync(open: true);
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.CreatedAt, new DateTime(2026, 3, 5, 15, 0, 0, DateTimeKind.Utc))
                .SetProperty(i => i.ReportedOnUtc, (DateTime?)new DateTime(2026, 3, 1, 5, 30, 0, DateTimeKind.Utc))
                .SetProperty(i => i.ReportedOnOffsetMinutes, (short?)-360)
                .SetProperty(i => i.TimeZoneId, "America/Chicago"));
        }
        await BuildAsync(ReportFactRecordTypes.Incident, incidentId);

        await using var check = CreateDb();
        var fact = await check.IncidentFacts.SingleAsync(f => f.IncidentId == incidentId);
        Assert.True(fact.OccurredEstimated);
        Assert.Null(fact.OccurredHour);
        Assert.Equal((new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 5)), (fact.OccurredDate, fact.EnteredDate));

        // Once it has an occurred time (22:00 CST on 26 February), that decides the date, not the report time.
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.OccurredOn, (DateTime?)new DateTime(2026, 2, 27, 4, 0, 0, DateTimeKind.Utc))
                .SetProperty(i => i.OccurredOnOffsetMinutes, (short?)-360));
        }
        await BuildAsync(ReportFactRecordTypes.Incident, incidentId);
        await using var recheck = CreateDb();
        var occurred = await recheck.IncidentFacts.SingleAsync(f => f.IncidentId == incidentId);
        Assert.False(occurred.OccurredEstimated);
        Assert.Equal((new DateOnly(2026, 2, 26), 22), (occurred.OccurredDate, occurred.OccurredHour));
    }

    [Fact]
    public async Task An_incident_opened_before_the_column_existed_is_approved_on_its_first_approval()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            var review = incident.SubmitForReview(new UserModificationContext(UserA), 0, 0, TimeSpan.FromMinutes(15));
            incident.ApproveReport(review.Id, new UserModificationContext(UserB), ReportReviewPolicy.Defaults,
                new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()), [UserA], 0, null);
            await db.SaveChangesAsync();
            Assert.NotNull(incident.FirstOpenedAtUtc);
        }

        // As it would read had it been approved before the column existed, at 23:30 CDT on 2 April.
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.FirstOpenedAtUtc, (DateTime?)null));
            await db.Database.ExecuteSqlRawAsync("UPDATE IncidentReviews SET DecidedAtUtc = '2026-04-03 04:30:00'");
        }
        await BuildAsync(ReportFactRecordTypes.Incident, incidentId);

        await using var check = CreateDb();
        Assert.Equal(new DateOnly(2026, 4, 2), (await check.IncidentFacts.SingleAsync(f => f.IncidentId == incidentId)).ApprovedDate);
    }

    // ---------------------------------------------------------------------------------------------
    // What is queued, the worker, the refresh and readiness (D33, D34)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Reports_answer_building_until_the_first_fill_then_ready_and_refreshing_while_records_are_queued()
    {
        var agency = await AgencyWithEverythingAsync();
        await using (var db = CreateDb())
        {
            Assert.Equal(ReportFactsStatus.Building, await ReportFactsReadiness.ReadAsync(db, AgencyA, default));
            var refused = await Assert.ThrowsAsync<ReportFactsBuildingException>(() => ReportFactsReadiness.EnsureReadableAsync(db, AgencyA, default));
            Assert.Equal("report-facts-building", refused.Code);
        }

        await RunWorkerAsync();
        await using (var db = CreateDb())
            Assert.Equal(ReportFactsStatus.Ready, await ReportFactsReadiness.ReadAsync(db, AgencyA, default));

        // A location correction is queued, not built: the save leaves the rows as they were.
        await CorrectLocationAsync(agency.LocationId, zip: "78701");
        await using (var db = CreateDb())
        {
            Assert.Equal(ReportFactsStatus.Refreshing, await ReportFactsReadiness.ReadAsync(db, AgencyA, default));
            Assert.NotEqual("78701", (await db.IncidentFacts.SingleAsync(f => f.IncidentId == agency.IncidentId)).AreaZip);
            var queued = Assert.Single(await db.ReportFactsQueue.IgnoreQueryFilters().ToListAsync());
            Assert.Equal((ReportFactRecordTypes.Location, agency.LocationId), (queued.RecordType, queued.RecordId));
        }

        await RunWorkerAsync();
        await using (var db = CreateDb())
        {
            Assert.Equal(ReportFactsStatus.Ready, await ReportFactsReadiness.ReadAsync(db, AgencyA, default));
            Assert.Equal("78701", (await db.IncidentFacts.SingleAsync(f => f.IncidentId == agency.IncidentId)).AreaZip);
            Assert.Equal("78701", (await db.ArrestFacts.SingleAsync(f => f.ArrestId == agency.ArrestId)).AreaZip);
        }
    }

    [Fact]
    public async Task A_charge_change_a_name_merge_and_a_time_zone_change_queue_their_records_and_the_save_builds_none()
    {
        var agency = await AgencyWithEverythingAsync();
        var survivor = await CreateNameAsync("QUEUE", "KEPT", new DateTime(1981, 2, 2));
        var retired = await CreateNameAsync("QUEUE", "GONE", new DateTime(1981, 2, 2));
        var arrestId = await ArrestAsync(retired, "AR-26-901", open: true, agency.IncidentId);
        await RunWorkerAsync();

        await ChangeChargeMappingAsync(agency.ChargeId, "13B");
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "America/Denver"));

        await using (var db = CreateDb())
        {
            var queued = await db.ReportFactsQueue.IgnoreQueryFilters().Select(q => new { q.RecordType, q.RecordId }).ToListAsync();
            Assert.Contains(queued, q => q.RecordType == ReportFactRecordTypes.Charge && q.RecordId == agency.ChargeId);
            Assert.Contains(queued, q => q.RecordType == ReportFactRecordTypes.Arrest && q.RecordId == arrestId);
            Assert.Contains(queued, q => q.RecordType == ReportFactRecordTypes.Agency && q.RecordId == AgencyA);
            Assert.NotEqual("13B", (await db.ArrestChargeFacts.SingleAsync(f => f.ArrestId == agency.ArrestId)).NibrsCode);
            var incident = await db.Incidents.SingleAsync(i => i.Id == agency.IncidentId);
            Assert.Equal(LocalDate(incident.CreatedAt, Central), (await db.IncidentFacts.SingleAsync(f => f.IncidentId == agency.IncidentId)).EnteredDate);
            // A merge moves the arrest's own NameId column, so the arrest's content notice rebuilds its rows in the
            // save, as it rebuilds its read model; the queued row is the merge's own request (NameLinkMovedDomainEvent).
        }

        await RunWorkerAsync();
        await using (var check = CreateDb())
        {
            Assert.False(await check.ReportFactsQueue.IgnoreQueryFilters().AnyAsync());
            Assert.Equal("13B", (await check.ArrestChargeFacts.SingleAsync(f => f.ArrestId == agency.ArrestId)).NibrsCode);
            Assert.Equal(survivor, (await check.ArrestFacts.SingleAsync(f => f.ArrestId == arrestId)).PersonNameId);
            var incident = await check.Incidents.SingleAsync(i => i.Id == agency.IncidentId);
            Assert.Equal(LocalDate(incident.CreatedAt, Mountain), (await check.IncidentFacts.SingleAsync(f => f.IncidentId == agency.IncidentId)).EnteredDate);
        }
    }

    [Fact]
    public async Task The_refresh_queues_only_the_records_whose_revision_differs_and_never_empties_a_table()
    {
        var agency = await AgencyWithEverythingAsync();
        var other = await CreateIncidentAsync();
        await RunWorkerAsync();
        var before = await SnapshotAsync();

        // A projection that never ran (its row is behind the record), and rows of a record that is gone.
        await using (var db = CreateDb())
        {
            await db.IncidentFacts.Where(f => f.IncidentId == other).ExecuteUpdateAsync(s => s.SetProperty(f => f.SourceVersion, -1));
            db.IncidentFacts.Add(before.Incidents.Single(f => f.IncidentId == other) with { IncidentId = Guid.NewGuid() });
            await db.SaveChangesAsync();
        }

        var pass = await RunWorkerAsync(refresh: true);

        Assert.True(pass.Refreshed);
        Assert.Equal(2, pass.RecordsQueuedByRefresh);
        Assert.Equal(2, pass.RecordsBuilt);
        before.AssertSameAs(await SnapshotAsync());
        Assert.Equal(0, (await RunWorkerAsync(refresh: true)).RecordsQueuedByRefresh);
        _ = agency;
    }

    [Fact]
    public async Task A_record_a_location_queued_whose_build_failed_is_queued_again_by_the_next_refresh()
    {
        var agency = await AgencyWithEverythingAsync();
        await RunWorkerAsync(refresh: true);

        // The correction queues the incident and the arrest at the location, and both builds of the pass fail. The
        // records themselves have not moved, so only the mark on their rows lets the refresh find them.
        await CorrectLocationAsync(agency.LocationId, zip: "78799");
        ReportFactsPass failed;
        ReportFactBuilder.AfterReadForTests.Value = _ => throw new InvalidOperationException("A build that fails.");
        try
        {
            failed = await RunWorkerAsync();
        }
        finally
        {
            ReportFactBuilder.AfterReadForTests.Value = null;
        }

        Assert.Equal(
            [(ReportFactRecordTypes.Arrest, agency.ArrestId), (ReportFactRecordTypes.Incident, agency.IncidentId)],
            failed.Failures.Select(f => (f.RecordType, f.RecordId)).OrderBy(f => f.RecordType, StringComparer.Ordinal));
        await using (var db = CreateDb())
        {
            Assert.Equal(ReportFactsWork.FailedBuildRevision, (await db.IncidentFacts.IgnoreQueryFilters().SingleAsync(f => f.IncidentId == agency.IncidentId)).SourceVersion);
            Assert.Equal(ReportFactsWork.FailedBuildRevision, (await db.ArrestFacts.IgnoreQueryFilters().SingleAsync(f => f.ArrestId == agency.ArrestId)).SourceVersion);
        }

        var refreshed = await RunWorkerAsync(refresh: true);

        Assert.Empty(refreshed.Failures);
        Assert.Equal(2, refreshed.RecordsQueuedByRefresh);
        await using (var check = CreateDb())
        {
            Assert.Equal("78799", (await check.IncidentFacts.IgnoreQueryFilters().SingleAsync(f => f.IncidentId == agency.IncidentId)).AreaZip);
            Assert.Equal("78799", (await check.ArrestFacts.IgnoreQueryFilters().SingleAsync(f => f.ArrestId == agency.ArrestId)).AreaZip);
        }
    }

    [Fact]
    public async Task A_supplement_written_on_the_incident_moves_its_cases_last_activity_in_the_save()
    {
        var incidentId = await CreateIncidentAsync();
        var caseId = await Send(new OpenCaseCommand(incidentId));
        await using (var db = CreateDb())
            Assert.Null((await db.CaseFacts.SingleAsync(f => f.CaseId == caseId)).LastActivityDate);

        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Follow-up supplement", "Interviewed the witness."));

        await using (var db = CreateDb())
            Assert.NotNull((await db.CaseFacts.SingleAsync(f => f.CaseId == caseId)).LastActivityDate);
        var projected = await SnapshotAsync();
        await WipeFactsAsync();
        await RunWorkerAsync();
        projected.AssertSameAs(await SnapshotAsync());
    }

    [Fact]
    public async Task Rows_built_by_another_version_of_the_builder_are_built_again_and_stay_readable_meanwhile()
    {
        var agency = await AgencyWithEverythingAsync();
        await RunWorkerAsync();
        // As the rows of an earlier builder would read: a value it derived differently, and the version it recorded.
        await using (var db = CreateDb())
        {
            await db.IncidentFacts.Where(f => f.IncidentId == agency.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(f => f.AreaCity, "Austin"));
            await db.ReportFactsStates.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(f => f.BuilderVersion, ReportFactBuilder.Version - 1));
            // Before the worker's next pass queues them, the earlier rows are answered as refreshing, never as ready.
            Assert.Equal(ReportFactsStatus.Refreshing, await ReportFactsReadiness.ReadAsync(db, AgencyA, default));
        }

        var pass = await RunWorkerAsync();

        Assert.Empty(pass.Failures);
        await using var check = CreateDb();
        Assert.Equal(ReportFactsStatus.Ready, await ReportFactsReadiness.ReadAsync(check, AgencyA, default));
        Assert.Equal("AUSTIN", (await check.IncidentFacts.SingleAsync(f => f.IncidentId == agency.IncidentId)).AreaCity);
        Assert.All(await check.ReportFactsStates.IgnoreQueryFilters().ToListAsync(), s =>
        {
            Assert.Equal(ReportFactBuilder.Version, s.BuilderVersion);
            Assert.True(s.FirstFillCompleted);
        });
    }

    [Fact]
    public async Task A_worker_that_read_a_record_before_a_user_saved_it_does_not_leave_its_older_rows()
    {
        var incidentId = await CreateIncidentAsync();
        await RunWorkerAsync();
        await Send(new AcquireIncidentLockCommand(incidentId));

        // The worker reads the incident; before it writes, a user adds an offense (the projector writes the new rows);
        // then the worker writes what it read.
        ReportFactBuilder.AfterReadForTests.Value = async _ =>
            await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", Assault));
        await BuildAsync(ReportFactRecordTypes.Incident, incidentId);

        await using var db = CreateDb();
        var offense = await db.OffenseFacts.SingleAsync(f => f.IncidentId == incidentId);
        Assert.Equal("13B", offense.OffenseCode);
        Assert.True((await db.IncidentFacts.SingleAsync(f => f.IncidentId == incidentId)).HasGroupAOffense);
    }

    // ---------------------------------------------------------------------------------------------
    // Visibility (D10) and tenancy
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task For_every_user_the_records_counted_are_exactly_the_records_the_lists_admit()
    {
        var agency = await AgencyWithEverythingAsync();
        var juvenileIncident = await JuvenileRestrictedIncidentAsync();
        ActAs(UserB, AgencyB);
        var otherAgencyIncident = await CreateIncidentAsync();
        ActAs(UserA, AgencyA);
        // The arrest restricted Sensitive, the citation Internal, and an officer named on the juvenile report's access
        // list (roadmap 1.3), as the persistence layer writes them.
        var granted = Guid.NewGuid();
        var sealedIncident = await CreateIncidentAsync();
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(sealedIncident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed, DateTime.UtcNow));
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(agency.ArrestId, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, RecordRestrictions.Sensitive, DateTime.UtcNow));
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(agency.CitationId, JurisdictionId, AgencyA, RestrictableRecordTypes.Citation, RecordRestrictions.Internal, DateTime.UtcNow));
            db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, juvenileIncident, granted, RecordAccessReason.AccessList, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        await RunWorkerAsync();

        var readers = new (string Who, Guid User, Guid Agency, IReadOnlySet<string> Permissions)[]
        {
            ("officer who took no part", Guid.NewGuid(), AgencyA, Officer),
            ("supervisor with restricted.juvenile", Guid.NewGuid(), AgencyA, Supervisor),
            ("author of the juvenile report", UserA, AgencyA, Officer),
            ("officer on the juvenile report's access list", granted, AgencyA, Officer),
            ("officer with restricted.sensitive", Guid.NewGuid(), AgencyA, Officer.Append(Permissions.RestrictedSensitive).ToHashSet()),
            ("custodian of records", Guid.NewGuid(), AgencyA, Officer.Append(Permissions.RestrictedSealed).ToHashSet()),
            ("reader of incidents only", Guid.NewGuid(), AgencyA, new HashSet<string> { Permissions.IncidentRead }),
            ("officer of the other agency", Guid.NewGuid(), AgencyB, Officer),
        };
        foreach (var reader in readers)
        {
            ActAs(reader.User, reader.Agency);
            ActWith(reader.Permissions);
            await using var db = CreateDb();
            var access = db.Access;

            Assert.Equal(
                (await db.Incidents.WhereVisibleTo(access).Where(i => i.Status != RecordStatus.Draft && i.Status != RecordStatus.Voided).Select(i => i.Id).ToListAsync()).Order().ToList(),
                (await db.IncidentFacts.WhereVisibleTo(db, access).Select(f => f.IncidentId).ToListAsync()).Order().ToList());
            Assert.Equal(
                (await db.Incidents.WhereVisibleTo(access).Where(i => i.Status != RecordStatus.Draft).Where(i => i.Offenses.Any()).Select(i => i.Id).ToListAsync()).Order().ToList(),
                (await db.OffenseFacts.WhereVisibleTo(db, access).Select(f => f.IncidentId).Distinct().ToListAsync()).Order().ToList());
            Assert.Equal(
                (await db.Arrests.WhereVisibleTo(access).Where(a => a.Status != RecordStatus.Draft).Select(a => a.Id).ToListAsync()).Order().ToList(),
                (await db.ArrestFacts.WhereArrestVisibleTo(db, access).Select(f => f.ArrestId).ToListAsync()).Order().ToList());
            Assert.Equal(
                (await db.Citations.WhereVisibleTo(access).Where(c => c.IsIssued).Select(c => c.Id).ToListAsync()).Order().ToList(),
                (await db.CitationFacts.WhereCitationVisibleTo(db, access).Select(f => f.CitationId).ToListAsync()).Order().ToList());
            Assert.Equal(
                (await db.CaseReadModels.WhereVisibleTo(access).Where(c => !c.IncidentRemoved).Select(c => c.Id).ToListAsync()).Order().ToList(),
                (await db.CaseFacts.WhereVisibleTo(db, access).Select(f => f.CaseId).ToListAsync()).Order().ToList());
            // A clearance counts only when both the incident and the arrest or citation are the reader's to open (D7).
            var visibleIncidents = await db.Incidents.WhereVisibleTo(access).Select(i => i.Id).ToListAsync();
            var visibleArrests = await db.Arrests.WhereVisibleTo(access).Select(a => a.Id).ToListAsync();
            var visibleCitations = await db.Citations.WhereVisibleTo(access).Select(c => c.Id).ToListAsync();
            var expectedClearances = (await db.ClearanceFacts.IgnoreQueryFilters().ToListAsync())
                .Where(c => visibleIncidents.Contains(c.IncidentId)
                            && (c.SourceType == ReportFactRecordTypes.Arrest ? visibleArrests : visibleCitations).Contains(c.SourceId))
                .Select(c => (c.IncidentId, c.SourceId))
                .Order()
                .ToList();
            Assert.Equal(expectedClearances,
                (await db.ClearanceFacts.WhereVisibleTo(db, access).ToListAsync()).Select(c => (c.IncidentId, c.SourceId)).Order().ToList());
            if (reader.Who is "officer who took no part" or "reader of incidents only")
                Assert.Empty(expectedClearances);

            var counted = await db.IncidentFacts.WhereVisibleTo(db, access).Select(f => f.IncidentId).ToListAsync();
            Assert.Equal(reader.Who is "supervisor with restricted.juvenile" or "author of the juvenile report" or "officer on the juvenile report's access list",
                counted.Contains(juvenileIncident));
            Assert.Equal(reader.Agency == AgencyB, counted.Contains(otherAgencyIncident));
            // Sealed: for the custodian alone, and not for its author, UserA (3.3 D18).
            Assert.Equal(reader.Who is "custodian of records", counted.Contains(sealedIncident));
            Assert.Equal(reader.Agency == AgencyA, counted.Contains(agency.IncidentId));
            // Sensitive is for its holders and those who took part (the arrest's author, UserA); Internal only for those
            // who took part.
            var arrests = await db.ArrestFacts.WhereArrestVisibleTo(db, access).Select(f => f.ArrestId).ToListAsync();
            Assert.Equal(
                reader.Agency == AgencyA && access.CanReadArrests && (access.Qualifies.HasFlag(RecordRestrictions.Sensitive) || reader.User == UserA),
                arrests.Contains(agency.ArrestId));
            var citations = await db.CitationFacts.WhereCitationVisibleTo(db, access).Select(f => f.CitationId).ToListAsync();
            Assert.Equal(reader.Agency == AgencyA && access.CanReadCitations && reader.User == UserA, citations.Contains(agency.CitationId));
        }

        // The read models emptied, as the maintenance rebuild empties them: the counts do not move (D10).
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        List<Guid> before;
        await using (var db = CreateDb())
            before = await db.IncidentFacts.WhereVisibleTo(db, db.Access).Select(f => f.IncidentId).OrderBy(id => id).ToListAsync();
        await using (var db = CreateDb())
        {
            await db.IncidentReadModels.ExecuteDeleteAsync();
            await db.ArrestReadModels.ExecuteDeleteAsync();
            await db.CitationReadModels.ExecuteDeleteAsync();
            await db.CaseReadModels.ExecuteDeleteAsync();
            Assert.Equal(before, await db.IncidentFacts.WhereVisibleTo(db, db.Access).Select(f => f.IncidentId).OrderBy(id => id).ToListAsync());
            Assert.NotEmpty(await db.CaseFacts.WhereVisibleTo(db, db.Access).ToListAsync());
        }
    }

    [Fact]
    public async Task Another_jurisdictions_and_another_agencys_rows_are_filtered_out_before_any_rule()
    {
        var incidentId = await CreateIncidentAsync();
        ActAs(UserB, AgencyB);
        var theirs = await CreateIncidentAsync();
        ActAs(UserA, AgencyA);
        await using (var db = CreateDb())
        {
            var mine = await db.IncidentFacts.SingleAsync(f => f.IncidentId == incidentId);
            db.IncidentFacts.Add(mine with { IncidentId = Guid.NewGuid(), JurisdictionId = Guid.NewGuid() });
            await db.SaveChangesAsync();
        }

        await using var check = CreateDb();
        var seen = await check.IncidentFacts.Select(f => f.IncidentId).ToListAsync();
        Assert.Equal([incidentId], seen);
        Assert.DoesNotContain(theirs, seen);
    }

    [Fact]
    public async Task Every_fact_table_and_the_state_show_another_agency_nothing()
    {
        await AgencyWithEverythingAsync();
        await RunWorkerAsync();

        async Task<Dictionary<string, List<Guid>>> AgenciesSeenAsync()
        {
            await using var db = CreateDb();
            return new()
            {
                ["incident"] = await db.IncidentFacts.Select(f => f.AgencyId).ToListAsync(),
                ["offense"] = await db.OffenseFacts.Select(f => f.AgencyId).ToListAsync(),
                ["victim"] = await db.VictimFacts.Select(f => f.AgencyId).ToListAsync(),
                ["arrest"] = await db.ArrestFacts.Select(f => f.AgencyId).ToListAsync(),
                ["arrest charge"] = await db.ArrestChargeFacts.Select(f => f.AgencyId).ToListAsync(),
                ["citation"] = await db.CitationFacts.Select(f => f.AgencyId).ToListAsync(),
                ["violation"] = await db.ViolationFacts.Select(f => f.AgencyId).ToListAsync(),
                ["clearance"] = await db.ClearanceFacts.Select(f => f.AgencyId).ToListAsync(),
                ["case"] = await db.CaseFacts.Select(f => f.AgencyId).ToListAsync(),
                ["state"] = await db.ReportFactsStates.Select(s => s.AgencyId).ToListAsync(),
            };
        }

        foreach (var (table, agencies) in await AgenciesSeenAsync())
        {
            Assert.True(agencies.Count > 0, $"The fixture wrote no {table} row.");
            Assert.All(agencies, a => Assert.Equal(AgencyA, a));
        }

        ActAs(UserB, AgencyB);
        foreach (var (table, agencies) in await AgenciesSeenAsync())
            Assert.True(agencies.All(a => a == AgencyB), $"Agency B sees agency A's {table} rows.");
        ActAs(UserA, AgencyA);
    }

    // ---------------------------------------------------------------------------------------------
    // Fixture
    // ---------------------------------------------------------------------------------------------

    private sealed record Agency(Guid IncidentId, Guid ArrestId, Guid CitationId, Guid CaseId, Guid ChargeId, Guid LocationId);

    private static IncidentOffenseDetails Robbery => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "13",
        Weapons = [new NibrsWeapon("12")],
    };

    private static IncidentOffenseDetails Assault => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "20",
        Weapons = [new NibrsWeapon("40")],
        CriminalActivities = ["G"],
    };

    /// <summary>
    /// A robbery and an assault with two victims (one family), at a location; an opened arrest with a charge linked to it;
    /// an issued citation linked to it; and its case with an activity.
    /// </summary>
    private async Task<Agency> AgencyWithEverythingAsync()
    {
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var locationId = await CreateLocationAsync("Congress", "Austin");
        var incidentId = await CreateIncidentAsync(open: false);
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.SetLocation(locationId, new UserModificationContext(UserA));
            await db.SaveChangesAsync();
        }
        await SetOccurredAsync(incidentId, new DateTime(2026, 6, 15, 3, 30, 0, DateTimeKind.Utc), Central);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "120", Robbery));
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", Assault));
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "36", Sex = "M", Race = "W" }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["120", "13B"], Age = "40", Sex = "F", Race = "W", Injuries = ["M"],
            Relationships = [new NibrsRelationship(1, "SE")],
        }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["120"], Age = "15", Sex = "M", Race = "W", Injuries = ["N"],
            Relationships = [new NibrsRelationship(1, "ST")],
        }));
        await OpenAsync(incidentId);
        var caseId = await Send(new OpenCaseCommand(incidentId));
        await Send(new LogCaseActivityCommand(caseId, "Canvass", DateTime.UtcNow.AddDays(-1), "Canvass."));

        var chargeId = await ChargeAsync();
        var person = await CreateNameAsync("ARRESTED", "PERSON", new DateTime(1990, 1, 1));
        var arrestId = await ArrestAsync(person, "AR-26-001", open: false, incidentId);
        await using (var db = CreateDb())
        {
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, arrestId, chargeId, UserA));
            var arrest = await db.Arrests.SingleAsync(a => a.Id == arrestId);
            db.Entry(arrest).Property(a => a.LocationId).CurrentValue = locationId;
            await db.SaveChangesAsync();
        }
        await OpenArrestAsync(arrestId);
        var citationId = await IssuedCitationAsync(person, "CT-26-001", incidentId, chargeId);
        return new Agency(incidentId, arrestId, citationId, caseId, chargeId, locationId);
    }

    private async Task<Guid> JuvenileRestrictedIncidentAsync()
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("YOUNG", "SAM", DateTime.UtcNow.Date.AddYears(-14));
        var roleId = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, roleId));
        await using var db = CreateDb();
        Assert.Equal(RecordRestrictions.Juvenile, (await db.RestrictedRecords.SingleAsync(r => r.RecordId == incidentId)).Flags);
        return incidentId;
    }

    private async Task OpenAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        incident.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        await db.SaveChangesAsync();
    }

    private async Task SetOccurredAsync(Guid incidentId, DateTime occurredUtc, TimeZoneInfo zone)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        incident.UpdateDetails(incident.Details, occurredUtc, new UserModificationContext(UserA), zone);
        await db.SaveChangesAsync();
    }

    private async Task<Guid> ArrestAsync(Guid person, string number, bool open, params Guid[] incidentIds)
    {
        var recordNumbers = new List<long>();
        await using (var db = CreateDb())
        {
            foreach (var id in incidentIds)
                recordNumbers.Add(await db.Incidents.Where(i => i.Id == id).Select(i => i.RecordNumber).SingleAsync());
        }
        var recordNumber = await Send(new CreateArrestCommand(person, ArrestedAt, recordNumbers, number));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.RecordNumber == recordNumber).Select(a => a.Id).SingleAsync();
        if (open)
            await OpenArrestAsync(arrestId);
        return arrestId;
    }

    private async Task OpenArrestAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        var arrest = await db.Arrests.SingleAsync(a => a.Id == arrestId);
        arrest.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> IssuedCitationAsync(Guid person, string number, Guid incidentId, Guid chargeId, DateTime? issued = null, TimeZoneInfo? zone = null)
    {
        await using var db = CreateDb();
        var issuedAt = issued ?? ArrestedAt;
        var citation = new Citation(JurisdictionId, AgencyA, "Citation", issuedAt, number, zone);
        var context = new UserModificationContext(UserA);
        citation.UpdateDetails("Citation", issuedAt, Guid.NewGuid(), number, person, context, zone);
        citation.AcquireLock(context, TimeSpan.FromMinutes(15));
        citation.Issue(context, new CitationIssueFacts(
            HasDefendantName: true, HasDefendantAddress: true, HasOffense: true, HasOffenseLocation: true,
            HasOfficerName: true, HasCourtAddress: true,
            CourtAppearanceDateTime: ArrestedAt.Date.AddDays(30).AddHours(9),
            HasViolationStatute: true, HasOfficerIdentifier: true, HasOfficerUnit: true,
            HasDefendantDateOfBirth: true, HasDriversLicense: true, HasVehiclePlate: true,
            HasDefendantSignature: true), CitationIssuePolicy.Default);
        citation.ReleaseLock(context);
        db.Citations.Add(citation);
        db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incidentId, citation.Id, UserA));
        db.CitationChargeLinks.Add(new CitationChargeLink(JurisdictionId, citation.Id, chargeId, UserA));
        await db.SaveChangesAsync();
        return citation.Id;
    }

    private async Task<Guid> ChargeAsync()
    {
        var charge = Charge.FromDpsList(JurisdictionId, AgencyA, "13990001", "ROBBERY", "F2", "29.02", OffenseLevel.SecondDegreeFelony, 1, new DateOnly(2019, 9, 1));
        charge.ApplyNibrsMapping(NibrsMappingKind.Reportable, ["120"], "120");
        await using var db = CreateDb();
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    private async Task ChangeChargeMappingAsync(Guid chargeId, string code)
    {
        await using var db = CreateDb();
        var charge = await db.Charges.SingleAsync(c => c.Id == chargeId);
        charge.ApplyNibrsMapping(NibrsMappingKind.Reportable, [code], code);
        await db.SaveChangesAsync();
    }

    private async Task CorrectLocationAsync(Guid locationId, string zip)
    {
        await using var db = CreateDb();
        var location = await db.Locations.SingleAsync(l => l.Id == locationId);
        db.Entry(location).Property(l => l.Zip).CurrentValue = zip;
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// The rows as the projector left them equal the rows a build of every record writes now: no event the step raised
    /// was missed. The build replaces in place, so a difference shows as two snapshots that differ.
    /// </summary>
    private async Task AssertRowsAreTheRebuildsAsync(string step)
    {
        var projected = await SnapshotAsync();
        var (user, agencyId, permissions) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            var records = (await db.Incidents.IgnoreQueryFilters().Select(i => i.Id).ToListAsync()).Select(id => (ReportFactRecordTypes.Incident, id))
                .Concat((await db.Arrests.IgnoreQueryFilters().Select(a => a.Id).ToListAsync()).Select(id => (ReportFactRecordTypes.Arrest, id)))
                .Concat((await db.Citations.IgnoreQueryFilters().Select(c => c.Id).ToListAsync()).Select(id => (ReportFactRecordTypes.Citation, id)))
                .Concat((await db.Cases.IgnoreQueryFilters().Select(c => c.Id).ToListAsync()).Select(id => (ReportFactRecordTypes.Case, id)))
                .ToList();
            foreach (var (type, id) in records)
                await ReportFactBuilder.BuildAsync(db, type, id, default);
        }
        finally
        {
            ActAs(user, agencyId);
            ActWith(permissions);
        }
        try
        {
            projected.AssertSameAs(await SnapshotAsync());
        }
        catch (Exception ex)
        {
            throw new Xunit.Sdk.XunitException($"After {step}, the projector's rows differ from a rebuild: {ex.Message}");
        }
    }

    private async Task BuildAsync(string recordType, Guid recordId)
    {
        await using var db = CreateDb();
        await ReportFactBuilder.BuildAsync(db, recordType, recordId, default);
    }

    /// <summary>One pass of the worker, as the host runs it: with no signed-in user, in system mode.</summary>
    private async Task<ReportFactsPass> RunWorkerAsync(bool refresh = false)
    {
        var (user, agency, permissions) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            return await ReportFactsWork.RunAsync(db, JurisdictionId, DateTime.UtcNow, refresh, default);
        }
        finally
        {
            ActAs(user, agency);
            ActWith(permissions);
        }
    }

    private async Task WipeFactsAsync()
    {
        await using var db = CreateDb();
        await db.IncidentFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.OffenseFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.VictimFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ClearanceFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ArrestFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ArrestChargeFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.CitationFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ViolationFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.CaseFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ReportFactAreas.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ReportFactsQueue.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ReportFactsStates.IgnoreQueryFilters().ExecuteDeleteAsync();
    }

    private async Task<FactSnapshot> SnapshotAsync()
    {
        await using var db = CreateDb();
        return new FactSnapshot(
            (await db.IncidentFacts.IgnoreQueryFilters().AsNoTracking().ToListAsync()).OrderBy(f => f.IncidentId).ToList(),
            (await db.OffenseFacts.IgnoreQueryFilters().AsNoTracking().ToListAsync()).OrderBy(f => f.IncidentId).ThenBy(f => f.OffenseCode).ToList(),
            (await db.VictimFacts.IgnoreQueryFilters().AsNoTracking().ToListAsync()).OrderBy(f => f.VictimId).ThenBy(f => f.OffenseCode).ToList(),
            (await db.ClearanceFacts.IgnoreQueryFilters().AsNoTracking().ToListAsync()).OrderBy(f => f.IncidentId).ThenBy(f => f.SourceId).ToList(),
            (await db.ArrestFacts.IgnoreQueryFilters().AsNoTracking().ToListAsync()).OrderBy(f => f.ArrestId).ToList(),
            (await db.ArrestChargeFacts.IgnoreQueryFilters().AsNoTracking().ToListAsync()).OrderBy(f => f.ArrestId).ThenBy(f => f.ChargeId).ToList(),
            (await db.CitationFacts.IgnoreQueryFilters().AsNoTracking().ToListAsync()).OrderBy(f => f.CitationId).ToList(),
            (await db.ViolationFacts.IgnoreQueryFilters().AsNoTracking().ToListAsync()).OrderBy(f => f.CitationId).ThenBy(f => f.ChargeId).ToList(),
            (await db.CaseFacts.IgnoreQueryFilters().AsNoTracking().ToListAsync()).OrderBy(f => f.CaseId).ToList());
    }

    private sealed record FactSnapshot(
        List<IncidentFact> Incidents,
        List<OffenseFact> Offenses,
        List<VictimFact> Victims,
        List<ClearanceFact> Clearances,
        List<ArrestFact> Arrests,
        List<ArrestChargeFact> ArrestCharges,
        List<CitationFact> Citations,
        List<ViolationFact> Violations,
        List<CaseFact> Cases)
    {
        public void AssertSameAs(FactSnapshot other)
        {
            Assert.Equal(Incidents, other.Incidents);
            Assert.Equal(Offenses, other.Offenses);
            Assert.Equal(Victims, other.Victims);
            Assert.Equal(Clearances, other.Clearances);
            Assert.Equal(Arrests, other.Arrests);
            Assert.Equal(ArrestCharges, other.ArrestCharges);
            Assert.Equal(Citations, other.Citations);
            Assert.Equal(Violations, other.Violations);
            Assert.Equal(Cases, other.Cases);
        }
    }

    private static DateOnly LocalDate(DateTime utc, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone));
}

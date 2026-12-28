using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// The NIBRS Arrestee Segment and Group B arrest reports end to end (roadmap 1.2): arrests linked to
/// incidents, the link flag, prefill, how each apprehension is reported, the incident and arrest
/// views, the clearance refusal, and the audit trail, through the MediatR pipeline on SQLite.
/// </summary>
public sealed class ArresteeFlowTests : MasterIndexHarness
{
    private static readonly DateTime ArrestedAt = new(2026, 6, 16, 10, 0, 0);
    private static readonly DateTime Dob = new(1990, 1, 1);

    private static IncidentOffenseDetails Robbery => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "13",
        Weapons = [new NibrsWeapon("12")],
    };

    /// <summary>A complete robbery by one known offender, the agency's ORI set and cargo theft answered.</summary>
    private async Task<Guid> RobberyAsync()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var incidentId = await CreateIncidentAsync(open: false);
        await SetOccurredOnAsync(incidentId, new DateTime(2026, 6, 15, 22, 30, 0));
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "120", Robbery));
        await LinkStolenCashAsync(incidentId);
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "36", Sex = "M", Race = "W" }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["120"], Age = "40", Sex = "F", Race = "W", Injuries = ["N"],
            Relationships = [new NibrsRelationship(1, "ST")],
        }));
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));
        return incidentId;
    }

    private async Task SetOccurredOnAsync(Guid incidentId, DateTime occurredOn)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        incident.UpdateDetails(incident.Details, occurredOn, new UserModificationContext(UserA));
        await db.SaveChangesAsync();
    }

    private async Task<long> RecordNumberOfAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
    }

    /// <summary>Arrests a person for the incidents given, opens the arrest, and returns its id.</summary>
    private async Task<Guid> ArrestAsync(Guid person, string number, bool open, params Guid[] incidentIds)
    {
        var recordNumbers = new List<long>();
        foreach (var id in incidentIds)
            recordNumbers.Add(await RecordNumberOfAsync(id));
        var recordNumber = await Send(new CreateArrestCommand(person, ArrestedAt, recordNumbers, number));

        await using var db = CreateDb();
        var arrest = await db.Arrests.SingleAsync(a => a.RecordNumber == recordNumber);
        if (open)
        {
            // The harness has no lifecycle policy registered, so the arrest is opened as CreateIncidentAsync opens incidents.
            arrest.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
            await db.SaveChangesAsync();
        }
        return arrest.Id;
    }

    private static NibrsArresteeDetails Complete => new()
    {
        TypeOfArrest = "O", ArrestOffenseCode = "120", ArmedWith = [new NibrsWeapon("01")], Age = "36", Sex = "M", Race = "W",
    };

    private async Task CompleteAsync(Guid arrestId)
    {
        await Send(new AcquireArrestLockCommand(arrestId));
        await Send(new UpdateArrestNibrsCommand(arrestId, Complete));
    }

    [Fact]
    public async Task An_opened_arrest_linked_to_the_robbery_is_its_arrestee_and_clears_it()
    {
        var incidentId = await RobberyAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: true, incidentId);
        await CompleteAsync(arrestId);

        var dto = await Send(new GetIncidentNibrsQuery(incidentId));

        var arrestee = Assert.Single(dto.Arrestees);
        Assert.True(arrestee.CanOpen);
        Assert.Equal(("01", "N", arrestId, "AR-26-001"), (arrestee.SequenceLabel, arrestee.MultipleArresteeIndicator, arrestee.RecordId!.Value, arrestee.TransactionNumber));
        Assert.Equal(new DateOnly(2026, 6, 16), arrestee.ArrestDate);
        Assert.True(dto.Administrative.ClearedByArrest);
        Assert.Empty(dto.Findings);

        // The row's record carries the number its page is addressed by (/arrests/{number}).
        long recordNumber;
        await using (var db = CreateDb())
            recordNumber = await db.Arrests.Where(a => a.Id == arrestId).Select(a => a.RecordNumber).SingleAsync();
        Assert.Equal((arrestId, recordNumber), (Assert.Single(arrestee.Records!).Id, arrestee.Records![0].RecordNumber));
    }

    [Fact]
    public async Task A_draft_arrest_waits_and_says_so_on_the_incident()
    {
        var incidentId = await RobberyAsync();
        await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: false, incidentId);

        var dto = await Send(new GetIncidentNibrsQuery(incidentId));

        Assert.Empty(dto.Arrestees);
        Assert.False(dto.Administrative.ClearedByArrest);
        var waiting = Assert.Single(dto.Findings);
        Assert.Equal("RMS-004", waiting.ErrorNumber);
        Assert.Contains("AR-26-001", waiting.Message);
    }

    [Fact]
    public async Task Turning_the_link_flag_off_reports_the_arrest_on_its_own_and_is_audited()
    {
        var incidentId = await RobberyAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: true, incidentId);
        await CompleteAsync(arrestId);

        await Send(new SetArrestLinkReportingCommand(arrestId, incidentId, ReportAsArrestee: false));

        Assert.Empty((await Send(new GetIncidentNibrsQuery(incidentId))).Arrestees);
        var report = await Send(new GetArrestNibrsQuery(arrestId));
        Assert.Equal(NibrsArrestReportKind.WaitingForIncident, report.ReportKind);
        Assert.Equal(["RMS-003"], report.Findings.Select(f => f.ErrorNumber));
        var link = Assert.Single(report.Incidents);
        Assert.False(link.ReportAsArrestee);
        Assert.True(link.ReportsGroupA);
        // The incident is addressed by its record number (/app/incidents/by-number/{n}).
        await using (var numbers = CreateDb())
            Assert.Equal(await numbers.Incidents.Where(i => i.Id == incidentId).Select(i => (long?)i.RecordNumber).SingleAsync(), link.IncidentRecordNumber);

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "NibrsLinkReportingChanged");
        Assert.Contains("not reported", audit.Message);
    }

    [Fact]
    public async Task The_arrest_view_gives_its_sequence_number_and_indicator_on_each_incident()
    {
        var first = await RobberyAsync();
        var second = await RobberyAsync();
        var person = await CreateNameAsync("Diaz", "Rosa", Dob);
        var other = await ArrestAsync(await CreateNameAsync("Evans", "Tom", Dob), "AR-26-000", open: true, second);
        await CompleteAsync(other);
        var arrestId = await ArrestAsync(person, "AR-26-001", open: true, first, second);
        await CompleteAsync(arrestId);

        var report = await Send(new GetArrestNibrsQuery(arrestId));

        Assert.Equal(NibrsArrestReportKind.Arrestee, report.ReportKind);
        Assert.Equal("AR-26-001", report.TransactionNumber);
        var onFirst = report.Incidents.Single(i => i.IncidentId == first);
        var onSecond = report.Incidents.Single(i => i.IncidentId == second);
        Assert.Equal(("C", "01"), (onFirst.MultipleArresteeIndicator, onFirst.SequenceLabel));
        Assert.Equal(("M", "02"), (onSecond.MultipleArresteeIndicator, onSecond.SequenceLabel));
    }

    [Fact]
    public async Task A_disorderly_conduct_arrest_with_no_incident_is_a_group_b_report()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-002", open: true);
        await Send(new AcquireArrestLockCommand(arrestId));
        await Send(new UpdateArrestNibrsCommand(arrestId, Complete with { ArrestOffenseCode = "90C" }));

        var report = await Send(new GetArrestNibrsQuery(arrestId));

        Assert.Equal(NibrsArrestReportKind.GroupB, report.ReportKind);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public async Task Blank_fields_take_the_arrests_suggestions()
    {
        var onView = await RoleAsync(PicklistTypes.ArrestType, "OnView");
        var incidentId = await RobberyAsync();
        var person = await CreateNameAsync("Diaz", "Rosa", Dob);
        var arrestId = await ArrestAsync(person, "AR-26-001", open: false, incidentId);
        await Send(Versioned(new SaveArrestPageCommand(arrestId, person, ArrestedAt, onView, "AR-26-001")));

        await Send(new UpdateArrestNibrsCommand(arrestId, new NibrsArresteeDetails { ArrestOffenseCode = "120" }));

        await using var db = CreateDb();
        var arrest = await db.Arrests.SingleAsync(a => a.Id == arrestId);
        Assert.Equal(("O", "36"), (arrest.NibrsTypeOfArrest, arrest.NibrsAge));
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.ActionType == "NibrsArresteeUpdated").ToListAsync();
        Assert.NotEmpty(audit);
        Assert.All(audit, a => Assert.DoesNotContain("36", a.Message));
    }

    [Fact]
    public async Task Saving_the_arrest_with_another_person_refills_the_age_that_came_from_the_first()
    {
        var incidentId = await RobberyAsync();
        var first = await CreateNameAsync("Diaz", "Rosa", Dob);
        var arrestId = await ArrestAsync(first, "AR-26-001", open: false, incidentId);
        await Send(new UpdateArrestNibrsCommand(arrestId, new NibrsArresteeDetails { ArrestOffenseCode = "120" }));

        var second = await CreateNameAsync("Evans", "Tom", new DateTime(2000, 1, 1));
        await Send(Versioned(new SaveArrestPageCommand(arrestId, second, ArrestedAt, null, "AR-26-001")));

        await using var db = CreateDb();
        Assert.Equal("26", (await db.Arrests.SingleAsync(a => a.Id == arrestId)).NibrsAge);
    }

    [Fact]
    public async Task An_exceptional_clearance_on_or_after_the_arrest_is_refused()
    {
        var incidentId = await RobberyAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: true, incidentId);
        await CompleteAsync(arrestId);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetExceptionalClearanceCommand(incidentId, "B", new DateOnly(2026, 6, 20), true, "The DA declined.")));
        Assert.Equal("nibrs.clearance.arrested", ex.Code);

        // Cleared before the arrest: allowed, and error 071 is not raised either.
        await Send(new SetExceptionalClearanceCommand(incidentId, "B", new DateOnly(2026, 6, 15), true, "The DA declined."));
        var dto = await Send(new GetIncidentNibrsQuery(incidentId));
        Assert.DoesNotContain(dto.Findings, f => f.ErrorNumber == "071");
    }

    [Fact]
    public async Task Another_agencys_arrest_is_not_found()
    {
        var incidentId = await RobberyAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: false, incidentId);

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetArrestNibrsQuery(arrestId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateArrestNibrsCommand(arrestId, Complete)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetArrestLinkReportingCommand(arrestId, incidentId, false)));
    }

    [Fact]
    public async Task An_open_arrest_needs_its_lock_for_the_nibrs_fields_and_the_link_flag()
    {
        var incidentId = await RobberyAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: true, incidentId);

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateArrestNibrsCommand(arrestId, Complete)));
        Assert.Equal("record.lock.required", ex.Code);
        ex = await Assert.ThrowsAsync<DomainException>(() => Send(new SetArrestLinkReportingCommand(arrestId, incidentId, false)));
        Assert.Equal("record.lock.required", ex.Code);
    }

    [Fact]
    public async Task Linking_or_unlinking_an_open_arrest_needs_its_lock()
    {
        // A new link reports the arrest as the incident's arrestee, so unlinking and linking again
        // would turn the flag back on without the lock SetArrestLinkReportingCommand needs.
        var incidentId = await RobberyAsync();
        var other = await RobberyAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: true, incidentId);

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new UnlinkArrestFromIncidentCommand(arrestId, incidentId)));
        Assert.Equal("record.lock.required", ex.Code);
        ex = await Assert.ThrowsAsync<DomainException>(() => Send(new LinkArrestToIncidentCommand(arrestId, other)));
        Assert.Equal("record.lock.required", ex.Code);

        await Send(new AcquireArrestLockCommand(arrestId));
        await Send(new UnlinkArrestFromIncidentCommand(arrestId, incidentId));
        await Send(new LinkArrestToIncidentCommand(arrestId, other));

        await using var db = CreateDb();
        Assert.Equal([other], await db.IncidentArrestLinks.Where(l => l.ArrestId == arrestId).Select(l => l.IncidentId).ToListAsync());
    }

    [Fact]
    public async Task Another_agency_cannot_unlink_an_arrest_or_a_citation()
    {
        var incidentId = await RobberyAsync();
        var person = await CreateNameAsync("Diaz", "Rosa", Dob);
        var arrestId = await ArrestAsync(person, "AR-26-001", open: false, incidentId);
        var citationId = await IssuedCitationAsync(person, "CT-26-001", [incidentId]);

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UnlinkArrestFromIncidentCommand(arrestId, incidentId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UnlinkCitationFromIncidentCommand(citationId, incidentId)));
        ActAs(UserA, AgencyA);

        await using var db = CreateDb();
        Assert.Single(await db.IncidentArrestLinks.Where(l => l.ArrestId == arrestId).ToListAsync());
        Assert.Single(await db.IncidentCitationLinks.Where(l => l.CitationId == citationId).ToListAsync());
    }

    [Fact]
    public async Task Unlinking_an_open_citation_needs_its_lock()
    {
        var incidentId = await RobberyAsync();
        var citationId = await IssuedCitationAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "CT-26-001", [incidentId]);
        await using (var open = CreateDb())
        {
            // Issuing leaves a citation a draft; opened, it needs the editor's lock.
            var citation = await open.Citations.SingleAsync(c => c.Id == citationId);
            citation.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Citation>(new DefaultClosePolicy<Citation>()));
            await open.SaveChangesAsync();
        }

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new UnlinkCitationFromIncidentCommand(citationId, incidentId)));
        Assert.Equal("record.lock.required", ex.Code);

        await Send(new AcquireCitationLockCommand(citationId));
        await Send(new UnlinkCitationFromIncidentCommand(citationId, incidentId));
        await using var db = CreateDb();
        Assert.Empty(await db.IncidentCitationLinks.Where(l => l.CitationId == citationId).ToListAsync());
    }

    private static HashSet<string> Holding(params string[] permissions) => [.. permissions];

    [Fact]
    public async Task A_reader_who_cannot_read_incidents_or_names_sees_neither_on_the_arrests_view()
    {
        // Roadmap 1.3: a record type the reader cannot read (a role without it, or its module off) is absent.
        var incidentId = await RobberyAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: false, incidentId);

        var full = await Send(new GetArrestNibrsQuery(arrestId));
        Assert.Single(full.Incidents);
        Assert.Equal("36", full.Suggestions.Age);

        ActWith(Holding(Permissions.ArrestRead));
        var narrowed = await Send(new GetArrestNibrsQuery(arrestId));
        Assert.Empty(narrowed.Incidents);
        Assert.Equal((null, null, null, null), (narrowed.Suggestions.Age, narrowed.Suggestions.Sex, narrowed.Suggestions.Race, narrowed.Suggestions.Ethnicity));
        ActWith(null);
    }

    /// <summary>An incident the reader cannot open is a row without its number while the arrest is reported on it, and no row where it is linked for context only.</summary>
    [Fact]
    public async Task An_incident_the_reader_cannot_open_is_on_the_arrests_view_only_while_the_arrest_is_reported_on_it()
    {
        var incidentId = await RobberyAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: false, incidentId);
        async Task<IReadOnlyList<NibrsLinkedIncidentDto>> ShownAsync()
        {
            ActAs(UserB, AgencyA);
            ActWith(Holding(Permissions.ArrestRead, Permissions.IncidentRead), new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
            var shown = (await Send(new GetArrestNibrsQuery(arrestId))).Incidents;
            ActAs(UserA, AgencyA);
            ActWith(null);
            return shown;
        }

        var row = Assert.Single(await ShownAsync());
        Assert.Equal((false, null, null, null, true), (row.CanOpen, row.IncidentId, row.IncidentNum, row.IncidentRecordNumber, row.ReportAsArrestee));

        await Send(new SetArrestLinkReportingCommand(arrestId, incidentId, false));
        Assert.Empty(await ShownAsync());
        Assert.True(Assert.Single((await Send(new GetArrestNibrsQuery(arrestId))).Incidents).CanOpen);
    }

    [Fact]
    public async Task Changing_the_link_flag_or_unlinking_needs_the_incident_to_be_readable()
    {
        var incidentId = await RobberyAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: false, incidentId);

        ActWith(Holding(Permissions.ArrestRead, Permissions.ArrestWrite));
        // The same answer as for an incident not linked at all, so nothing is said about the incident.
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SetArrestLinkReportingCommand(arrestId, incidentId, false)));
        Assert.Equal(NibrsArresteeErrors.LinkNotFoundCode, refused.Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UnlinkArrestFromIncidentCommand(arrestId, incidentId)));
        ActWith(null);

        await using var db = CreateDb();
        var link = await db.IncidentArrestLinks.SingleAsync(l => l.ArrestId == arrestId);
        Assert.True(link.ReportAsArrestee);
    }

    [Fact]
    public async Task Recording_a_group_b_acceptance_needs_every_record_of_the_apprehension_whichever_record_is_named()
    {
        // An opened arrest for disorderly conduct (90C) and a citation of the same person that day: one apprehension,
        // reported as one Group B Arrest Report kept under the arrest, its primary record.
        var person = await CreateNameAsync("Diaz", "Rosa", Dob);
        var arrestId = await ArrestAsync(person, "AR-26-001", open: true);
        await Send(new AcquireArrestLockCommand(arrestId));
        await Send(new UpdateArrestNibrsCommand(arrestId, Complete with { ArrestOffenseCode = "90C" }));
        var citationId = await IssuedCitationAsync(person, "CT-26-001", []);
        var shown = await Send(new GetArrestNibrsQuery(arrestId));
        Assert.Equal(NibrsArrestReportKind.GroupB, shown.ReportKind);
        Assert.Equal(2, shown.Records.Count);
        var fingerprint = shown.ReportStatus!.CurrentFingerprint!;
        var on = new DateOnly(2026, 7, 1);

        // A reader of every record is told the citation is not where the report is kept.
        var notHere = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Citation, citationId, fingerprint, on, null)));
        Assert.Equal("nibrs.report.not-reported", notHere.Code);

        // A reader of one of the two is refused alike on either record, before an answer could say which one is the
        // primary (the view withholds that from them).
        ActWith(Holding(Permissions.NibrsReport, Permissions.ArrestRead, Permissions.IncidentRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Arrest, arrestId, fingerprint, on, null)));
        ActWith(Holding(Permissions.NibrsReport, Permissions.CitationRead, Permissions.IncidentRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Citation, citationId, fingerprint, on, null)));
        ActWith(null);

        await using (var db = CreateDb())
            Assert.False(await db.NibrsReportStates.AnyAsync());

        // The reader of both records it under the arrest.
        var accepted = await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Arrest, arrestId, fingerprint, on, null));
        Assert.Equal(NibrsReportStatus.Accepted, accepted.Status);
    }

    /// <summary>An issued citation of a person, linked to the incidents given, with the charges given.</summary>
    private async Task<Guid> IssuedCitationAsync(Guid person, string number, Guid[] incidentIds, params Guid[] chargeIds)
    {
        Guid id;
        await using (var db = CreateDb())
        {
            var citation = new Citation(JurisdictionId, AgencyA, "Citation", ArrestedAt, number);
            var context = new UserModificationContext(UserA);
            citation.UpdateDetails("Citation", ArrestedAt, Guid.NewGuid(), number, person, context);
            // Issuing needs the issuer's own lock (1.25 slice C), as on the page; released after, as the page does.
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
            foreach (var incidentId in incidentIds)
                db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incidentId, citation.Id, UserA));
            foreach (var chargeId in chargeIds)
                db.CitationChargeLinks.Add(new CitationChargeLink(JurisdictionId, citation.Id, chargeId, UserA));
            await db.SaveChangesAsync();
            id = citation.Id;
        }

        return id;
    }

    private async Task<Guid> SpeedingChargeAsync()
    {
        var charge = Charge.FromDpsList(JurisdictionId, AgencyA, "54990001", "SPEEDING", "TN", "545.351", OffenseLevel.ClassCMisdemeanor, 1, new DateOnly(2019, 9, 1));
        charge.ApplyNibrsMapping(NibrsMappingKind.NotReportable, [], "999");
        await using var db = CreateDb();
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    [Fact]
    public async Task A_speeding_citation_linked_to_the_robbery_does_not_clear_it()
    {
        var incidentId = await RobberyAsync();
        var citationId = await IssuedCitationAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "CT-26-001", [incidentId], await SpeedingChargeAsync());

        var dto = await Send(new GetIncidentNibrsQuery(incidentId));
        Assert.Empty(dto.Arrestees);
        Assert.False(dto.Administrative.ClearedByArrest);
        Assert.Equal(NibrsArrestReportKind.NotReportable, (await Send(new GetCitationNibrsQuery(citationId))).ReportKind);

        // Nor does it stop an exceptional clearance.
        await Send(new SetExceptionalClearanceCommand(incidentId, "B", new DateOnly(2026, 6, 20), true, "The DA declined."));
    }

    [Fact]
    public async Task A_citation_reports_as_the_arrestee_and_its_link_flag_and_fields_are_its_own()
    {
        var incidentId = await RobberyAsync();
        var citationId = await IssuedCitationAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "CT-26-001", [incidentId]);
        await Send(new AcquireCitationLockCommand(citationId));

        await Send(new UpdateCitationNibrsCommand(citationId, Complete with { TypeOfArrest = null }));

        var report = await Send(new GetCitationNibrsQuery(citationId));
        Assert.Equal(NibrsArrestReportKind.Arrestee, report.ReportKind);
        Assert.Equal("CT-26-001", report.TransactionNumber);
        Assert.Equal(("01", "N"), (report.Incidents.Single().SequenceLabel, report.Incidents.Single().MultipleArresteeIndicator));
        Assert.Equal("S", (await Send(new GetIncidentNibrsQuery(incidentId))).Arrestees.Single().TypeOfArrest);

        await Send(new SetCitationLinkReportingCommand(citationId, incidentId, ReportAsArrestee: false));
        Assert.Empty((await Send(new GetIncidentNibrsQuery(incidentId))).Arrestees);
    }

    [Fact]
    public async Task The_arrestee_fields_and_link_flag_leave_the_records_versions_as_they_were()
    {
        var incidentId = await RobberyAsync();
        var arrestId = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-001", open: false, incidentId);
        var citationId = await IssuedCitationAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "CT-26-001", [incidentId]);
        var (arrestVersion, citationVersion) = await ContentVersionsAsync(arrestId, citationId);
        Assert.NotEqual(Guid.Empty, arrestVersion);

        await Send(new UpdateArrestNibrsCommand(arrestId, Complete));
        await Send(new SetArrestLinkReportingCommand(arrestId, incidentId, ReportAsArrestee: false));
        await Send(new AcquireCitationLockCommand(citationId));
        await Send(new UpdateCitationNibrsCommand(citationId, Complete with { TypeOfArrest = null }));
        await Send(new SetCitationLinkReportingCommand(citationId, incidentId, ReportAsArrestee: false));

        Assert.Equal((arrestVersion, citationVersion), await ContentVersionsAsync(arrestId, citationId));
    }

    private async Task<(Guid Arrest, Guid Citation)> ContentVersionsAsync(Guid arrestId, Guid citationId)
    {
        await using var db = CreateDb();
        var arrest = await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrestId).Select(a => a.ContentVersion).SingleAsync();
        var citation = await db.Citations.IgnoreQueryFilters().Where(c => c.Id == citationId).Select(c => c.ContentVersion).SingleAsync();
        return (arrest, citation);
    }

    [Fact]
    public async Task Two_arrests_with_the_same_number_are_both_flagged()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var first = await ArrestAsync(await CreateNameAsync("Diaz", "Rosa", Dob), "AR-26-009", open: true);
        var second = await ArrestAsync(await CreateNameAsync("Evans", "Tom", Dob), "AR-26-010", open: true);
        // From before the list of numbers in use, which refuses it since (roadmap 3.10).
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == second).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, "ar-26-009"));
        foreach (var id in new[] { first, second })
        {
            await Send(new AcquireArrestLockCommand(id));
            await Send(new UpdateArrestNibrsCommand(id, Complete with { ArrestOffenseCode = "90C" }));
        }

        Assert.Contains((await Send(new GetArrestNibrsQuery(first))).Findings, f => f.ErrorNumber == "RMS-007");
        Assert.Contains((await Send(new GetArrestNibrsQuery(second))).Findings, f => f.ErrorNumber == "RMS-007");
    }

    [Fact]
    public async Task A_value_the_officer_entered_survives_a_change_of_person()
    {
        var incidentId = await RobberyAsync();
        var first = await CreateNameAsync("Diaz", "Rosa", Dob);
        var arrestId = await ArrestAsync(first, "AR-26-001", open: false, incidentId);
        await Send(new UpdateArrestNibrsCommand(arrestId, new NibrsArresteeDetails { ArrestOffenseCode = "120", Age = "40" }));

        await Send(Versioned(new SaveArrestPageCommand(arrestId, await CreateNameAsync("Evans", "Tom", new DateTime(2000, 1, 1)), ArrestedAt, null, "AR-26-001")));

        await using var db = CreateDb();
        Assert.Equal("40", (await db.Arrests.SingleAsync(a => a.Id == arrestId)).NibrsAge);
    }
}

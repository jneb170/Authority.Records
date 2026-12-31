using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.RestoreArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.DiscardCaseFiling;
using Modules.Records.Application.Cases.Commands.DiscloseToProsecutor;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.RecordFilingDecision;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Commands.StrikeCaseActivity;
using Modules.Records.Application.Cases.Commands.UpdateCaseFiling;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetMyCaseTasks;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>Filing a case with the prosecutor: the draft, the packet as sent, later disclosures and the decision.</summary>
public sealed partial class CaseManagementFlowTests
{
    private sealed record FilingSetup(Incident Incident, Guid CaseId, Guid DefendantId, Guid ArrestId, Guid ChargeId, Guid OfficeId, Guid ActivityId);

    /// <summary>
    /// A case assigned to Detective A on a burglary with a suspect on the report, his arrest two days
    /// ago linked to the incident with a catalog charge, the report narrative and one log entry. The charge follows
    /// <paramref name="chargeState"/>'s law: the Texas burglary, or a California one for an agency set to California.
    /// </summary>
    private async Task<FilingSetup> FilingSetupAsync(string chargeState = UsStates.Texas)
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.ProsecutorOffice));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.FilingChecklistItem));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.NameInvolvementRole));

        Guid defendantId, arrestId, chargeId, officeId;
        await using (var db = CreateDb())
        {
            var suspectRole = await db.PicklistItems.SingleAsync(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == "Suspect");
            officeId = await db.PicklistItems.Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.ProsecutorOffice && p.Value == "DistrictAttorney").Select(p => p.Id).SingleAsync();

            var defendant = new Name(JurisdictionId, AgencyA, NameTypes.Person, "DOYLE", "MARTIN", "J", null, null,
                new DateTime(1990, 4, 2), "12345678", null, 70, 180, null, null, null, null, null, null, null, true, null);
            db.Names.Add(defendant);
            db.NameInvolvements.Add(new NameInvolvement(JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, incident.Id,
                defendant.Id, suspectRole.Id, incident.OccurredOn, 1, ReportingOfficer));

            // Arrest times are the agency's wall-clock time (Central by default).
            var arrestedAt = DateTime.SpecifyKind(
                TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow.AddDays(-2).AddMinutes(-5), AgencyTimeZone.FromConfigValue(null)),
                DateTimeKind.Unspecified);
            var arrest = new Arrest(JurisdictionId, AgencyA, defendant.Id, arrestedAt, "A26-0099", incident.Id);
            db.Arrests.Add(arrest);
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident.Id, arrest.Id, ReportingOfficer));

            var charge = chargeState == UsStates.Texas
                ? new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
                    OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990004")
                : new Charge(JurisdictionId, AgencyA, chargeState, "BURGLARY", "Burglary", "A", "Property", "220",
                    OffenseLevel.FelonyUnspecified, false, "PC", "459");
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            (defendantId, arrestId, chargeId) = (defendant.Id, arrest.Id, charge.Id);
        }

        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Original report", "Rear door pried; Doyle seen leaving."));

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var activityId = await Send(new LogCaseActivityCommand(caseId, "WitnessInterview", DateTime.UtcNow.AddHours(-3), "Interviewed the bartender.", null));

        return new FilingSetup(incident, caseId, defendantId, arrestId, chargeId, officeId, activityId);
    }

    private Task<Guid> StartFilingAsync(FilingSetup s, Guid? refiles = null) =>
        Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId, 2)], refiles));

    private async Task<CaseFilingsDto> FilingsAsync(Guid caseId) => (await Send(new GetCaseFilingsQuery(caseId)))!;

    [Fact]
    public async Task A_reader_who_cannot_read_arrests_is_not_told_of_them_in_To_file_nor_given_a_packet_without_one()
    {
        var s = await FilingSetupAsync();

        // An agency can take arrest.read from a role (roadmap 1.3). The arrest waiting to be filed is then not the
        // reader's to see, so it puts nothing in their "To file" queue or its count.
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        _actor.Withheld = [Permissions.ArrestRead];
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Filing)));
        Assert.Equal(0, (await Send(new GetCaseQueueCountsQuery())).ToFile);

        // A draft is the case's own, so the case is listed, without the custody clock that runs from the arrest.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        _actor.Withheld = [Permissions.ArrestRead];
        var row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing)));
        Assert.Equal((1, (DateTime?)null, (DateTime?)null, (int?)null, (bool?)null),
            (row.FilingDraftCount, row.UnfiledArrestAtUtc, row.FilingInCustodySinceUtc, row.DaysInCustodyUnfiled, row.IsInCustodyFilingOverdue));
        var hidden = Assert.Single((await FilingsAsync(s.CaseId)).Filings);
        Assert.Equal(((int?)null, (Guid?)null, true), (hidden.DaysInCustody, hidden.ArrestId, hidden.NamesHiddenArrest));

        // Filing stores the packet the prosecutor is given: it is refused rather than built without the arrest it names.
        // Nor can the draft be changed (dropping its arrest) or discarded (to start one without it) by this reader.
        Assert.Equal(CaseFilingSupport.HiddenArrest, (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413")))).Message);
        Assert.Equal(CaseFilingSupport.HiddenArrest, (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new UpdateCaseFilingCommand(filingId, s.DefendantId, null, s.OfficeId, CaseFilings.InCustody,
                [new FilingChargeInput(s.ChargeId, 2)])))).Message);
        Assert.Equal(CaseFilingSupport.HiddenArrest, (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new DiscardCaseFilingCommand(filingId)))).Message);

        _actor.Withheld = [];
        var kept = Assert.Single((await FilingsAsync(s.CaseId)).Filings);
        Assert.Equal((CaseFilings.Draft, (Guid?)s.ArrestId, false), (kept.Status, kept.ArrestId, kept.NamesHiddenArrest));
    }

    [Fact]
    public async Task A_filing_naming_an_arrest_outside_the_readers_arrest_scope_is_withheld_and_refused_as_an_unreadable_one()
    {
        // Roadmap 1.3, PR 5: another sergeant reads arrests at own scope, and did not make this arrest. The packet the
        // prosecutor is given is never built without the arrest it names, whoever builds it.
        var s = await FilingSetupAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);

        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        _actor.Scopes[Permissions.ArrestRead] = PermissionScope.Own;
        var hidden = Assert.Single((await FilingsAsync(s.CaseId)).Filings);
        Assert.Equal(((Guid?)null, true), (hidden.ArrestId, hidden.NamesHiddenArrest));
        Assert.Equal(CaseFilingSupport.HiddenArrest, (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new ExportFilingPacketCommand(filingId, null)))).Message);
        Assert.Equal(CaseFilingSupport.HiddenArrest, (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0414")))).Message);
        Assert.Equal(CaseFilingSupport.HiddenArrest, (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new DiscardCaseFilingCommand(filingId)))).Message);

        // Reading arrests agency-wide again, the sergeant is given the packet with the arrest in it.
        _actor.Scopes.Clear();
        Assert.Equal((Guid?)s.ArrestId, Assert.Single((await FilingsAsync(s.CaseId)).Filings).ArrestId);
        await Send(new ExportFilingPacketCommand(filingId, null));
    }

    [Fact]
    public async Task The_packet_gives_the_prosecutor_the_arrests_numbers_and_the_officers_of_record()
    {
        // Post-MVP item 5, D10. The arrest names no arresting officer yet, so the packet says so, not who typed it in.
        var s = await FilingSetupAsync();
        ArrestChargeLink first, second;
        await using (var db = CreateDb())
        {
            first = new ArrestChargeLink(JurisdictionId, s.ArrestId, s.ChargeId, DetectiveA, 1, 98, new DateOnly(2026, 11, 2), true);
            second = new ArrestChargeLink(JurisdictionId, s.ArrestId, s.ChargeId, DetectiveA, 2, 2);
            var numbers = new ArrestTracking(JurisdictionId, AgencyA, s.ArrestId);
            numbers.Set("B-118", "123456789X", "5123456", [first, second], [(first.Id, ["A001"])], StateProfile.FromConfigValue("TX").ArrestTracking, DetectiveA);
            db.AddRange(first, second, numbers);
            await db.SaveChangesAsync();
        }

        // The form lists the charge once, with the counts of both its lines, up to the most a filing takes.
        var option = Assert.Single(Assert.Single((await FilingsAsync(s.CaseId)).Arrests!).Charges);
        Assert.Equal((s.ChargeId, CaseFiling.MaxCounts), (option.ChargeId, option.Counts));

        var filingId = await StartFilingAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0415"));

        FilingPacket packet;
        await using (var db = CreateDb())
            packet = FilingPacket.Deserialize((await db.CaseFilingPackets.SingleAsync(p => p.FilingId == filingId)).Content);
        Assert.Equal([new("Booking number", "B-118"), new("Tracking number (TRN)", "123456789X"), new("State ID number (SID)", "05123456")], packet.Arrest!.Numbers!);
        Assert.Null(packet.Arrest.ArrestingOfficer);
        Assert.Contains(new FilingPacketOfficer("Arresting officer", "Not named"), packet.Officers);
        Assert.Equal(["Arrested for 98 counts, offense date 11/02/2026, TRS A001, family violence"], Assert.Single(packet.Charges).ArrestLines!);
    }

    private static string? DefendantCell(RecordReport report) => Assert.Single(Assert.IsType<ReportTable>(Assert.Single(
        report.Sections.Single(x => x.Code == PrintSections.Filings).Blocks, b => b is ReportTable)).Rows)[1];

    [Fact]
    public async Task A_defendant_whose_arrest_another_linked_report_makes_a_juveniles_is_marked_on_the_case_report()
    {
        // As below, but the date is an incident's that the arrest is only linked to: neither the case nor the arrest's own dates have it.
        var s = await FilingSetupAsync();
        await StartFilingAsync(s);
        var earlierId = (await CreateOpenIncidentAsync()).Id;
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == earlierId).ExecuteUpdateAsync(x => x
                .SetProperty(i => i.OccurredOn, new DateTime(2006, 6, 1, 17, 0, 0, DateTimeKind.Utc)).SetProperty(i => i.OccurredOnOffsetMinutes, (short?)-300));
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, earlierId, s.ArrestId, DetectiveA));
            await db.SaveChangesAsync();
        }

        var report = await Send(new PrintCaseReportCommand(CaseId: s.CaseId, Sections: [PrintSections.Filings]));
        Assert.EndsWith("(JUVENILE)", DefendantCell(report));
        Assert.True(report.Header.ContainsJuvenile);
    }

    [Fact]
    public async Task A_defendant_who_was_a_child_on_a_charges_offense_date_is_marked_on_the_packet_and_the_case_report()
    {
        // Born 2 April 1990: an adult on the incident's date and at the arrest, sixteen on the charge's.
        var s = await FilingSetupAsync();
        var filingId = await StartFilingAsync(s);
        Task<RecordReport> ReportAsync() => Send(new PrintCaseReportCommand(CaseId: s.CaseId, Sections: [PrintSections.Filings]));
        Assert.DoesNotContain("(JUVENILE)", DefendantCell(await ReportAsync()));
        await using (var db = CreateDb())
        {
            db.Add(new ArrestChargeLink(JurisdictionId, s.ArrestId, s.ChargeId, DetectiveA, 1, 1, new DateOnly(2006, 6, 1)));
            await db.SaveChangesAsync();
        }

        var report = await ReportAsync();
        Assert.EndsWith("(JUVENILE)", DefendantCell(report));
        Assert.True(report.Header.ContainsJuvenile);

        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0415"));
        await using var read = CreateDb();
        var packet = FilingPacket.Deserialize((await read.CaseFilingPackets.SingleAsync(p => p.FilingId == filingId)).Content);
        Assert.True(packet.Defendant.IsJuvenile);
        Assert.Contains(packet.Notices, n => n.StartsWith("Contains information about a person under", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_packet_names_each_reports_answering_officer_and_not_the_others()
    {
        var s = await FilingSetupAsync();
        await using (var db = CreateDb())
        {
            var arrest = OfficerOwner.Of(await db.Arrests.SingleAsync(a => a.Id == s.ArrestId));
            var incident = OfficerOwner.Of(await db.Incidents.SingleAsync(i => i.Id == s.Incident.Id));
            await db.OfficersOfRecord.Where(o => o.OwnerId == arrest.Id || o.OwnerId == incident.Id).ExecuteDeleteAsync();
            OfficerOfRecord Named(OfficerOwner owner, string role, string name, string badge, int position) =>
                OfficerOfRecord.ForUser(owner, role, Guid.NewGuid(), name, badge, position, DetectiveA, DateTime.UtcNow);
            db.OfficersOfRecord.AddRange(
                Named(incident, OfficerOfRecordRoles.Assisting, "Ann Assisting", "11", 0), Named(incident, OfficerOfRecordRoles.Reporting, "Rae Reporting", "12", 1),
                Named(arrest, OfficerOfRecordRoles.Transporting, "Tom Transporting", "13", 0), Named(arrest, OfficerOfRecordRoles.Arresting, "Ari Arresting", "14", 1));
            await db.SaveChangesAsync();
        }

        var filingId = await StartFilingAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0415"));

        await using var read = CreateDb();
        var packet = FilingPacket.Deserialize((await read.CaseFilingPackets.SingleAsync(p => p.FilingId == filingId)).Content);
        Assert.Equal("Ari Arresting (#14)", packet.Arrest!.ArrestingOfficer);
        Assert.Contains(new FilingPacketOfficer("Reporting officer", "Rae Reporting (#12)"), packet.Officers);
        Assert.Contains(new FilingPacketOfficer("Arresting officer", "Ari Arresting (#14)"), packet.Officers);
    }

    [Fact]
    public async Task A_reader_who_cannot_read_names_gets_the_case_report_with_the_defendant_Not_shown()
    {
        var s = await FilingSetupAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await StartFilingAsync(s);

        // A withheld value is not printed as none (the rule book): the defendant cell says it is not shown.
        _actor.Withheld = [Permissions.NameRead];
        Assert.StartsWith("Not shown", DefendantCell(await Send(new PrintCaseReportCommand(CaseId: s.CaseId, Sections: [PrintSections.Filings]))));
        _actor.Withheld = [];
        Assert.DoesNotContain("Not shown", DefendantCell(await Send(new PrintCaseReportCommand(CaseId: s.CaseId, Sections: [PrintSections.Filings]))));
    }

    [Fact]
    public async Task A_reader_who_cannot_read_incidents_is_not_shown_the_arrests_incident_and_saving_keeps_it()
    {
        var s = await FilingSetupAsync();
        var (other, _) = await AssignedCaseAsync(DetectiveA);

        // Roadmap 1.3: the arrest page shows no incident to this reader, so the save it sends names none. The arrest
        // keeps its primary incident, and linking another is refused.
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        _actor.Withheld = [Permissions.IncidentRead];
        var arrest = (await Send(new GetArrestByIdQuery(s.ArrestId)))!;
        Assert.Equal(((Guid?)null, (long?)null), (arrest.PrimaryIncidentId, arrest.PrimaryIncidentRecordNumber));

        await Send(new AcquireArrestLockCommand(s.ArrestId));
        await Send(Versioned(new SaveArrestPageCommand(s.ArrestId, s.DefendantId, arrest.ArrestedAt, null, arrest.ArrestNum)));
        await using (var db = CreateDb())
            Assert.Equal(s.Incident.Id, (await db.Arrests.SingleAsync(a => a.Id == s.ArrestId)).PrimaryIncidentId);

        // Another incident sent by this reader is ignored: the arrest keeps the one it has.
        await Send(Versioned(new SaveArrestPageCommand(
            s.ArrestId, s.DefendantId, arrest.ArrestedAt, null, arrest.ArrestNum, PrimaryIncidentId: other.Id)));
        await using (var db = CreateDb())
            Assert.Equal(s.Incident.Id, (await db.Arrests.SingleAsync(a => a.Id == s.ArrestId)).PrimaryIncidentId);

        // A reader who can read incidents moves it.
        _actor.Withheld = [];
        await Send(Versioned(new SaveArrestPageCommand(
            s.ArrestId, s.DefendantId, arrest.ArrestedAt, null, arrest.ArrestNum, PrimaryIncidentId: other.Id)));
        await using (var db = CreateDb())
            Assert.Equal(other.Id, (await db.Arrests.SingleAsync(a => a.Id == s.ArrestId)).PrimaryIncidentId);
    }

    [Fact]
    public async Task An_arrest_puts_the_case_in_To_file_and_filing_sends_the_packet_and_moves_the_case()
    {
        var s = await FilingSetupAsync();

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var waiting = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing)));
        Assert.NotNull(waiting.UnfiledArrestAtUtc);
        Assert.Equal(1, (await Send(new GetCaseQueueCountsQuery())).ToFile);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);

        var draft = Assert.Single((await FilingsAsync(s.CaseId)).Filings);
        Assert.Equal((1, CaseFilings.Draft, "DOYLE, MARTIN J"), (draft.Number, draft.Status, draft.DefendantName));
        Assert.Equal(("BURGLARY OF BUILDING", "PC 30.02(c)(1)", "State jail felony", 2),
            (draft.Charges[0].OffenseName, draft.Charges[0].Statute, draft.Charges[0].Level, draft.Charges[0].Counts));
        Assert.Equal(PicklistDefaults.For(PicklistTypes.FilingChecklistItem).Count, draft.UnansweredChecklistCount);
        Assert.Equal(2, draft.DaysInCustody);

        // Still in "To file": now as an in-custody draft, the custody clock running from the arrest.
        var row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing)));
        Assert.Equal((1, (DateTime?)null), (row.FilingDraftCount, row.UnfiledArrestAtUtc));
        Assert.Equal(2, row.DaysInCustodyUnfiled);

        var disclosure = await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0412"));
        Assert.Equal(1, disclosure);

        var filed = Assert.Single((await FilingsAsync(s.CaseId)).Filings);
        Assert.Equal((CaseFilings.Filed, "CR-26-0412", "Email"), (filed.Status, filed.ProsecutorCaseNumber, filed.MethodLabel));
        Assert.Equal(2, Assert.Single(filed.Disclosures).ItemCount);
        Assert.Empty(filed.Undisclosed);

        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Filing)));
        var mine = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Mine)));
        Assert.Equal((nameof(CaseStatus.PendingProsecution), 1), (mine.Status, mine.FilingsAwaitingDecision));

        // The packet is the stored copy: the report, the log entry, the charges and the certification.
        var packet = await Send(new ExportFilingPacketCommand(filingId, 1));
        Assert.False(packet.IsPreview);
        Assert.Equal("District Attorney", packet.ProsecutorOffice);
        Assert.Equal("DOYLE, MARTIN J", packet.Defendant.Name);
        Assert.Equal("In custody", packet.CustodyStatus);
        Assert.Equal("A26-0099", packet.Arrest!.ArrestNumber);
        Assert.Equal("Rear door pried; Doyle seen leaving.", Assert.Single(packet.Narratives).Content);
        Assert.Equal("Interviewed the bartender.", Assert.Single(packet.Activities).Summary);
        Assert.Contains("Article 39.14", packet.Statement!.Text);
        Assert.Contains(packet.Notices, n => n.StartsWith("Checklist items not answered"));

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.RecordType == "Case").ToListAsync();
        Assert.Contains(audit, a => a.ActionType == "Filed" && a.AgencyId == AgencyA);
        Assert.Contains(audit, a => a.ActionType == "FilingPacketExported");
        Assert.DoesNotContain(audit, a => AuditLogValues.WithoutValues(a.Payload) is var said && (said.Contains("DOYLE") || said.Contains("bartender")));
        Assert.Single(await db.CaseFilingPackets.IgnoreQueryFilters().ToListAsync());

        // Roadmap 1.4 PR 4c: the export is an Export access row naming the filing and every record the packet sends out,
        // so "who exported this record" can be answered. What it names is never part of the packet itself.
        var export = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Category == nameof(AuditKind.Export) && a.RequestName == nameof(ExportFilingPacketCommand)).ToListAsync());
        Assert.Equal(AuditOutcomes.Succeeded, export.Outcome);
        var named = await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(x => x.AuditEntryId == export.Id).ToListAsync();
        Assert.Contains(named, x => x.RecordType == AuditSubjects.CaseFiling && x.RecordId == filingId);
        Assert.Contains(named, x => x.RecordType == AuditSubjects.Case && x.RecordId == s.CaseId);
        Assert.Contains(named, x => x.RecordType == AuditSubjects.Incident && x.RecordId == s.Incident.Id && x.RecordNumber == packet.IncidentRecordNumber);
        Assert.Contains(named, x => x.RecordType == AuditSubjects.Name && x.RecordId == s.DefendantId);
        Assert.Contains(named, x => x.RecordType == AuditSubjects.Arrest && x.RecordId == s.ArrestId);
        Assert.Contains(named, x => x.RecordType == AuditSubjects.Narrative && x.RecordNumber == Assert.Single(packet.Narratives).RecordNumber);
        Assert.DoesNotContain(nameof(FilingPacket.ExportedRecords), packet.Serialize());
        Assert.DoesNotContain(nameof(FilingPacket.ExportedRecords), System.Text.Json.JsonSerializer.Serialize(packet, System.Text.Json.JsonSerializerOptions.Web));
    }

    [Fact]
    public async Task Later_supplements_and_struck_entries_are_listed_until_disclosed()
    {
        var s = await FilingSetupAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.Portal, true));

        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, s.Incident.Id, "Lab supplement", "Prints on the door match Doyle."));
        await Send(new StrikeCaseActivityCommand(s.ActivityId, "Wrong witness name."));

        var filing = Assert.Single((await FilingsAsync(s.CaseId)).Filings);
        Assert.Collection(filing.Undisclosed.OrderBy(u => u.ItemType),
            activity => Assert.Equal((CaseFilings.ActivityItem, true, (int?)1), (activity.ItemType, activity.IsChanged, activity.LastDisclosureNumber)),
            narrative => Assert.Equal((CaseFilings.NarrativeItem, false), (narrative.ItemType, narrative.IsChanged)));

        Assert.Equal(2, await Send(new DiscloseToProsecutorCommand(filingId, Certified: true)));
        Assert.Empty(Assert.Single((await FilingsAsync(s.CaseId)).Filings).Undisclosed);

        var supplemental = await Send(new ExportFilingPacketCommand(filingId, 2));
        Assert.True(supplemental.IsSupplemental);
        Assert.Equal("Lab supplement", Assert.Single(supplemental.Narratives).Title);
        var struck = Assert.Single(supplemental.Activities);
        Assert.Equal("Changed since disclosure 1", struck.ChangeNote);
        Assert.Contains("Wrong witness name.", struck.Struck);

        // Nothing new: nothing to send.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new DiscloseToProsecutorCommand(filingId, true)));
    }

    [Fact]
    public async Task A_returned_filing_reactivates_the_case_becomes_a_task_and_is_refiled_as_a_new_filing()
    {
        var s = await FilingSetupAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        await Send(new UpdateCaseFilingCommand(filingId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId)], [new FilingChecklistInput("LabResults", CaseFilings.ChecklistPending, "Prints at DPS")]));
        await Send(new FileCaseCommand(filingId, CaseFilings.Portal, true));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new RecordFilingDecisionCommand(filingId, CaseFilings.Returned, Note: "Need the print comparison report.",
            TaskTypeCode: "LabSubmission", TaskDueOn: AgencyToday().AddDays(7)));

        var row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing)));
        Assert.Equal((nameof(CaseStatus.Active), true), (row.Status, row.FilingNeedsRefiling));

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var task = Assert.Single(await Send(new GetMyCaseTasksQuery()));
        Assert.Equal("Prosecutor returned filing 1: Need the print comparison report.", task.Task.Instructions);

        var refiledId = await StartFilingAsync(s, refiles: filingId);
        var filings = (await FilingsAsync(s.CaseId)).Filings;
        Assert.Equal((1, (int?)2), (filings[0].Number, filings[0].RefiledByNumber));
        var refiled = filings.Single(f => f.Id == refiledId);
        Assert.Equal((2, (int?)1), (refiled.Number, refiled.RefilesNumber));
        Assert.Equal(CaseFilings.ChecklistPending, refiled.Checklist.Single(c => c.ItemCode == "LabResults").Answer);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.False(Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing))).FilingNeedsRefiling);
    }

    [Fact]
    public async Task A_declined_filing_returns_the_case_to_Active_and_open_filings_block_closing()
    {
        var s = await FilingSetupAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.HandDelivery, true));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CloseCaseCommand(s.CaseId, CaseDispositions.ClearedByArrest, "Arrested and filed.")));
        Assert.Equal("case.open-filings", ex.Code);

        await Send(new RecordFilingDecisionCommand(filingId, CaseFilings.Declined, CaseFilings.InsufficientEvidence, "No ID on video."));
        var filing = Assert.Single((await FilingsAsync(s.CaseId)).Filings);
        Assert.Equal(("Insufficient evidence", "No ID on video."), (filing.DeclineReasonLabel, filing.DecisionNote));

        await Send(new CloseCaseCommand(s.CaseId, CaseDispositions.ProsecutionDeclined, "DA declined: insufficient evidence."));
        Assert.Single(await Send(new GetCasesQuery(CaseQueue.Closed)));
    }

    [Fact]
    public async Task Accepting_on_different_charges_keeps_both_lists()
    {
        var s = await FilingSetupAsync();
        Guid reduced;
        await using (var db = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "CRIMINAL TRESPASS", "Trespass", "B", "Society", "90J",
                OffenseLevel.ClassBMisdemeanor, false, "PC", "30.05(d)", "57070001");
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            reduced = charge.Id;
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.Portal, true));
        await Send(new RecordFilingDecisionCommand(filingId, CaseFilings.Accepted, ProsecutorCaseNumber: "M-26-1182",
            AcceptedCharges: [new FilingChargeInput(reduced)]));

        var filing = Assert.Single((await FilingsAsync(s.CaseId)).Filings);
        Assert.Equal("BURGLARY OF BUILDING", Assert.Single(filing.Charges).OffenseName);
        Assert.Equal("CRIMINAL TRESPASS", Assert.Single(filing.AcceptedCharges).OffenseName);
        Assert.Equal("M-26-1182", filing.ProsecutorCaseNumber);
        Assert.Equal(nameof(CaseStatus.PendingProsecution), Assert.Single(await Send(new GetCasesQuery(CaseQueue.Mine))).Status);
    }

    [Fact]
    public async Task A_filing_on_an_older_offense_takes_a_first_list_charge_but_not_one_a_later_list_added()
    {
        // Specification 1.2, section 2A: the first DPS list imported (version 20, 2025-09-01) says the
        // code was in force from then on, not that the offense began then; version 21 added a code.
        var s = await FilingSetupAsync();
        Guid firstList, addedLater;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == s.Incident.Id);
            db.Entry(incident).Property(i => i.OccurredOn).CurrentValue = new DateTime(2024, 6, 15, 18, 0, 0, DateTimeKind.Utc);
            var burglary = Charge.FromDpsList(JurisdictionId, AgencyA, "22990001", "BURGLARY OF BUILDING", "PC", "30.02(c)(1)",
                OffenseLevel.StateJailFelony, 20, new DateOnly(2025, 9, 1));
            var newOffense = Charge.FromDpsList(JurisdictionId, AgencyA, "73990999", "NEW OFFENSE", "PC", "1.01",
                OffenseLevel.ClassBMisdemeanor, 21, new DateOnly(2027, 9, 1));
            db.Charges.AddRange(burglary, newOffense);
            await db.SaveChangesAsync();
            (firstList, addedLater) = (burglary.Id, newOffense.Id);
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(firstList, 1)], null));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
                [new FilingChargeInput(addedLater, 1)], null)));
        Assert.Contains("was not in effect on the offense date", refused.Message);
    }

    [Fact]
    public async Task A_filing_refuses_an_agency_charge_before_its_statutes_date_and_takes_it_after()
    {
        // Specification 1.2, section 2A: an agency-defined row's statute dates are a known start.
        // PC 38.02(b-1), the detained driver's refusal to identify, took effect 2023-09-01 (S.B. 1551).
        var s = await FilingSetupAsync();
        Guid dated;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == s.Incident.Id);
            db.Entry(incident).Property(i => i.OccurredOn).CurrentValue = new DateTime(2022, 6, 15, 18, 0, 0, DateTimeKind.Utc);
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "FAIL TO ID DETAINED DRIVER", "All Other Offenses", "B",
                "Society", "90Z", OffenseLevel.ClassCMisdemeanor, true, "PC", "38.02(b-1)");
            charge.SetEffectivePeriod(new DateOnly(2023, 9, 1), null);
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            dated = charge.Id;
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
                [new FilingChargeInput(dated, 1)], null)));
        Assert.Contains("was not in effect on the offense date", refused.Message);

        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == s.Incident.Id);
            db.Entry(incident).Property(i => i.OccurredOn).CurrentValue = new DateTime(2024, 6, 15, 18, 0, 0, DateTimeKind.Utc);
            await db.SaveChangesAsync();
        }
        await Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(dated, 1)], null));
    }

    /// <summary>Makes the defendant 17 on the offense date: an adult in Texas, a juvenile where the age is 18.</summary>
    private async Task MakeDefendantSeventeenAsync(FilingSetup s)
    {
        await using var db = CreateDb();
        var occurredOn = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-3).AddHours(18), DateTimeKind.Utc);
        var incident = await db.Incidents.SingleAsync(i => i.Id == s.Incident.Id);
        db.Entry(incident).Property(i => i.OccurredOn).CurrentValue = occurredOn;
        var defendant = await db.Names.SingleAsync(n => n.Id == s.DefendantId);
        db.Entry(defendant).Property(n => n.DateOfBirth).CurrentValue = occurredOn.Date.AddYears(-17).AddDays(-30);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_Texas_agency_cites_article_39_14_and_treats_a_17_year_old_as_an_adult()
    {
        var s = await FilingSetupAsync();
        await MakeDefendantSeventeenAsync(s);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true));

        var packet = await Send(new ExportFilingPacketCommand(filingId, 1));
        Assert.Contains("under Article 39.14, Code of Criminal Procedure,", packet.Statement!.Text);
        Assert.Equal(StateProfile.TexasFilingStatementAuthority, packet.Statement.Authority);
        Assert.False(packet.Defendant.IsJuvenile);
        // But for what every packet says it never holds, another juvenile's arrest among it.
        Assert.DoesNotContain(packet.Notices.Where(n => !n.StartsWith("Not in this packet: ", StringComparison.Ordinal)), n => n.Contains("juvenile"));
    }

    [Fact]
    public async Task An_agency_in_another_state_cites_its_own_disclosure_law_and_juvenile_age()
    {
        var s = await FilingSetupAsync("CA");
        await MakeDefendantSeventeenAsync(s);
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "CA"));
            await db.SaveChangesAsync();
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var first = await StartFilingAsync(s);
        await Send(new FileCaseCommand(first, CaseFilings.Email, Certified: true));

        // No disclosure law on file for California: the statement cites none, and no Texas statute.
        var packet = await Send(new ExportFilingPacketCommand(first, 1));
        Assert.DoesNotContain("39.14", packet.Statement!.Text);
        Assert.Contains("required to be disclosed to the defendant have been disclosed", packet.Statement.Text);
        Assert.Null(packet.Statement.Authority);
        Assert.True(packet.Defendant.IsJuvenile);
        Assert.Contains(packet.Notices, n => n.Contains("under 18 on the offense date"));
    }

    [Fact]
    public async Task An_agency_sets_the_disclosure_law_and_adult_age_its_state_uses()
    {
        var s = await FilingSetupAsync("CA");
        await MakeDefendantSeventeenAsync(s);
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "CA"));
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.CaseFilingDisclosureLaw, "Penal Code section 1054.1"));
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AdultCriminalAge, "17"));
            await db.SaveChangesAsync();
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true));

        var packet = await Send(new ExportFilingPacketCommand(filingId, 1));
        Assert.Contains("required to be disclosed to the defendant under Penal Code section 1054.1, have been disclosed", packet.Statement!.Text);
        Assert.Equal("Disclosure under Penal Code section 1054.1.", packet.Statement.Authority);
        Assert.False(packet.Defendant.IsJuvenile);
    }

    [Fact]
    public async Task Block_mode_needs_every_checklist_item_answered()
    {
        var s = await FilingSetupAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.CaseFilingChecklistMode, CaseFilingChecklistModes.Block));
            await db.SaveChangesAsync();
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new FileCaseCommand(filingId, CaseFilings.Portal, true)));
        Assert.Equal("case.filing.checklist", ex.Code);

        var answers = PicklistDefaults.For(PicklistTypes.FilingChecklistItem)
            .Select(d => new FilingChecklistInput(d.Value, CaseFilings.ChecklistNotApplicable))
            .ToList();
        await Send(new UpdateCaseFilingCommand(filingId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId)], answers));
        await Send(new FileCaseCommand(filingId, CaseFilings.Portal, true));
        Assert.Equal(CaseFilings.Filed, Assert.Single((await FilingsAsync(s.CaseId)).Filings).Status);
    }

    [Fact]
    public async Task Block_mode_stops_on_a_checklist_item_added_after_the_draft()
    {
        var s = await FilingSetupAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.CaseFilingChecklistMode, CaseFilingChecklistModes.Block));
            await db.SaveChangesAsync();
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        var answers = PicklistDefaults.For(PicklistTypes.FilingChecklistItem)
            .Select(d => new FilingChecklistInput(d.Value, CaseFilings.ChecklistNotApplicable))
            .ToList();
        await Send(new UpdateCaseFilingCommand(filingId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId)], answers));

        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.FilingChecklistItem, "JailCall", "Jail call recordings", 999));
            await db.SaveChangesAsync();
        }

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new FileCaseCommand(filingId, CaseFilings.Portal, true)));
        Assert.Equal("case.filing.checklist", ex.Code);
    }

    [Fact]
    public async Task A_filing_takes_only_charges_of_the_agencys_state_but_keeps_those_it_carries()
    {
        var s = await FilingSetupAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var draft = await StartFilingAsync(s);

        Guid california;
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "CA"));
            var charge = new Charge(JurisdictionId, AgencyA, "CA", "TRESPASS", "Trespass", "B", "Society", "90J",
                OffenseLevel.MisdemeanorUnspecified, false, "PC", "602");
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            california = charge.Id;
        }

        // A new filing cannot cite the Texas burglary for a California case.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => StartFilingAsync(s));
        Assert.Contains("\"BURGLARY OF BUILDING\" follows Texas law", ex.Message);

        // The draft filed before the change keeps the Texas charge it carries, and can add a California one.
        await Send(new UpdateCaseFilingCommand(draft, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId), new FilingChargeInput(california)], []));
        await Send(new FileCaseCommand(draft, CaseFilings.Portal, true));

        // The prosecutor cannot be recorded as accepting a Texas charge the filing did not carry.
        Guid texasTrespass;
        await using (var db = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "CRIMINAL TRESPASS", "Trespass", "B", "Society", "90J",
                OffenseLevel.ClassBMisdemeanor, false, "PC", "30.05(d)", "57070001");
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            texasTrespass = charge.Id;
        }
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RecordFilingDecisionCommand(draft, CaseFilings.Accepted,
            AcceptedCharges: [new FilingChargeInput(texasTrespass)])));

        await Send(new RecordFilingDecisionCommand(draft, CaseFilings.Accepted,
            AcceptedCharges: [new FilingChargeInput(s.ChargeId), new FilingChargeInput(california)]));
        var filing = Assert.Single((await FilingsAsync(s.CaseId)).Filings);
        Assert.Equal(["BURGLARY OF BUILDING", "TRESPASS"], filing.AcceptedCharges.Select(c => c.OffenseName));
    }

    [Fact]
    public async Task Accepting_as_filed_works_after_the_charge_is_deactivated()
    {
        var s = await FilingSetupAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.Portal, true));

        // Unticking every charge is not an acceptance of the charges as filed.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new RecordFilingDecisionCommand(filingId, CaseFilings.Accepted, AcceptedCharges: [])));

        await using (var db = CreateDb())
        {
            var charge = await db.Charges.SingleAsync(c => c.Id == s.ChargeId);
            charge.Deactivate();
            await db.SaveChangesAsync();
        }

        await Send(new RecordFilingDecisionCommand(filingId, CaseFilings.Accepted,
            AcceptedCharges: [new FilingChargeInput(s.ChargeId, 2)]));

        var filing = Assert.Single((await FilingsAsync(s.CaseId)).Filings);
        Assert.Equal(CaseFilings.Accepted, filing.Status);
        var accepted = Assert.Single(filing.AcceptedCharges);
        Assert.Equal(("BURGLARY OF BUILDING", 2), (accepted.OffenseName, accepted.Counts));
    }

    [Fact]
    public async Task A_filing_keeps_a_retired_charge_already_on_the_record_but_takes_no_new_one()
    {
        var s = await FilingSetupAsync();
        Guid fraud, embezzlement;
        await using (var db = CreateDb())
        {
            // The arrest was charged with the generic Fraud row, since retired (#210). Another retired row it never carried.
            var onArrest = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "Fraud", "Part II", "Group A", "Property", "26A",
                OffenseLevel.MisdemeanorUnspecified, false);
            var other = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "Embezzlement", "Part II", "Group A", "Property", "270",
                OffenseLevel.MisdemeanorUnspecified, false);
            onArrest.Deactivate();
            other.Deactivate();
            db.Charges.AddRange(onArrest, other);
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, s.ArrestId, onArrest.Id, ReportingOfficer));
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, s.ArrestId, s.ChargeId, ReportingOfficer));
            await db.SaveChangesAsync();
            (fraud, embezzlement) = (onArrest.Id, other.Id);
        }
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);

        // Without the arrest that carries it, the retired charge is a new addition, and is refused by name.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new StartCaseFilingCommand(
            s.CaseId, s.DefendantId, null, s.OfficeId, CaseFilings.AtLargeNoWarrant, [new FilingChargeInput(fraud)])));
        Assert.Equal(Retired("Fraud"), ex.Message);

        // A charge not in the catalog at all is not named.
        ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new StartCaseFilingCommand(
            s.CaseId, s.DefendantId, null, s.OfficeId, CaseFilings.AtLargeNoWarrant, [new FilingChargeInput(Guid.NewGuid())])));
        Assert.Equal("Choose each charge from the active charge catalog.", ex.Message);

        // The form starts a filing from the arrest's charges, the retired one among them, and the case can be filed on them.
        var arrest = Assert.Single((await FilingsAsync(s.CaseId)).Arrests);
        Assert.Contains(arrest.Charges, c => c.ChargeId == fraud);
        var draft = await Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            arrest.Charges.Select(c => new FilingChargeInput(c.ChargeId)).ToList()));

        // A retired charge neither the filing nor the arrest carries is not added.
        ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateCaseFilingCommand(draft, s.DefendantId, s.ArrestId,
            s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(fraud), new FilingChargeInput(embezzlement)], [])));
        Assert.Equal(Retired("Embezzlement"), ex.Message);

        // The draft keeps the charge it carries when saved, even with the arrest taken off, and files with it.
        await Send(new UpdateCaseFilingCommand(draft, s.DefendantId, null, s.OfficeId, CaseFilings.OnBond,
            [new FilingChargeInput(s.ChargeId), new FilingChargeInput(fraud)], []));
        await Send(new FileCaseCommand(draft, CaseFilings.Portal, true));

        // Returned, it is refiled on the same charges.
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new RecordFilingDecisionCommand(draft, CaseFilings.Returned, Note: "Need the bank records."));
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var refiled = await Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, null, s.OfficeId, CaseFilings.OnBond,
            [new FilingChargeInput(s.ChargeId), new FilingChargeInput(fraud)], draft));

        var filings = (await FilingsAsync(s.CaseId)).Filings;
        Assert.Equal(["BURGLARY OF BUILDING", "Fraud"], filings.Single(f => f.Id == draft).Charges.Select(c => c.OffenseName));
        Assert.Equal(["BURGLARY OF BUILDING", "Fraud"], filings.Single(f => f.Id == refiled).Charges.Select(c => c.OffenseName));
    }

    [Fact]
    public async Task A_refiling_for_another_defendant_takes_no_retired_charge_from_the_returned_filing()
    {
        var s = await FilingSetupAsync();
        var fraud = await RetiredChargeAsync("Fraud", onArrest: s.ArrestId);
        var accomplice = await AddSuspectAsync(s.Incident, "KEENE", "ROBERT");

        // Doyle's filing, started from his arrest, carries the retired charge, and the prosecutor returns it.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var returned = await Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId), new FilingChargeInput(fraud)]));
        await Send(new FileCaseCommand(returned, CaseFilings.Portal, true));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new RecordFilingDecisionCommand(returned, CaseFilings.Returned, Note: "Need the bank records."));
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);

        // The returned filing is Doyle's record, not his accomplice's: refiled for the accomplice, the retired charge is new.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new StartCaseFilingCommand(
            s.CaseId, accomplice, null, s.OfficeId, CaseFilings.AtLargeNoWarrant,
            [new FilingChargeInput(s.ChargeId), new FilingChargeInput(fraud)], returned)));
        Assert.Equal(Retired("Fraud"), ex.Message);

        // Refiled for Doyle, without the arrest, it keeps the charge.
        var refiled = await Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, null, s.OfficeId, CaseFilings.OnBond,
            [new FilingChargeInput(s.ChargeId), new FilingChargeInput(fraud)], returned));

        var filing = (await FilingsAsync(s.CaseId)).Filings.Single(f => f.Id == refiled);
        Assert.Equal(("DOYLE, MARTIN J", (int?)1), (filing.DefendantName, filing.RefilesNumber));
        Assert.Equal(["BURGLARY OF BUILDING", "Fraud"], filing.Charges.Select(c => c.OffenseName));
    }

    [Fact]
    public async Task A_draft_changed_to_another_defendant_takes_no_retired_charge_with_it()
    {
        var s = await FilingSetupAsync();
        var fraud = await RetiredChargeAsync("Fraud", onArrest: s.ArrestId);
        var accomplice = await AddSuspectAsync(s.Incident, "KEENE", "ROBERT");

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var draft = await Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId), new FilingChargeInput(fraud)]));

        // The draft's charges are Doyle's record: changed to name his accomplice, the retired charge is new to the filing.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateCaseFilingCommand(
            draft, accomplice, null, s.OfficeId, CaseFilings.AtLargeNoWarrant,
            [new FilingChargeInput(s.ChargeId), new FilingChargeInput(fraud)])));
        Assert.Equal(Retired("Fraud"), ex.Message);

        // Kept on Doyle's draft, without the arrest, the charge stays.
        await Send(new UpdateCaseFilingCommand(draft, s.DefendantId, null, s.OfficeId, CaseFilings.OnBond,
            [new FilingChargeInput(s.ChargeId), new FilingChargeInput(fraud)]));
        var filing = (await FilingsAsync(s.CaseId)).Filings.Single(f => f.Id == draft);
        Assert.Equal(("DOYLE, MARTIN J", CaseFilings.OnBond), (filing.DefendantName, filing.CustodyStatus));
        Assert.Equal(["BURGLARY OF BUILDING", "Fraud"], filing.Charges.Select(c => c.OffenseName));
    }

    [Fact]
    public async Task A_filing_takes_no_retired_charge_from_an_arrest_that_names_no_one()
    {
        var s = await FilingSetupAsync();
        Guid unnamedArrest;
        await using (var db = CreateDb())
        {
            // A second arrest on the incident, of a person not recorded.
            var arrestedAt = DateTime.SpecifyKind(
                TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow.AddDays(-1), AgencyTimeZone.FromConfigValue(null)), DateTimeKind.Unspecified);
            var arrest = new Arrest(JurisdictionId, AgencyA, null, arrestedAt, "A26-0100", s.Incident.Id);
            db.Arrests.Add(arrest);
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, s.Incident.Id, arrest.Id, ReportingOfficer));
            await db.SaveChangesAsync();
            unnamedArrest = arrest.Id;
        }
        var fraud = await RetiredChargeAsync("Fraud", onArrest: unnamedArrest);
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);

        // The arrest is still accepted for the defendant, but its charges are not on his record.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new StartCaseFilingCommand(
            s.CaseId, s.DefendantId, unnamedArrest, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId), new FilingChargeInput(fraud)])));
        Assert.Equal(Retired("Fraud"), ex.Message);

        var filingId = await Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, unnamedArrest, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId)]));
        await using var check = CreateDb();
        Assert.Equal(unnamedArrest, (await check.CaseFilings.SingleAsync(f => f.Id == filingId)).ArrestId);
    }

    private static string Retired(string offenseName) =>
        $"\"{offenseName}\" is retired from the charge catalog. Remove it or choose an active charge.";

    /// <summary>A Texas catalog row since retired (#210), charged on <paramref name="onArrest"/> when given.</summary>
    private async Task<Guid> RetiredChargeAsync(string offenseName, Guid? onArrest = null)
    {
        await using var db = CreateDb();
        var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, offenseName, "Part II", "Group A", "Property", "26A",
            OffenseLevel.MisdemeanorUnspecified, false);
        charge.Deactivate();
        db.Charges.Add(charge);
        if (onArrest is { } arrestId)
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, arrestId, charge.Id, ReportingOfficer));
        await db.SaveChangesAsync();
        return charge.Id;
    }

    /// <summary>Another suspect on the report, so another possible defendant on the case.</summary>
    private async Task<Guid> AddSuspectAsync(Incident incident, string lastName, string firstName)
    {
        await using var db = CreateDb();
        var suspectRole = await db.PicklistItems.SingleAsync(p =>
            p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == "Suspect");
        var name = new Name(JurisdictionId, AgencyA, NameTypes.Person, lastName, firstName, null, null, null,
            new DateTime(1992, 8, 14), null, null, null, null, null, null, null, null, null, null, null, true, null);
        db.Names.Add(name);
        db.NameInvolvements.Add(new NameInvolvement(JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, incident.Id,
            name.Id, suspectRole.Id, incident.OccurredOn, 2, ReportingOfficer));
        await db.SaveChangesAsync();
        return name.Id;
    }

    [Fact]
    public async Task A_filing_takes_no_charge_of_another_agencys_catalog()
    {
        // Roadmap 1.3, D32: charges are each agency's own catalog. Agency B's row of the same offense, in the same state,
        // is refused as if it did not exist, starting a filing and adding it to one.
        var s = await FilingSetupAsync();
        Guid otherAgencys;
        await using (var db = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyB, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
                OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990004");
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            otherAgencys = charge.Id;
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
                [new FilingChargeInput(otherAgencys, 1)])));
        Assert.Equal("Charge not found.", refused.Message);

        var filingId = await StartFilingAsync(s);
        refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateCaseFilingCommand(filingId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
                [new FilingChargeInput(s.ChargeId, 2), new FilingChargeInput(otherAgencys, 1)])));
        Assert.Equal("Charge not found.", refused.Message);
        Assert.Equal([s.ChargeId], Assert.Single((await FilingsAsync(s.CaseId)).Filings).Charges.Select(c => c.ChargeId));
    }

    [Fact]
    public async Task Deleting_the_arrest_takes_the_case_out_of_To_file()
    {
        var s = await FilingSetupAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing)));

        await Send(new SoftDeleteArrestCommand(s.ArrestId));
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Filing)));

        await Send(new RestoreArrestCommand(s.ArrestId));
        Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing)));
    }

    [Fact]
    public async Task Filing_checks_who_files_and_what_the_filing_names()
    {
        var s = await FilingSetupAsync();

        // Another detective in the agency doesn't work this case; another agency can't see it.
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => StartFilingAsync(s));

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var stranger = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new StartCaseFilingCommand(s.CaseId, stranger, null, s.OfficeId, CaseFilings.AtLargeNoWarrant, [new FilingChargeInput(s.ChargeId)])));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, null, Guid.NewGuid(), CaseFilings.OnBond, [new FilingChargeInput(s.ChargeId)])));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, null, s.OfficeId, CaseFilings.OnBond, [new FilingChargeInput(Guid.NewGuid())])));

        var filingId = await StartFilingAsync(s);
        ActAs(OtherAgencySergeant, AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new DiscardCaseFilingCommand(filingId)));
        Assert.Null(await Send(new GetCaseFilingsQuery(s.CaseId)));

        // The investigator's own discard keeps the draft, marked.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new DiscardCaseFilingCommand(filingId));
        Assert.Equal(CaseFilings.Discarded, Assert.Single((await FilingsAsync(s.CaseId)).Filings).Status);
        await Assert.ThrowsAsync<DomainException>(() => Send(new ExportFilingPacketCommand(filingId, null)));

        // Roadmap 1.4 PR 4c: a refused export is an attempt too, its Export row naming the filing.
        await using var db = CreateDb();
        var refused = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.RequestName == nameof(ExportFilingPacketCommand)).ToListAsync());
        Assert.Equal((nameof(AuditKind.Export), AuditOutcomes.Rejected, filingId), (refused.Category, refused.Outcome, refused.AggregateId));
    }

    [Fact]
    public async Task A_packets_export_names_every_person_it_prints()
    {
        // Roadmap 1.4 PR 4c (D12): the packet prints the victims' and witnesses' details too, so its Export row names
        // each of them by the name record number the packet prints, stored packets included.
        var s = await FilingSetupAsync();
        long witnessNumber;
        await using (var db = CreateDb())
        {
            var witnessRole = await db.PicklistItems.SingleAsync(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == "Witness");
            var witness = new Name(JurisdictionId, AgencyA, NameTypes.Person, "QUINN", "ROSA", null, null, null,
                new DateTime(1985, 1, 9), null, null, null, null, null, null, null, null, null, null, null, true, null);
            db.Names.Add(witness);
            db.NameInvolvements.Add(new NameInvolvement(JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, s.Incident.Id,
                witness.Id, witnessRole.Id, s.Incident.OccurredOn, 2, ReportingOfficer));
            await db.SaveChangesAsync();
            witnessNumber = await db.Names.Where(n => n.Id == witness.Id).Select(n => n.RecordNumber).SingleAsync();
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true));
        var stored = await Send(new ExportFilingPacketCommand(filingId, 1));
        Assert.Contains(stored.Persons, p => p.Name.StartsWith("QUINN", StringComparison.Ordinal));

        await using var check = CreateDb();
        var row = Assert.Single(await check.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.RequestName == nameof(ExportFilingPacketCommand)).ToListAsync());
        var named = await check.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(x => x.AuditEntryId == row.Id).ToListAsync();
        Assert.Contains(named, x => x.RecordType == AuditSubjects.Name && x.RecordNumber == witnessNumber);
        // The defendant once, by id and number, not again as a person on the report.
        var defendant = Assert.Single(named, x => x.RecordType == AuditSubjects.Name && x.RecordId == s.DefendantId);
        Assert.Equal(stored.Defendant.NameRecordNumber(), defendant.RecordNumber);
        Assert.Single(named, x => x.RecordType == AuditSubjects.Name && x.RecordNumber == defendant.RecordNumber);
    }

    [Fact]
    public async Task The_in_custody_deadline_flags_drafts_and_the_rebuild_reproduces_the_filing_columns()
    {
        var s = await FilingSetupAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.CaseFilingInCustodyDays, "1"));
            await db.SaveChangesAsync();
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        var preview = await Send(new ExportFilingPacketCommand(filingId, null));
        Assert.True(preview.IsPreview);
        Assert.Null(preview.Statement);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var counts = await Send(new GetCaseQueueCountsQuery());
        Assert.Equal((1, 1, 1), (counts.ToFile, counts.ToFileInCustodyOverdue, counts.InCustodyFilingDays));
        var before = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing)));
        Assert.True(before.IsInCustodyFilingOverdue);

        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var after = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing)));
        Assert.Equal(
            (before.FilingDraftCount, before.FilingInCustodySinceUtc, before.UnfiledArrestAtUtc, before.IsInCustodyFilingOverdue),
            (after.FilingDraftCount, after.FilingInCustodySinceUtc, after.UnfiledArrestAtUtc, after.IsInCustodyFilingOverdue));
    }
}

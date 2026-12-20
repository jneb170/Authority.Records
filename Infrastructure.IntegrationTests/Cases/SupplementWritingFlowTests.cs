using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Actions;
using Modules.Records.Application.Incidents.Commands.ArchiveIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentActions;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// Who writes supplements (post-MVP item 3, <c>Documents/specs/supplements-from-the-incident.md</c>): the agency's
/// SupplementWriting choice, each taking in the one before it. By default (Involved) the officers named on the report write
/// supplements on it, from the incident, whatever the scope of their incident.write (an arrest's officers do not: anyone who
/// writes an arrest links it); anyone who may edit it does too; the case's workers always do. None of them reaches a report they cannot see. A writer changes only their
/// own supplements, and never deletes one there. The incident's review and its actions say whether a user may write one now.
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    private static readonly Guid BackupOfficer = Guid.NewGuid();
    private static readonly Guid OtherOfficer = Guid.NewGuid();

    [Fact]
    public async Task By_default_the_backup_officer_named_on_a_closed_report_writes_a_supplement_and_changes_only_their_own()
    {
        var incident = await CreateClosedIncidentAsync();
        await NameOfficerAsync(OfficerOwner.Of(incident), OfficerOfRecordRoles.Assisting, BackupOfficer);

        // A patrol officer: incident.write at own scope, which the backup officer's report does not fall under.
        ActAsPatrol(BackupOfficer);
        Assert.True((await Send(new GetIncidentReviewQuery(incident.Id))).Actions.CanWriteSupplement);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Held the rear door.", AsSupplement: true));
        var supplement = (await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id))).Single(n => n.IsSupplement);
        await Send(Versioned(new UpdateNarrativeContentCommand(supplement.Id, "Supplement", "Held the rear door until K9 arrived.")));

        // The report's own text stays closed to them, and their role deletes no narrative (records.delete).
        var original = (await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id))).Single(n => !n.IsSupplement);
        Assert.Equal("incident.narrative.closed",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireNarrativeLockCommand(original.Id)))).Code);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SoftDeleteNarrativeCommand(supplement.Id)));

        // Someone else who may write supplements on it (the records clerk, who may edit any report) does not change theirs.
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Records);
        var notTheirs = await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireNarrativeLockCommand(supplement.Id)));
        Assert.Equal(("incident.supplement.author", "Only the user who wrote this supplement can change it."), (notTheirs.Code, notTheirs.Message));
    }

    [Fact]
    public async Task By_default_an_officer_on_neither_the_report_nor_its_case_is_told_who_writes_supplements()
    {
        var incident = await CreateClosedIncidentAsync();
        ActAsPatrol(OtherOfficer);

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Text", AsSupplement: true)));
        Assert.Equal("incident.supplement.writer", refused.Code);
        Assert.Equal(
            "This report is closed. Supplements on this report are written by those working its case, those who may edit it, and the officers named on it.",
            refused.Message);

        // The screen is told the same, from the same checks, before anything is typed.
        var review = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.False(review.Actions.CanWriteSupplement);
        Assert.Equal(refused.Message, review.Actions.CannotWriteSupplementReason);
        var actions = await Send(new GetIncidentActionsQuery(incident.Id));
        Assert.Equal((false, "incident.supplement.writer"), (actions!.WriteSupplement.Allowed, actions.WriteSupplement.Code));
    }

    [Fact]
    public async Task An_officer_named_only_on_an_arrest_linked_to_the_report_writes_no_supplement_on_it()
    {
        // Linking an arrest needs only the right to write the arrest, nothing of the report (the security review of this
        // item): an officer's own arrest linked to any report they can read must not let them write on it.
        var incident = await CreateClosedIncidentAsync();
        var arrest = await LinkedArrestAsync(incident);
        await NameOfficerAsync(OfficerOwner.Of(arrest), OfficerOfRecordRoles.Arresting, BackupOfficer);

        ActAsPatrol(BackupOfficer);
        var offered = (await Send(new GetIncidentActionsQuery(incident.Id)))!.WriteSupplement;
        Assert.Equal((false, "incident.supplement.writer"), (offered.Allowed, offered.Code));
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Transported to the jail.", AsSupplement: true)));
        Assert.Equal("incident.supplement.writer", refused.Code);

        // Named on the report itself by its writer, they do.
        await NameOfficerAsync(OfficerOwner.Of(incident), OfficerOfRecordRoles.Assisting, BackupOfficer);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Transported to the jail.", AsSupplement: true));
    }

    [Fact]
    public async Task Nobody_is_offered_a_supplement_on_an_archived_or_deleted_report()
    {
        var archived = await CreateClosedIncidentAsync();
        await NameOfficerAsync(OfficerOwner.Of(archived), OfficerOfRecordRoles.Assisting, BackupOfficer);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ArchiveIncidentCommand(archived.Id));
        ActAsPatrol(BackupOfficer);
        Assert.False((await Send(new GetIncidentReviewQuery(archived.Id))).Actions.CanWriteSupplement);
        Assert.False((await Send(new GetIncidentActionsQuery(archived.Id)))!.WriteSupplement.Allowed);

        // A deleted report is read only by those who may see deleted reports, and offers only its restore.
        var deleted = await CreateClosedIncidentAsync();
        await using (var db = CreateDb())
        {
            (await db.Incidents.SingleAsync(i => i.Id == deleted.Id)).SoftDelete(Sergeant);
            await db.SaveChangesAsync();
        }
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var onDeleted = (await Send(new GetIncidentActionsQuery(deleted.Id)))!.WriteSupplement;
        Assert.Equal((false, RecordActionDto.DeletedCode), (onDeleted.Allowed, onDeleted.Code));
    }

    [Fact]
    public async Task The_case_choice_keeps_the_named_officers_and_the_report_editors_out()
    {
        await SetSupplementWritingAsync(SupplementWriters.Case);
        var incident = await CreateClosedIncidentAsync();
        await NameOfficerAsync(OfficerOwner.Of(incident), OfficerOfRecordRoles.Assisting, BackupOfficer);

        ActAsPatrol(BackupOfficer);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Text", AsSupplement: true)));
        Assert.Equal("incident.supplement.case", refused.Code);
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Records);
        Assert.False((await Send(new GetIncidentReviewQuery(incident.Id))).Actions.CanWriteSupplement);
    }

    [Fact]
    public async Task The_report_writers_choice_admits_anyone_who_writes_reports_and_nobody_else()
    {
        await SetSupplementWritingAsync(SupplementWriters.ReportWriters);
        var incident = await CreateClosedIncidentAsync();

        ActAsPatrol(OtherOfficer);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Saw the van leave.", AsSupplement: true));

        // A role that writes records but not reports (incident.write taken off it) is not admitted.
        ActAsWithPermissions(Guid.NewGuid(), AgencyA,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentWrite), RoleNames.Officer);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Text", AsSupplement: true)));
        Assert.Equal(("incident.supplement.writer", "This report is closed. Supplements are written by those who write reports."),
            (refused.Code, refused.Message));
    }

    [Fact]
    public async Task Naming_an_officer_never_lets_them_supplement_a_report_they_cannot_see()
    {
        await SetSupplementWritingAsync(SupplementWriters.ReportWriters);
        var incident = await CreateClosedIncidentAsync();
        await NameOfficerAsync(OfficerOwner.Of(incident), OfficerOfRecordRoles.Assisting, BackupOfficer);
        await using (var db = CreateDb())
        {
            db.RecordRestrictionLedger.Add(RecordRestriction.Apply(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incident.Id,
                RecordRestrictions.Sensitive, "Officer-involved shooting.", Sergeant, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        // The restriction's flags, as the maintenance pass computes them, with no signed-in user.
        ActAs(Guid.Empty, Guid.Empty);
        await using (var db = CreateDb())
            await new Shared.Infrastructure.Persistence.RecordRestrictionMaintenance(db).RecomputeAsync(null, CancellationToken.None);

        // Neither being named nor the widest choice opens it: it is not found, as any report they cannot see.
        ActAsPatrol(BackupOfficer);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Text", AsSupplement: true)));
        Assert.Null(await Send(new GetIncidentActionsQuery(incident.Id)));
    }

    [Fact]
    public async Task A_supplements_writer_is_its_contributor_and_keeps_sight_of_the_report_once_it_is_restricted()
    {
        // Contributors qualify to see a restricted record (D21 and D44 of roadmap 1.3): writing a supplement on a report
        // the writer can see makes them one, as writing any narrative does. Being named alone does not (the test above).
        var incident = await CreateClosedIncidentAsync();
        await NameOfficerAsync(OfficerOwner.Of(incident), OfficerOfRecordRoles.Assisting, BackupOfficer);
        ActAsPatrol(BackupOfficer);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Held the rear door.", AsSupplement: true));

        await using (var db = CreateDb())
        {
            db.RecordRestrictionLedger.Add(RecordRestriction.Apply(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incident.Id,
                RecordRestrictions.Sensitive, "Officer-involved shooting.", Sergeant, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        ActAs(Guid.Empty, Guid.Empty);
        await using (var db = CreateDb())
            await new Shared.Infrastructure.Persistence.RecordRestrictionMaintenance(db).RecomputeAsync(null, CancellationToken.None);

        ActAsPatrol(BackupOfficer);
        Assert.NotNull(await Send(new GetIncidentActionsQuery(incident.Id)));
        ActAsPatrol(OtherOfficer);
        Assert.Null(await Send(new GetIncidentActionsQuery(incident.Id)));
    }

    [Fact]
    public async Task By_default_the_reports_writer_supplements_it_by_editing_it_even_when_not_named_on_it()
    {
        var incident = await CreateClosedIncidentAsync();
        await using (var db = CreateDb())
        {
            // Their own report, without the officer row its creation wrote: only their own-scope incident.write admits them.
            db.OfficersOfRecord.RemoveRange(db.OfficersOfRecord.Where(o => o.OwnerId == incident.Id));
            await db.SaveChangesAsync();
        }

        ActAsPatrol(ReportingOfficer);
        Assert.True((await Send(new GetIncidentReviewQuery(incident.Id))).Actions.CanWriteSupplement);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Victim called back.", AsSupplement: true));
    }

    [Fact]
    public async Task By_default_a_named_officer_whose_role_writes_no_reports_writes_no_supplement()
    {
        var incident = await CreateClosedIncidentAsync();
        await NameOfficerAsync(OfficerOwner.Of(incident), OfficerOfRecordRoles.Assisting, BackupOfficer);

        ActAsWithPermissions(BackupOfficer, AgencyA,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentWrite), RoleNames.Officer);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Text", AsSupplement: true)));
        Assert.Equal("incident.supplement.writer", refused.Code);
        Assert.False((await Send(new GetIncidentReviewQuery(incident.Id))).Actions.CanWriteSupplement);
    }

    [Fact]
    public async Task A_report_editor_writes_supplements_on_an_open_report_but_none_on_a_draft()
    {
        var incident = await CreateDraftIncidentAsync();
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Records);
        var draft = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.Equal((false, "Supplements are added after the report is opened. Add a narrative to the draft instead."),
            (draft.Actions.CanWriteSupplement, draft.Actions.CannotWriteSupplementReason));

        await CompleteAsync(incident.Id);
        await Send(new Modules.Records.Application.Incidents.Commands.OpenIncident.OpenIncidentCommand(incident.Id));
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Records);
        var open = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.Equal((true, null), (open.Actions.CanWriteSupplement, open.Actions.CannotWriteSupplementReason));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Mailed statement received.", AsSupplement: true));
    }

    [Fact]
    public async Task The_backup_officers_supplement_on_a_closed_report_is_theirs_to_finish_until_they_submit_it()
    {
        // PR 2: the home page's "My supplements to finish" brings the backup officer back to what they wrote.
        var incident = await CreateClosedIncidentAsync();
        await NameOfficerAsync(OfficerOwner.Of(incident), OfficerOfRecordRoles.Assisting, BackupOfficer);
        // The product's default: incident reports and their supplements are reviewed (this harness turns review off).
        await SetConfigAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Default);

        ActAsPatrol(BackupOfficer);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Backup statement", "Held the rear door.", AsSupplement: true));
        var owed = Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items);
        Assert.Equal((incident.Id, "Backup statement", ReviewStatuses.NotSubmitted), (owed.IncidentId, owed.Title, owed.ReviewStatus));

        await Send(new SubmitSupplementForReviewCommand(incident.Id, owed.NarrativeId));
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);
    }

    /// <summary>A patrol officer as the default Officer role holds incident.write: at own scope (1.3 PR 6).</summary>
    private void ActAsPatrol(Guid userId)
    {
        ActAs(userId, AgencyA, RoleNames.Officer);
        _actor.Scopes[Permissions.IncidentWrite] = PermissionScope.Own;
    }

    private async Task SetSupplementWritingAsync(string choice)
    {
        await using var db = CreateDb();
        var existing = await db.AgencyConfigurations
            .SingleOrDefaultAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.SupplementWriting);
        if (existing is not null)
            db.AgencyConfigurations.Remove(existing);
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.SupplementWriting, choice));
        await db.SaveChangesAsync();
    }

    private async Task NameOfficerAsync(OfficerOwner owner, string role, Guid userId)
    {
        await using var db = CreateDb();
        db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(owner, role, userId, "Ofc. Backup", "221", 0, Sergeant, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private async Task<Arrest> LinkedArrestAsync(Incident incident)
    {
        await using var db = CreateDb();
        var suspect = new Name(JurisdictionId, AgencyA, NameTypes.Person, "DOYLE", "MARTIN", "J", null, null,
            new DateTime(1990, 4, 2), "12345678", null, 70, 180, null, null, null, null, null, null, null, true, null);
        db.Names.Add(suspect);
        var arrest = new Arrest(JurisdictionId, AgencyA, suspect.Id, DateTime.UtcNow.AddDays(-1), "A26-0202", incident.Id);
        db.Arrests.Add(arrest);
        db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident.Id, arrest.Id, ReportingOfficer));
        await db.SaveChangesAsync();
        return arrest;
    }
}

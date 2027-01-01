using System.Text.Json;
using System.Text.Json.Nodes;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.RestoreName;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Merging.Queries.GetNameMerges;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Merge, unmerge and relink through the real pipeline (phase 2c): links in every agency move
/// and their read models follow, the retired number still resolves, report snapshots stay as they
/// were, an unmerge puts things back, and SSNs stay out of the outbox and the audit trail.
/// </summary>
public sealed class NameMergeFlowTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1985, 3, 7);

    private async Task<long> NumberOf(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
    }

    private async Task<Guid> CreateArrestAsync(Guid nameId, Guid agencyId)
    {
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, agencyId, nameId, DateTime.UtcNow.AddHours(-2), NextIncidentNumber("AR-"), null);
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private Task<MergeNamesResult> MergeAsync(Guid survivor, Guid retired, params string[] fields) =>
        Send(new MergeNamesCommand(survivor, retired, fields, "Same person: fingerprints match"));

    [Fact]
    public async Task Merge_MovesLinksInEveryAgency_AndTheReadModelsFollow()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, ssn: "123-45-6789");

        var ours = await CreateArrestAsync(retired, AgencyA);
        var theirs = await CreateArrestAsync(retired, AgencyB);
        var incident = await CreateIncidentAsync();
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, retired, victim));

        var result = await MergeAsync(survivor, retired, NameMergeFields.SocialSecurityNumber);

        // All three links move, but agency B's arrest is not counted for agency A's reviewer (roadmap 1.3, D35).
        Assert.Equal(2, result.ReportLinksMoved);
        Assert.Equal(1, result.FieldsTaken);
        Assert.Equal(0, result.InvolvementsLeft);

        await using var db = CreateDb();
        var arrests = await db.Arrests.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(a => a.Id == ours || a.Id == theirs).ToListAsync();
        Assert.All(arrests, a => Assert.Equal(survivor, a.NameId));
        var arrestReadModels = await db.ArrestReadModels.Where(a => a.Id == ours || a.Id == theirs).ToListAsync();
        Assert.All(arrestReadModels, a => Assert.Equal(survivor, a.NameId));
        Assert.Equal(survivor, (await db.InvolvementReadModels.SingleAsync(i => i.Id == involvement)).IndexEntryId);
        Assert.Equal(survivor, (await db.NameInvolvements.SingleAsync(i => i.Id == involvement)).NameId);

        var retiredReadModel = await db.NameReadModels.SingleAsync(n => n.Id == retired);
        Assert.Equal(survivor, retiredReadModel.MergedIntoNameId);
        Assert.Equal("123-45-6789", (await db.NameReadModels.SingleAsync(n => n.Id == survivor)).SocialSecurityNumber);
        Assert.Empty(await db.NameMatchKeyReadModels.Where(k => k.NameId == retired).ToListAsync());

        // The losing surname is kept as an alias, and its match key points at the survivor.
        var alias = Assert.Single(await db.Names.Where(n => n.Id == survivor).SelectMany(n => n.Aliases).ToListAsync());
        Assert.Equal("Karter", alias.LastOrBusinessName);
        Assert.Contains(await db.NameMatchKeyReadModels.Where(k => k.NameId == survivor).ToListAsync(),
            k => k.KeySource == "Alias");
    }

    [Fact]
    public async Task RetiredNumber_StillResolves_ButTheNameIsLeftOutOfSearchAndMatching()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob);
        await MergeAsync(survivor, retired);

        var dto = await Send(new GetNameByRecordNumberQuery(await NumberOf(retired)));
        Assert.NotNull(dto);
        Assert.True(dto!.IsRetired);
        Assert.Equal(await NumberOf(survivor), dto.MergedIntoRecordNumber);

        var search = await Send(new SearchNamesQuery(NameContains: "Carter"));
        Assert.DoesNotContain(search, n => n.Id == retired);
        Assert.Contains(search, n => n.Id == survivor);

        var matches = await Send(new FindNameMatchesQuery(NameTypes.Person, "Carter", "Marcus", Dob));
        Assert.DoesNotContain(matches, m => m.NameId == retired);
    }

    [Fact]
    public async Task Merge_KeepsTheArrestSnapshot_AsItWasRecorded()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Mark", Dob);
        var arrestNumber = await Send(new CreateArrestCommand(retired, TestAgencyTime.Now.AddMinutes(-30), []));

        await MergeAsync(survivor, retired);

        await using var db = CreateDb();
        var arrest = await db.Arrests.SingleAsync(a => a.RecordNumber == arrestNumber);
        Assert.Equal(survivor, arrest.NameId);
        var snapshot = await db.ArrestNameSnapshots.SingleAsync(s => s.ArrestId == arrest.Id);
        Assert.Equal(retired, snapshot.SourceNameId);
        Assert.Equal("Karter", snapshot.LastOrBusinessName);
    }

    [Fact]
    public async Task Unmerge_PutsLinksDetailAndFieldsBack()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, ssn: "123-45-6789");
        await Send(new SaveNameEmailCommand(retired, null, "mk@example.com"));
        var arrest = await CreateArrestAsync(retired, AgencyB);

        var merged = await MergeAsync(survivor, retired, NameMergeFields.SocialSecurityNumber, NameMergeFields.LastOrBusinessName);
        var result = await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));

        Assert.Equal(2, result.FieldsRestored);
        Assert.Equal(0, result.FieldsKept);

        await using var db = CreateDb();
        var restored = await db.Names.Include(n => n.Emails).SingleAsync(n => n.Id == retired);
        Assert.False(restored.IsRetired);
        Assert.Single(restored.Emails, e => !e.IsRemoved);
        var kept = await db.Names.Include(n => n.Aliases).Include(n => n.Emails).SingleAsync(n => n.Id == survivor);
        Assert.Equal("Carter", kept.LastOrBusinessName);
        Assert.Null(kept.SocialSecurityNumber);
        Assert.DoesNotContain(kept.Aliases, a => !a.IsRemoved);
        Assert.Empty(kept.Emails);

        Assert.Equal(retired, (await db.Arrests.IgnoreQueryFilters([QueryFilterNames.Agency]).SingleAsync(a => a.Id == arrest)).NameId);
        Assert.Equal(retired, (await db.ArrestReadModels.SingleAsync(a => a.Id == arrest)).NameId);
        Assert.Null((await db.NameReadModels.SingleAsync(n => n.Id == retired)).MergedIntoNameId);
        Assert.NotEmpty(await db.NameMatchKeyReadModels.Where(k => k.NameId == retired).ToListAsync());

        var history = await Send(new GetNameMergesQuery(retired));
        var entry = Assert.Single(history);
        Assert.True(entry.IsUndone);
        Assert.False(entry.CanUndo);
    }

    [Fact]
    public async Task MergeFromTheQueue_ResolvesThePair_AndUnmergePutsItBack()
    {
        var a = await CreateNameAsync("Carter", "Marcus", Dob);
        var b = await CreateNameAsync("Carter", "Marcus", Dob);
        await Send(new ScanNameDuplicatesCommand());
        var pair = Assert.Single((await Send(new GetNameDuplicateCandidatesQuery(NameDuplicateStatuses.Open))).Items);

        var preview = await Send(new GetNameMergePreviewQuery(await NumberOf(a), await NumberOf(b)));
        Assert.NotNull(preview);
        Assert.True(preview!.CanMerge);
        Assert.Equal(pair.Id, preview.DuplicateCandidateId);
        Assert.Contains(preview.Evidence, e => e.Code == "NAME_DOB");

        var merged = await Send(new MergeNamesCommand(a, b, [], "Same person", preview.DuplicateCandidateId));
        Assert.Single((await Send(new GetNameDuplicateCandidatesQuery(NameDuplicateStatuses.Merged))).Items);
        var history = Assert.Single(await Send(new GetNameMergesQuery(a)));
        Assert.Contains(history.Evidence, e => e.Code == "NAME_DOB");
        Assert.True(history.CanUndo);

        await Send(new UnmergeNameCommand(merged.MergeId, "Twins"));
        Assert.Single((await Send(new GetNameDuplicateCandidatesQuery(NameDuplicateStatuses.Open))).Items);
    }

    [Fact]
    public async Task Preview_WithholdsTheCountsOfRecordTypesTheReviewerCannotRead()
    {
        // Access review, roadmap 1.3: a count of a type the reviewer cannot read is null, never 0, which would say none.
        var a = await CreateNameAsync("Carter", "Marcus", Dob);
        var b = await CreateNameAsync("Karter", "Marcus", Dob);
        await CreateArrestAsync(b, AgencyA);

        var full = (await Send(new GetNameMergePreviewQuery(await NumberOf(a), await NumberOf(b))))!;
        Assert.Equal(((int?)1, (int?)0, (int?)0, (int?)0, (int?)0),
            (full.Second.Arrests, full.Second.Citations, full.Second.Filings, full.Second.Involvements, full.Second.NibrsSegments));

        // A reviewer who reads names and citations only: arrests, cases and incidents are withheld, and with them the
        // involvements on incidents and arrests. Involvements on citations remain readable.
        ActWith(new HashSet<string>([Permissions.NameMerge, Permissions.NameRead, Permissions.CitationRead]));
        var limited = (await Send(new GetNameMergePreviewQuery(await NumberOf(a), await NumberOf(b))))!;
        foreach (var side in new[] { limited.First, limited.Second })
        {
            Assert.Equal(((int?)null, (int?)0, (int?)null, (int?)0, (int?)null),
                (side.Arrests, side.Citations, side.Filings, side.Involvements, side.NibrsSegments));
        }

        // With no report type readable, involvements are withheld too.
        ActWith(new HashSet<string>([Permissions.NameMerge, Permissions.NameRead]));
        var none = (await Send(new GetNameMergePreviewQuery(await NumberOf(a), await NumberOf(b))))!;
        Assert.Equal(((int?)null, (int?)null), (none.Second.Citations, none.Second.Involvements));
        ActWith(null);
    }

    [Fact]
    public async Task Preview_counts_a_person_on_a_deleted_report_only_for_those_who_may_see_it_as_the_merge_does()
    {
        // Roadmap 1.3, D30 and D35: the involvement read model keeps the people on a deleted report, so a restore brings
        // them back. The preview counts them only for a reviewer who may see deleted incidents, as the merge's own count
        // of the links it moved does, so the two agree and neither tells the reviewer about a deleted report.
        var a = await CreateNameAsync("Carter", "Marcus", Dob);
        var b = await CreateNameAsync("Karter", "Marcus", Dob);
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        var live = await CreateIncidentAsync();
        var deleted = await CreateIncidentAsync(open: false);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, live, b, witness));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, deleted, b, witness));
        await Send(new SoftDeleteIncidentCommand(deleted));

        // The administrator holds incident.delete.
        Assert.Equal(2, (await Send(new GetNameMergePreviewQuery(await NumberOf(a), await NumberOf(b))))!.Second.Involvements);

        // A reviewer without it sees one report, in the preview, in the name's links and in the merge's result.
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Admin).Where(p => !p.EndsWith(".delete", StringComparison.Ordinal))));
        var preview = (await Send(new GetNameMergePreviewQuery(await NumberOf(a), await NumberOf(b))))!;
        Assert.Equal(1, preview.Second.Involvements);
        Assert.Single(await Send(new GetNameLinksQuery(b)), l => l.RecordType == NameLinkRecordTypes.Involvement);

        var result = await MergeAsync(a, b);
        Assert.Equal(preview.Second.Involvements, result.ReportLinksMoved);
        ActWith(null);

        // Both people moved, the deleted report's included.
        await using var db = CreateDb();
        Assert.Equal(2, await db.NameInvolvements.CountAsync(i => i.NameId == a));
    }

    [Fact]
    public async Task Merge_LeavesAnInvolvement_WhenTheReportAlreadyListsTheSurvivorInThatRole()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob);
        var incident = await CreateIncidentAsync();
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, survivor, victim));
        var left = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, retired, victim));

        var result = await MergeAsync(survivor, retired);

        Assert.Equal(1, result.InvolvementsLeft);
        await using var db = CreateDb();
        Assert.Equal(retired, (await db.NameInvolvements.SingleAsync(i => i.Id == left)).NameId);
    }

    [Fact]
    public async Task ALinkToARetiredName_GoesToTheSurvivor()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob);
        await MergeAsync(survivor, retired);

        // A report form opened before the merge still holds the retired name.
        var incident = await CreateIncidentAsync();
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, retired, witness));

        await using var db = CreateDb();
        Assert.Equal(survivor, (await db.NameInvolvements.SingleAsync(i => i.Id == id)).NameId);
    }

    [Fact]
    public async Task RetiredName_RefusesChanges()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob);
        await MergeAsync(survivor, retired);

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new SaveNameAliasCommand(retired, null, null, "Smith", "John", null)));
        Assert.Equal("name.merged", ex.Code);
        await Assert.ThrowsAsync<DomainException>(() => MergeAsync(retired, survivor));
    }

    [Fact]
    public async Task Relink_MovesOneOfTheAgencysRecords_AndNotAnotherAgencys()
    {
        var wrong = await CreateNameAsync("Carter", "Marcus", Dob);
        var right = await CreateNameAsync("Carter", "Mark", new DateTime(1990, 1, 1));
        var ours = await CreateArrestAsync(wrong, AgencyA);
        var theirs = await CreateArrestAsync(wrong, AgencyB);

        var links = await Send(new GetNameLinksQuery(wrong));
        var link = Assert.Single(links);
        Assert.Equal(ours, link.RecordId);

        var result = await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, ours, wrong, right, "Wrong Carter chosen"));
        Assert.Equal(await NumberOf(right), result.ToRecordNumber);

        await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, theirs, wrong, right, "Not ours")));

        await using var db = CreateDb();
        Assert.Equal(right, (await db.ArrestReadModels.SingleAsync(a => a.Id == ours)).NameId);
        Assert.Equal(wrong, (await db.ArrestReadModels.SingleAsync(a => a.Id == theirs)).NameId);
        var audit = await db.AuditLogReadModels.Where(a => a.AggregateId == ours && a.ActionType == "NameLinkMoved").ToListAsync();
        Assert.Single(audit);
    }

    [Fact]
    public async Task Relink_RefusesAnInvolvement_WhenTheReportAlreadyListsTheTarget()
    {
        var wrong = await CreateNameAsync("Carter", "Marcus", Dob);
        var right = await CreateNameAsync("Carter", "Mark", Dob);
        var incident = await CreateIncidentAsync();
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var moved = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, wrong, victim));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, right, victim));

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Involvement, moved, wrong, right, "Duplicate")));
        Assert.Equal("name.link.duplicate", ex.Code);
    }

    [Fact]
    public async Task Rebuild_KeepsTheRetiredState()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob);
        await MergeAsync(survivor, retired);

        await Send(new RebuildReadModelsCommand());

        await using var db = CreateDb();
        Assert.Equal(survivor, (await db.NameReadModels.SingleAsync(n => n.Id == retired)).MergedIntoNameId);
        Assert.Empty(await db.NameMatchKeyReadModels.Where(k => k.NameId == retired).ToListAsync());
    }

    [Fact]
    public async Task Merge_KeepsTheSsnOutOfTheOutboxAndTheAuditTrail()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob, ssn: "234-56-7891");

        var merged = await MergeAsync(survivor, retired, NameMergeFields.SocialSecurityNumber);
        await Send(new UnmergeNameCommand(merged.MergeId, "Wrong merge"));

        await using var db = CreateDb();
        Assert.DoesNotContain(await db.OutboxMessages.Select(o => o.Content).ToListAsync(), c => c.Contains("234-56-7891") || c.Contains("234567891"));
        Assert.DoesNotContain(await db.AuditLogReadModels.Select(a => a.Payload).ToListAsync(), p => p.Contains("234-56-7891") || p.Contains("234567891"));
        Assert.Contains(await db.AuditLogReadModels.Select(a => a.ActionType).ToListAsync(), t => t == "Merged");
        Assert.Contains(await db.AuditLogReadModels.Select(a => a.ActionType).ToListAsync(), t => t == "Unmerged");
    }

    [Fact]
    public async Task An_edit_a_merge_and_its_undoing_keep_every_identifier_out_of_the_audit_trail()
    {
        // CJIS AU-3(3): each saves the name's details, whose event carries them for the read models.
        const string licence = "TX77310042", fbi = "661773AB4", local = "J-88213", phone = "806-555-0142";
        string[] identifiers = [licence, fbi, local, phone, phone.Replace("-", ""), "Lubbock", "12TTCI14159"];
        var survivor = await CreateNameAsync("Carter", "Marcus", null);
        var retired = await CreateNameAsync("Karter", "Marcus", null);
        await Send(new AcquireNameLockCommand(retired));
        await Send(Versioned(new UpdateNameDetailsCommand(
            retired, NameTypes.Person, "Karter", "Marcus", null, null, null, Dob, licence, null, null, null, null, null, null,
            "Lubbock", fbi, local, null, false, null, PrimaryPhone: phone, FingerprintClassification: "12TTCI14159")));
        await Send(new ReleaseNameLockCommand(retired));

        var merged = await MergeAsync(survivor, retired, NameMergeFields.DateOfBirth, NameMergeFields.DriversLicenseNumber,
            NameMergeFields.FbiNumber, NameMergeFields.LocalNumber, NameMergeFields.PrimaryPhone, NameMergeFields.PlaceOfBirth,
            NameMergeFields.FingerprintClassification);
        await Send(new UnmergeNameCommand(merged.MergeId, "Wrong merge"));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.AsNoTracking().ToListAsync();
        // The edit's row, the merge's of the surviving name and its undoing's.
        Assert.True(rows.Count(r => r.EventType == "NameDetailsUpdated" && r.Payload.Contains("\"DriversLicenseNumber\":\"provided\"")) >= 2);
        Assert.True(rows.Count(r => r.EventType == "NameDetailsUpdated") >= 3);
        foreach (var row in rows)
            IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(new { row.Message, row.Payload }), identifiers);
        // By its property: the assertion above passes over whole timestamps, which a date of birth in clear would be.
        var born = rows.Where(r => r.EventType == "NameDetailsUpdated").Select(r => JsonNode.Parse(r.Payload)!["DateOfBirth"]?.GetValue<string>()).ToList();
        Assert.Contains("provided", born);
        Assert.All(born, value => Assert.True(value is null or "provided", value));
        // The read models still have them, from the event and the record.
        Assert.Equal(licence, (await db.NameReadModels.AsNoTracking().SingleAsync(n => n.Id == retired)).DriversLicenseNumber);
    }

    [Fact]
    public async Task Merge_MovesAnEmployerRow_OnADeletedPerson()
    {
        var survivor = await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business);
        var retired = await CreateNameAsync("ACME Supply Co", null, nameType: NameTypes.Business);
        var employee = await CreateNameAsync("Carter", "Marcus", Dob);
        await Send(new SaveNameEmployerCommand(employee, null, "Acme Supply Co", retired, "Driver", null, null));
        await Send(new SoftDeleteNameCommand(employee));

        var merged = await MergeAsync(survivor, retired);
        await Send(new RestoreNameCommand(employee));

        await using (var db = CreateDb())
        {
            var row = Assert.Single(await db.Names.Where(n => n.Id == employee).SelectMany(n => n.Employers).ToListAsync());
            Assert.Equal(survivor, row.EmployerNameId);
        }

        await Send(new SoftDeleteNameCommand(employee));
        await Send(new UnmergeNameCommand(merged.MergeId, "Different businesses"));
        await using (var db = CreateDb())
        {
            var row = Assert.Single(await db.Names.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(n => n.Id == employee).SelectMany(n => n.Employers).ToListAsync());
            Assert.Equal(retired, row.EmployerNameId);
        }
    }

    [Fact]
    public async Task AnOldLinkEventReplayedAfterAnUnmerge_LeavesTheReadModelOnTheCurrentName()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob);
        var arrest = await CreateArrestAsync(retired, AgencyA);
        var merged = await MergeAsync(survivor, retired);
        await Send(new UnmergeNameCommand(merged.MergeId, "Wrong merge"));

        // An outbox retry delivers the merge's move after the unmerge's.
        await Publish(new NameLinkMovedDomainEvent(NameLinkRecordTypes.Arrest, arrest, retired, survivor, merged.MergeId, null, UserA));

        await using var db = CreateDb();
        Assert.Equal(retired, (await db.ArrestReadModels.SingleAsync(a => a.Id == arrest)).NameId);
    }

    [Fact]
    public async Task Preview_DoesNotPresetAnIdentifiedSurvivorToUnidentified()
    {
        var identified = await CreateNameAsync("Carter", "Marcus", Dob);
        var johnDoe = await CreateNameAsync("Doe", "John");
        await using (var db = CreateDb())
        {
            var doe = await db.Names.SingleAsync(n => n.Id == johnDoe);
            doe.UpdateDetails(doe.NameType, doe.LastOrBusinessName, doe.FirstName, null, null, null, null, null, null,
                null, null, null, null, null, null, null, null, null, false, null, new AgencyCalendar(DateTime.UtcNow, TimeZoneInfo.Utc), new UserModificationContext(UserA), isUnidentified: true);
            await db.SaveChangesAsync();
        }

        var preview = await Send(new GetNameMergePreviewQuery(await NumberOf(identified), await NumberOf(johnDoe)));

        var flag = Assert.Single(preview!.Fields, f => f.Key == NameMergeFields.IsUnidentified);
        Assert.False(flag.FirstIsEmpty); // "No" is a value the survivor keeps by default
        Assert.False(flag.SecondIsEmpty);
    }

    [Fact]
    public async Task Merge_DoesNotNameAnotherAgencysLockedReport()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob);
        var theirs = await CreateArrestAsync(retired, AgencyB);
        await using (var db = CreateDb())
        {
            var arrest = await db.Arrests.IgnoreQueryFilters([QueryFilterNames.Agency]).SingleAsync(a => a.Id == theirs);
            arrest.AcquireLock(new UserModificationContext(UserB), TimeSpan.FromMinutes(10));
            await db.SaveChangesAsync();
        }

        var ex = await Assert.ThrowsAsync<DomainException>(() => MergeAsync(survivor, retired));

        Assert.Equal("record.locked", ex.Code);
        Assert.Contains("another agency", ex.Message);
        Assert.DoesNotContain("AR-", ex.Message);
    }
}

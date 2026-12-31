using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Warrants;
using Xunit;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Warrants through the real pipeline on SQLite (roadmap 1.16, PR 2): entry, who sees what (other agencies, the read
/// permission, sealed warrants under both notice modes), the state gate, locks and versions, delete, name merges and
/// deletes, and what reaches the outbox and the audit trail.
/// </summary>
public sealed class WarrantFlowTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> RecordsClerk = RolePermissions.For(RoleNames.Records);
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);
    private static readonly IReadOnlySet<string> Dispatcher = RolePermissions.For(RoleNames.Dispatcher);

    private const string WarrantNumber = "MC-2026-07731";
    private const string SealReason = "Sealed indictment; co-defendants at large";

    private static DateOnly AgencyToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    private async Task<long> NameNumberAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
    }

    private async Task<WarrantDetails> DetailsAsync(Guid subject, string typeValue = TexasWarrantTypes.CapiasProFine)
    {
        var options = await Send(new GetWarrantOptionsQuery());
        var today = AgencyToday();
        return new WarrantDetails
        {
            TypeId = options.Types.Single(t => t.Value == typeValue).Id,
            WarrantNumber = WarrantNumber,
            CourtCaseNumber = "C-118-2026",
            IssuingCourtName = "Springfield Municipal Court",
            IssuedOn = today.AddDays(-10),
            ReceivedOn = today.AddDays(-9),
            SubjectNameId = subject,
            SubjectNameAsOnWarrant = "SAMPLE, JOHN",
            Level = WarrantLevel.Misdemeanor,
            Charges = [new(null, "Failure to appear (traffic)", 1, "5015", "C-118-2026")],
            BondKind = WarrantBondKind.Amount,
            BondAmount = 425m,
            BondTypeId = options.BondTypes.Single(b => b.Value == "Cash").Id,
            CautionIds = [options.Cautions.Single(c => c.Value == NcicCautionCodes.ArmedAndDangerous).Id],
            Extradition = ExtraditionLimit.InStatePickupOnly,
            ExtraditionLimits = "Within the county only",
        };
    }

    private async Task<CreateWarrantResult> CreateWarrantAsync(Guid subject)
    {
        ActWith(RecordsClerk);
        return await Send(new CreateWarrantCommand(await DetailsAsync(subject)));
    }

    private async Task SetAgencySettingAsync(Guid agencyId, string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agencyId, key, value));
        await db.SaveChangesAsync();
    }

    /// <summary>The name section for an existing name (null only for a name not in the jurisdiction).</summary>
    private async Task<IReadOnlyList<WarrantOnNameDto>> OnNameAsync(Guid nameId) =>
        await Send(new GetWarrantsForNameQuery(nameId)) ?? throw new InvalidOperationException("Name record not found.");

    [Fact]
    public async Task A_records_clerk_enters_a_capias_pro_fine_and_it_reads_back_active()
    {
        var subject = await CreateNameAsync("Sample", "John", dob: new DateTime(1990, 5, 1));
        var created = await CreateWarrantAsync(subject);
        var warrant = (await Send(new GetWarrantByIdQuery(created.Id)))!;

        Assert.True(created.RecordNumber >= 60000);
        Assert.Empty(created.Advisories);
        Assert.Equal(WarrantStatus.Active, warrant.Status);
        Assert.StartsWith("Active warrant.", warrant.StatusSentence);
        Assert.EndsWith("Per this agency's records: confirm before acting.", warrant.StatusSentence);
        Assert.Contains("43.015", warrant.TypeLabel);
        Assert.Equal("Sample, John", warrant.Subject.DisplayName);
        Assert.Equal("D", warrant.ExtraditionCode);
        Assert.Equal(NcicCautionCodes.ArmedAndDangerous, Assert.Single(warrant.Cautions).Value);
        Assert.Equal(425m, warrant.Bond.Amount);
        Assert.Equal("Cash bond", warrant.Bond.BondTypeLabel);
        Assert.Contains("Height", warrant.PackCheckMissing);
        Assert.Equal(created.Id, (await Send(new GetWarrantByRecordNumberQuery(created.RecordNumber)))!.Id);
        Assert.Equal(created.Id, Assert.Single((await Send(new GetWarrantsPageQuery(Search: WarrantNumber.ToLowerInvariant()))).Items).Id);
    }

    [Fact]
    public async Task Officers_read_warrants_on_the_name_record_and_cannot_enter_them()
    {
        var subject = await CreateNameAsync("Sample", "Jack");
        var created = await CreateWarrantAsync(subject);

        ActWith(Officer);
        var onName = Assert.Single(await OnNameAsync(subject));
        Assert.Equal(created.Id, onName.Id);
        Assert.True(onName.IsActive);
        Assert.False(onName.Restricted);
        Assert.Equal("Failure to appear (traffic)", Assert.Single(onName.Offenses));
        var marker = Assert.Single(await Send(new GetActiveWarrantsForNamesQuery([subject, await CreateNameAsync("Clear", "Person")])));
        Assert.Equal((subject, 1), (marker.NameId, marker.ActiveCount));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CreateWarrantCommand(new WarrantDetails())));

        ActWith(Dispatcher);
        Assert.NotNull(await Send(new GetWarrantByIdQuery(created.Id)));
    }

    [Fact]
    public async Task Another_agency_and_a_role_without_the_read_permission_see_no_warrant_and_no_sign_of_one()
    {
        var subject = await CreateNameAsync("Sample", "Joe");
        var other = await CreateNameAsync("Sample", "Joseph");
        var created = await CreateWarrantAsync(subject);

        ActAs(UserB, AgencyB);
        ActWith(RecordsClerk);
        Assert.Null(await Send(new GetWarrantByIdQuery(created.Id)));
        Assert.Empty((await Send(new GetWarrantsPageQuery())).Items);
        Assert.Empty(await OnNameAsync(subject));
        Assert.Empty(await Send(new GetActiveWarrantsForNamesQuery([subject])));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new SealWarrantCommand(created.Id, "x")));

        ActAs(UserA, AgencyA);
        ActWith(new HashSet<string>(RecordsClerk.Where(p => p != Permissions.WarrantRead)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetWarrantsPageQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => OnNameAsync(subject));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetActiveWarrantsForNamesQuery([subject])));
        var preview = (await Send(new GetNameMergePreviewQuery(await NameNumberAsync(other), await NameNumberAsync(subject))))!;
        Assert.Null(preview.First.Warrants);
        Assert.Null(preview.Second.Warrants);

        ActWith(RecordsClerk);
        preview = (await Send(new GetNameMergePreviewQuery(await NameNumberAsync(other), await NameNumberAsync(subject))))!;
        Assert.Equal(1, preview.Second.Warrants);
    }

    [Fact]
    public async Task Under_the_hidden_mode_a_sealed_warrant_is_absent_for_readers_without_the_sealed_permission()
    {
        await SetAgencySettingAsync(AgencyA, ConfigurationKeys.SealedWarrantNotice, SealedWarrantNoticeModes.Hidden);
        var subject = await CreateNameAsync("Sample", "Sealed");
        var other = await CreateNameAsync("Sample", "Other");
        var created = await CreateWarrantAsync(subject);
        ActWith(RecordsClerk);
        await Send(new SealWarrantCommand(created.Id, SealReason));

        // The records unit sees it.
        Assert.True((await Send(new GetWarrantByIdQuery(created.Id)))!.IsSealed);
        Assert.Single(await OnNameAsync(subject));

        // An officer, a supervisor and the agency administrator do not: not found, absent from every list and count.
        foreach (var role in new[] { Officer, Supervisor, RolePermissions.For(RoleNames.Admin) })
        {
            ActWith(role);
            Assert.Null(await Send(new GetWarrantByIdQuery(created.Id)));
            Assert.Null(await Send(new GetWarrantByRecordNumberQuery(created.RecordNumber)));
            Assert.Empty((await Send(new GetWarrantsPageQuery())).Items);
            Assert.Empty(await OnNameAsync(subject));
            Assert.Empty(await Send(new GetActiveWarrantsForNamesQuery([subject])));
        }
        ActWith(Supervisor);
        Assert.Equal(0, (await Send(new GetNameMergePreviewQuery(await NameNumberAsync(other), await NameNumberAsync(subject))))!.Second.Warrants);
        var edit = await DetailsAsync(subject);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new UpdateWarrantCommand(created.Id, edit)));
    }

    [Fact]
    public async Task By_default_an_officer_learns_only_that_a_restricted_warrant_exists()
    {
        var subject = await CreateNameAsync("Sample", "Notice");
        var created = await CreateWarrantAsync(subject);
        ActWith(RecordsClerk);
        await Send(new SealWarrantCommand(created.Id, SealReason));

        ActWith(Officer);
        var item = Assert.Single(await OnNameAsync(subject));
        Assert.True(item.Restricted);
        Assert.Null(item.Id);
        Assert.Null(item.RecordNumber);
        Assert.Null(item.WarrantNumber);
        Assert.Null(item.IssuingCourtName);
        Assert.Empty(item.Offenses);
        Assert.Empty(item.Cautions);
        Assert.StartsWith("Restricted warrant on file: do not release", item.StatusSentence);
        var marker = Assert.Single(await Send(new GetActiveWarrantsForNamesQuery([subject])));
        Assert.True(marker.Restricted);
        Assert.Equal(0, marker.ActiveCount);
        Assert.Null(await Send(new GetWarrantByIdQuery(created.Id)));
        Assert.Empty((await Send(new GetWarrantsPageQuery())).Items);

        // The records unit sees the warrant itself, not a notice.
        ActWith(RecordsClerk);
        Assert.False(Assert.Single(await OnNameAsync(subject)).Restricted);
    }

    [Fact]
    public async Task An_agency_outside_Texas_is_never_offered_nor_allowed_a_Texas_type()
    {
        await SetAgencySettingAsync(AgencyB, ConfigurationKeys.AgencyState, "OK");
        ActAs(UserB, AgencyB);
        ActWith(RecordsClerk);
        var options = await Send(new GetWarrantOptionsQuery());
        Assert.DoesNotContain(options.Types, t => t.Value.StartsWith("TX:", StringComparison.Ordinal));
        Assert.Contains(options.Types, t => t.Value == "ARREST");

        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyB, PicklistTypes.WarrantType,
                TexasWarrantTypes.DirectiveToApprehend, "Directive to apprehend a child (Family Code 52.015)", 99));
            await db.SaveChangesAsync();
        }
        Guid texasTypeId;
        await using (var db = CreateDb())
            texasTypeId = await db.PicklistItems.IgnoreQueryFilters()
                .Where(p => p.AgencyId == AgencyB && p.Value == TexasWarrantTypes.DirectiveToApprehend).Select(p => p.Id).SingleAsync();

        var details = await DetailsAsync(await CreateNameAsync("Okla", "Homa"), "ARREST");
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new CreateWarrantCommand(details with { TypeId = texasTypeId })));
        Assert.Contains("another state", refused.Message);
        Assert.DoesNotContain((await Send(new GetWarrantOptionsQuery())).Types, t => t.Value.StartsWith("TX:", StringComparison.Ordinal));
        await Send(new CreateWarrantCommand(details));
    }

    [Fact]
    public async Task Edits_go_under_the_lock_and_a_stale_version_is_refused()
    {
        var subject = await CreateNameAsync("Sample", "Locked");
        var created = await CreateWarrantAsync(subject);
        var read = (await Send(new GetWarrantByIdQuery(created.Id)))!;
        var details = await DetailsAsync(subject) with { JudgeName = "Hon. A. Synthetic" };

        ActAs(UserB, AgencyA);
        ActWith(RecordsClerk);
        await Send(new AcquireWarrantLockCommand(created.Id));

        ActAs(UserA, AgencyA);
        await Assert.ThrowsAnyAsync<DomainException>(() => Send(new UpdateWarrantCommand(created.Id, details, read.Version)));

        ActAs(UserB, AgencyA);
        await Send(new UpdateWarrantCommand(created.Id, details, read.Version));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdateWarrantCommand(created.Id, details with { JudgeName = "Hon. B" }, read.Version)));
        await Send(new ReleaseWarrantLockCommand(created.Id));

        // An officer reads but cannot take the lock: only writers edit the facts (D26).
        ActWith(Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcquireWarrantLockCommand(created.Id)));
    }

    [Fact]
    public async Task A_warrant_entered_in_error_is_deleted_by_a_supervisor_and_restored()
    {
        var created = await CreateWarrantAsync(await CreateNameAsync("Sample", "Error"));
        ActWith(RecordsClerk);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SoftDeleteWarrantCommand(created.Id, "Entered twice")));

        ActWith(Supervisor);
        await Send(new SoftDeleteWarrantCommand(created.Id, "Entered twice"));
        Assert.Null(await Send(new GetWarrantByIdQuery(created.Id)));
        await Send(new RestoreWarrantCommand(created.Id));
        Assert.NotNull(await Send(new GetWarrantByIdQuery(created.Id)));
    }

    [Fact]
    public async Task A_second_warrant_with_the_same_number_from_the_same_court_is_advised()
    {
        var subject = await CreateNameAsync("Sample", "Twice");
        var first = await CreateWarrantAsync(subject);
        var second = await CreateWarrantAsync(subject);

        var advisory = Assert.Single(second.Advisories);
        Assert.Equal("possible-duplicate", advisory.Code);
        Assert.Contains(first.RecordNumber.ToString(), advisory.Message);
    }

    [Fact]
    public async Task A_merge_carries_the_warrant_to_the_survivor_and_an_unmerge_brings_it_back()
    {
        var retired = await CreateNameAsync("Sample", "Retired");
        var survivor = await CreateNameAsync("Sample", "Survivor");
        var created = await CreateWarrantAsync(retired);

        ActWith(Supervisor);
        var merge = await Send(new MergeNamesCommand(survivor, retired, [], "Same person"));
        ActWith(Officer);
        Assert.Equal(created.Id, Assert.Single(await OnNameAsync(survivor)).Id);
        Assert.Equal(survivor, Assert.Single(await Send(new GetActiveWarrantsForNamesQuery([survivor]))).NameId);

        ActWith(Supervisor);
        await Send(new UnmergeNameCommand(merge.MergeId, "Not the same person"));
        ActWith(Officer);
        Assert.Equal(created.Id, Assert.Single(await OnNameAsync(retired)).Id);
        Assert.Empty(await OnNameAsync(survivor));
    }

    [Fact]
    public async Task A_merge_stops_while_another_user_has_the_warrant_open()
    {
        var retired = await CreateNameAsync("Sample", "Open");
        var survivor = await CreateNameAsync("Sample", "Kept");
        var created = await CreateWarrantAsync(retired);
        ActAs(UserB, AgencyA);
        ActWith(RecordsClerk);
        await Send(new AcquireWarrantLockCommand(created.Id));

        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        var refused = await Assert.ThrowsAnyAsync<DomainException>(() => Send(new MergeNamesCommand(survivor, retired, [], "Same person")));
        Assert.DoesNotContain(created.RecordNumber.ToString(), refused.Message);
        Assert.DoesNotContain("warrant", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_name_with_an_active_warrant_in_any_agency_cannot_be_deleted()
    {
        var subject = await CreateNameAsync("Sample", "Kept");
        await CreateWarrantAsync(subject);

        ActAs(UserB, AgencyB);
        ActWith(null);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteNameCommand(subject)));
        Assert.Equal("name.delete.linked", refused.Code);
        Assert.DoesNotContain("warrant", refused.Message, StringComparison.OrdinalIgnoreCase);

        await Send(new SoftDeleteNameCommand(await CreateNameAsync("Sample", "Free")));
    }

    [Fact]
    public async Task No_outbox_message_or_audit_row_holds_a_name_a_number_or_the_seal_reason()
    {
        var subject = await CreateNameAsync("Sample", "Audit");
        var created = await CreateWarrantAsync(subject);
        ActWith(RecordsClerk);
        await Send(new UpdateWarrantCommand(created.Id, await DetailsAsync(subject) with { Notes = "Lives on Elm" }));
        await Send(new SealWarrantCommand(created.Id, SealReason));

        await using var db = CreateDb();
        var outbox = await db.OutboxMessages.Where(o => o.AggregateId == created.Id).Select(o => o.Content).ToListAsync();
        var rowsOfIt = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == created.Id).Select(a => new { a.Message, a.Payload }).ToListAsync();
        // What was typed is among the values alone, which are shown to who may read the warrant (1.4, "Old and new values"); its number is a code there too.
        Assert.Contains(rowsOfIt, r => r.Payload.Contains("Lives on Elm"));
        Assert.All(rowsOfIt, r => Assert.DoesNotContain(WarrantNumber, r.Payload));
        var audit = rowsOfIt.Select(r => r.Message + " " + AuditLogValues.WithoutValues(r.Payload)).ToList();

        Assert.NotEmpty(outbox);
        Assert.Contains(audit, a => a.Contains("Warrant sealed"));
        foreach (var text in outbox.Concat(audit))
        {
            Assert.DoesNotContain(WarrantNumber, text);
            Assert.DoesNotContain("SAMPLE, JOHN", text);
            Assert.DoesNotContain("Elm", text);
            Assert.DoesNotContain(SealReason, text);
        }

        // The audit search finds the sealed warrant by its record number only for an auditor who may read sealed
        // warrants; the agency administrator, who may not, does not learn that the number is a sealed warrant.
        ActWith(null);
        var rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: created.RecordNumber)))).Items;
        Assert.DoesNotContain(rows, r => r.AggregateId == created.Id);
        ActWith(new HashSet<string>([.. RolePermissions.For(RoleNames.Admin), Permissions.WarrantConfidential]));
        rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: created.RecordNumber)))).Items;
        Assert.Contains(rows, r => r.AggregateId == created.Id);
    }

    [Fact]
    public async Task A_link_needs_the_linked_types_read_permission_and_is_withheld_without_it()
    {
        var created = await CreateWarrantAsync(await CreateNameAsync("Sample", "Linked"));
        ActWith(null);
        var incidentId = await CreateIncidentAsync();

        ActWith(new HashSet<string>(RecordsClerk.Where(p => p != Permissions.IncidentRead)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkWarrantRecordsCommand(created.Id, incidentId, null, null)));

        ActWith(RecordsClerk);
        await Send(new LinkWarrantRecordsCommand(created.Id, incidentId, null, null));
        Assert.Equal(incidentId, (await Send(new GetWarrantByIdQuery(created.Id)))!.LinkedIncident!.Id);

        // A reader without incident.read sees no link, and their link save keeps it.
        ActWith(new HashSet<string>(RecordsClerk.Where(p => p != Permissions.IncidentRead)));
        Assert.Null((await Send(new GetWarrantByIdQuery(created.Id)))!.LinkedIncident);
        await Send(new LinkWarrantRecordsCommand(created.Id, null, null, null));
        ActWith(RecordsClerk);
        Assert.NotNull((await Send(new GetWarrantByIdQuery(created.Id)))!.LinkedIncident);
    }

    [Fact]
    public async Task Saving_a_warrant_unchanged_after_a_round_trip_changes_nothing()
    {
        var subject = await CreateNameAsync("Sample", "Same");
        var created = await CreateWarrantAsync(subject);
        var before = (await Send(new GetWarrantByIdQuery(created.Id)))!;

        // The bond comes back from the database at its stored scale (425.00), the same amount as the 425 sent.
        await Send(new UpdateWarrantCommand(created.Id, await DetailsAsync(subject), before.Version));

        var after = (await Send(new GetWarrantByIdQuery(created.Id)))!;
        Assert.Equal(before.Version, after.Version);
        await using var db = CreateDb();
        Assert.Null(await db.Warrants.IgnoreQueryFilters().Where(w => w.Id == created.Id).Select(w => w.FactsLastEditedByUserId).SingleAsync());
    }

    [Fact]
    public async Task A_deleted_warrant_is_not_restored_onto_a_deleted_name()
    {
        var subject = await CreateNameAsync("Sample", "Gone");
        var created = await CreateWarrantAsync(subject);
        ActWith(null);
        await Send(new SoftDeleteWarrantCommand(created.Id, "Entered in error"));
        await Send(new SoftDeleteNameCommand(subject));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new RestoreWarrantCommand(created.Id)));
        Assert.Equal("warrant.restore.subject-deleted", refused.Code);
    }

    [Fact]
    public async Task Relinking_a_warrants_subject_needs_the_write_permission_a_person_and_a_free_warrant()
    {
        var from = await CreateNameAsync("Sample", "From");
        var to = await CreateNameAsync("Sample", "To");
        var business = await CreateNameAsync("Acme Pawn", null, nameType: "Business");
        var created = await CreateWarrantAsync(from);

        ActWith(new HashSet<string>(Supervisor.Where(p => p != Permissions.WarrantWrite)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RelinkNameRecordCommand(NameLinkRecordTypes.WarrantSubject, created.Id, from, to, "Wrong person linked")));

        ActWith(Supervisor);
        await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RelinkNameRecordCommand(NameLinkRecordTypes.WarrantSubject, created.Id, from, business, "Wrong person linked")));

        ActAs(UserB, AgencyA);
        ActWith(RecordsClerk);
        await Send(new AcquireWarrantLockCommand(created.Id));
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RelinkNameRecordCommand(NameLinkRecordTypes.WarrantSubject, created.Id, from, to, "Wrong person linked")));
        ActAs(UserB, AgencyA);
        ActWith(RecordsClerk);
        await Send(new ReleaseWarrantLockCommand(created.Id));

        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.WarrantSubject, created.Id, from, to, "Wrong person linked"));
        Assert.Equal(to, (await Send(new GetWarrantByIdQuery(created.Id)))!.Subject.NameId);
    }

    [Fact]
    public async Task Blank_hidden_fields_are_taken_as_absent()
    {
        var subject = await CreateNameAsync("Sample", "Blank");
        ActWith(RecordsClerk);
        await Send(new CreateWarrantCommand(await DetailsAsync(subject) with { OwnerAgencyName = "", OwnerAgencyOri = "" }));
    }

    // ---- PR 3: the warrant's history ----

    private async Task<Guid> ArrestAsync(Guid nameId, bool finalized, Guid? agencyId = null)
    {
        await using var db = CreateDb();
        var arrest = new ArrestFactory().Create(JurisdictionId, agencyId ?? AgencyA, nameId, DateTime.UtcNow.AddHours(-3),
            NextIncidentNumber("AR-"));
        if (finalized)
            arrest.Finalize();
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private static WarrantServiceInput ByArrest(Guid arrestId) =>
        new(WarrantServiceMethod.Arrested, DateTime.UtcNow.AddHours(-2), ArrestId: arrestId, ByText: "Ofc. Sample");

    [Fact]
    public async Task Serving_with_a_finalized_arrest_of_the_subject_closes_the_warrant_and_links_the_arrest()
    {
        var subject = await CreateNameAsync("Sample", "Served");
        var someoneElse = await CreateNameAsync("Sample", "Bystander");
        var created = await CreateWarrantAsync(subject);

        ActWith(Officer);
        var draft = await ArrestAsync(subject, finalized: false);
        await Assert.ThrowsAsync<DomainException>(() => Send(new RecordWarrantServiceCommand(created.Id, ByArrest(draft))));
        var wrongPerson = await ArrestAsync(someoneElse, finalized: true);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new RecordWarrantServiceCommand(created.Id, ByArrest(wrongPerson))));
        Assert.Equal("warrant.service.other-person", refused.Code);
        var otherAgencys = await ArrestAsync(subject, finalized: true, agencyId: AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RecordWarrantServiceCommand(created.Id, ByArrest(otherAgencys))));

        var arrest = await ArrestAsync(subject, finalized: true);
        await Send(new RecordWarrantServiceCommand(created.Id, ByArrest(arrest)));
        var served = (await Send(new GetWarrantByIdQuery(created.Id)))!;
        Assert.Equal(WarrantStatus.Served, served.Status);
        Assert.Equal(arrest, Assert.Single(served.History.Services).Arrest!.Id);
        Assert.False(Assert.Single(await OnNameAsync(subject)).IsActive);
        Assert.Empty(await Send(new GetActiveWarrantsForNamesQuery([subject])));
        Assert.Equal(created.Id, Assert.Single(await Send(new GetWarrantsServedByArrestQuery(arrest))).Id);

        // Without arrest.read the arrest is not shown on the warrant, and the arrest's warrants are refused.
        ActWith(new HashSet<string>(Officer.Where(p => p != Permissions.ArrestRead)));
        Assert.Null(Assert.Single((await Send(new GetWarrantByIdQuery(created.Id)))!.History.Services).Arrest);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetWarrantsServedByArrestQuery(arrest)));
    }

    [Fact]
    public async Task An_officer_records_service_while_a_clerk_has_the_facts_open()
    {
        var subject = await CreateNameAsync("Sample", "Open");
        var created = await CreateWarrantAsync(subject);
        ActAs(UserB, AgencyA);
        ActWith(RecordsClerk);
        await Send(new AcquireWarrantLockCommand(created.Id));

        ActAs(UserA, AgencyA);
        ActWith(Officer);
        await Send(new RecordWarrantServiceCommand(created.Id, new(WarrantServiceMethod.ServedInCustody, DateTime.UtcNow.AddHours(-1), ByText: "County jail")));

        // The clerk's next save of the facts is refused: a closed warrant's facts are frozen.
        ActAs(UserB, AgencyA);
        ActWith(RecordsClerk);
        var refused = await Assert.ThrowsAsync<DomainException>(async () =>
            await Send(new UpdateWarrantCommand(created.Id, await DetailsAsync(subject) with { JudgeName = "Hon. Late" })));
        Assert.Equal("warrant.closed", refused.Code);
    }

    [Fact]
    public async Task A_dispatcher_records_a_recall_at_night_but_not_another_closing()
    {
        var created = await CreateWarrantAsync(await CreateNameAsync("Sample", "Recalled"));
        ActWith(RecordsClerk);
        await Send(new RecordWarrantStateFileEntryCommand(created.Id, new(WarrantStateFileEntryKind.Entered, AgencyToday(), ByText: "TCIC operator")));

        ActWith(Dispatcher);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RecordWarrantStatusCommand(created.Id, new(WarrantStatusKind.ReturnedUnserved, AgencyToday(), AgencyToday(), WarrantSource.Clerk))));
        var result = await Send(new RecordWarrantStatusCommand(created.Id,
            new(WarrantStatusKind.Recalled, AgencyToday(), AgencyToday(), WarrantSource.Magistrate, Note: "Defendant appeared at 02:10")));

        Assert.True(result.StateFileClearPending);
        Assert.Contains("cancel it there now", result.Reminder);
        var warrant = (await Send(new GetWarrantByIdQuery(created.Id)))!;
        Assert.Equal(WarrantStatus.Recalled, warrant.Status);
        Assert.Contains(WarrantAttention.StateClearPending, warrant.Attention);
    }

    [Fact]
    public async Task The_worklists_agree_with_the_warrants_own_rules()
    {
        var today = AgencyToday();
        var overdue = await CreateWarrantAsync(await CreateNameAsync("Sample", "Overdue"));
        var fresh = await CreateWarrantAsync(await CreateNameAsync("Sample", "Fresh"));
        var cleared = await CreateWarrantAsync(await CreateNameAsync("Sample", "Clear"));
        ActWith(RecordsClerk);
        await Send(new RecordWarrantStateFileEntryCommand(overdue.Id, new(WarrantStateFileEntryKind.Entered, today.AddDays(-9), ByText: "TCIC")));
        await Send(new RecordWarrantStateFileEntryCommand(fresh.Id, new(WarrantStateFileEntryKind.Entered, today, ByText: "TCIC")));
        await Send(new RecordWarrantStateFileEntryCommand(cleared.Id, new(WarrantStateFileEntryKind.Entered, today.AddDays(-5), ByText: "TCIC")));
        await Send(new RecordWarrantServiceCommand(cleared.Id, new(WarrantServiceMethod.Surrendered, DateTime.UtcNow.AddHours(-1), ByText: "Front desk")));
        await SetAgencySettingAsync(AgencyA, ConfigurationKeys.WarrantFirstValidationDays, "30");

        // Received nine days before today plus 21 days of window: the first validation (30 days) falls inside it.
        var due = (await Send(new GetWarrantsPageQuery(ValidationDueWithinDays: 21))).Items.Select(i => i.Id).ToList();
        Assert.Contains(overdue.Id, due);
        Assert.DoesNotContain(fresh.Id, due);
        Assert.DoesNotContain(cleared.Id, due);
        foreach (var item in (await Send(new GetWarrantsPageQuery())).Items.Where(i => i.ValidationDueOn is not null))
            Assert.Equal(item.ValidationDueOn <= today.AddDays(21), due.Contains(item.Id));

        var pending = (await Send(new GetWarrantsPageQuery(StateClearPendingOnly: true))).Items.Select(i => i.Id).ToList();
        Assert.Equal([cleared.Id], pending);
        var checkPending = (await Send(new GetWarrantsPageQuery(CheckPendingOnly: true))).Items.Select(i => i.Id).ToList();
        Assert.Contains(overdue.Id, checkPending);
        Assert.DoesNotContain(cleared.Id, checkPending);
        Assert.Contains(cleared.Id, (await Send(new GetWarrantsPageQuery(NeedsAttentionOnly: true))).Items.Select(i => i.Id));
    }

    [Fact]
    public async Task A_recall_dated_before_an_arrest_on_the_warrant_flags_the_arrest_for_review()
    {
        var subject = await CreateNameAsync("Sample", "Late");
        var created = await CreateWarrantAsync(subject);
        ActWith(Officer);
        await Send(new RecordWarrantServiceCommand(created.Id, ByArrest(await ArrestAsync(subject, finalized: true))));

        ActWith(RecordsClerk);
        await Send(new RecordWarrantStatusCommand(created.Id, new(WarrantStatusKind.Recalled, AgencyToday().AddDays(-1), AgencyToday(), WarrantSource.Clerk)));
        var warrant = (await Send(new GetWarrantByIdQuery(created.Id)))!;
        Assert.Equal(WarrantStatus.Served, warrant.Status);
        Assert.Contains(WarrantAttention.ServedAfterRecall, warrant.Attention);
        Assert.Contains("Served after a recall", warrant.StatusSentence);
        Assert.Contains(created.Id, (await Send(new GetWarrantsPageQuery(NeedsAttentionOnly: true))).Items.Select(i => i.Id));
    }

    [Fact]
    public async Task A_juvenile_subject_marks_the_warrant_for_record_restrictions_and_stays_visible()
    {
        var today = AgencyToday();
        var child = await CreateNameAsync("Sample", "Junior", dob: today.AddYears(-14).ToDateTime(TimeOnly.MinValue));
        var created = await CreateWarrantAsync(child);

        await using (var db = CreateDb())
            Assert.True(await db.Warrants.IgnoreQueryFilters().Where(w => w.Id == created.Id).Select(w => w.SubjectIsJuvenile).SingleAsync());

        // D20, settled with the Permissions track (1.3): a warrant is never hidden because its subject is a juvenile. A
        // directive to apprehend must be enforceable by any officer, so 1.3's computed Juvenile restriction covers
        // incidents, arrests and citations, never Warrant. Every reader with warrant.read and nothing juvenile sees it
        // on every path, and no warrant DTO carries the flag.
        foreach (var role in new[] { Officer, Dispatcher })
        {
            ActWith(role);
            Assert.False(Assert.Single(await OnNameAsync(child)).Restricted);
            Assert.NotNull(await Send(new GetWarrantByIdQuery(created.Id)));
            Assert.Contains(created.Id, (await Send(new GetWarrantsPageQuery())).Items.Select(i => i.Id));
            Assert.Equal(1, Assert.Single(await Send(new GetActiveWarrantsForNamesQuery([child]))).ActiveCount);
        }
        foreach (var dto in new[] { typeof(WarrantDto), typeof(WarrantListItemDto), typeof(WarrantOnNameDto), typeof(ActiveWarrantMarkerDto) })
            Assert.DoesNotContain(dto.GetProperties(), p => p.Name.Contains("Juvenile", StringComparison.OrdinalIgnoreCase));
    }

    // ---- PR 3 review: the access and audit findings ----

    [Fact]
    public async Task A_sealed_warrant_never_supersedes_an_unsealed_one_from_either_side()
    {
        await SetAgencySettingAsync(AgencyA, ConfigurationKeys.SealedWarrantNotice, SealedWarrantNoticeModes.Hidden);
        var subject = await CreateNameAsync("Sample", "Superseded");
        var earlier = await CreateWarrantAsync(subject);
        var later = await CreateWarrantAsync(subject);
        ActWith(RecordsClerk);
        await Send(new SealWarrantCommand(later.Id, SealReason));
        var superseded = new WarrantStatusInput(WarrantStatusKind.Superseded, AgencyToday(), AgencyToday(), WarrantSource.Clerk,
            SupersededByWarrantId: later.Id);

        // Unsealed, the earlier warrant would tell every officer a later warrant exists that they cannot see.
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new RecordWarrantStatusCommand(earlier.Id, superseded)));
        Assert.Equal("warrant.supersede.sealed", refused.Code);

        // Sealed as well, it may be superseded; it cannot then be unsealed while the later one stays sealed.
        await Send(new SealWarrantCommand(earlier.Id, SealReason));
        await Send(new RecordWarrantStatusCommand(earlier.Id, superseded));
        refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UnsealWarrantCommand(earlier.Id)));
        Assert.Equal("warrant.unseal.superseded-by-sealed", refused.Code);

        // From the other side: a warrant that supersedes an unsealed one cannot be sealed.
        var first = await CreateWarrantAsync(subject);
        var second = await CreateWarrantAsync(subject);
        ActWith(RecordsClerk);
        await Send(new RecordWarrantStatusCommand(first.Id, superseded with { SupersededByWarrantId = second.Id }));
        refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SealWarrantCommand(second.Id, SealReason)));
        Assert.Equal("warrant.seal.supersedes-unsealed", refused.Code);

        // An officer sees the superseded warrant without any trace of a sealed one.
        ActWith(Officer);
        Assert.Equal(second.Id, (await Send(new GetWarrantByIdQuery(first.Id)))!.History.StatusEntries.Single().SupersededBy!.Id);
        Assert.DoesNotContain(await OnNameAsync(subject), w => w.Id == earlier.Id || w.Id == later.Id);
    }

    [Fact]
    public async Task Closing_and_confirming_follow_D23_recall_or_write_serve_or_recall()
    {
        var subject = await CreateNameAsync("Sample", "Matrix");
        var reader = new HashSet<string>(Officer.Where(p => p != Permissions.WarrantServe));
        var writeWithoutRecall = new HashSet<string>(RecordsClerk.Where(p => p != Permissions.WarrantRecall));
        var confirmation = new WarrantConfirmationInput(DateTime.UtcNow.AddMinutes(-5), WarrantConfirmedWith.Court, WarrantConfirmationOutcome.Confirmed);
        WarrantStatusInput Closing(WarrantStatusKind kind) => new(kind, AgencyToday(), AgencyToday(), WarrantSource.Clerk);

        var first = await CreateWarrantAsync(subject);
        ActWith(reader);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RecordWarrantConfirmationCommand(first.Id, confirmation)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RecordWarrantStatusCommand(first.Id, Closing(WarrantStatusKind.Recalled))));

        // The dispatcher confirms a hit with the court, and holds recall, not serve.
        ActWith(Dispatcher);
        await Send(new RecordWarrantConfirmationCommand(first.Id, confirmation));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RecordWarrantStatusCommand(first.Id, Closing(WarrantStatusKind.Expired))));

        // An edited role with write and no recall still closes warrants of every kind.
        ActWith(writeWithoutRecall);
        await Send(new RecordWarrantStatusCommand(first.Id, Closing(WarrantStatusKind.Quashed)));
        var second = await CreateWarrantAsync(subject);
        ActWith(writeWithoutRecall);
        await Send(new RecordWarrantStatusCommand(second.Id, Closing(WarrantStatusKind.Expired)));
        Assert.Equal(WarrantStatus.Expired, (await Send(new GetWarrantByIdQuery(second.Id)))!.Status);
    }

    [Fact]
    public async Task Withdrawing_a_validation_needs_the_validate_permission()
    {
        var created = await CreateWarrantAsync(await CreateNameAsync("Sample", "Validated"));
        ActWith(RecordsClerk);
        var validation = await Send(new RecordWarrantValidationCommand(created.Id,
            new(AgencyToday(), WarrantValidationContact.Court, WarrantValidationOutcome.NoLongerValid, Note: "Clerk says recalled")));
        var options = await Send(new GetWarrantOptionsQuery());
        var attempt = await Send(new RecordWarrantServiceAttemptCommand(created.Id,
            new(DateTime.UtcNow.AddHours(-1), options.AttemptResults.First().Id, ByText: "Ofc. Sample")));

        ActWith(new HashSet<string>(RecordsClerk.Where(p => p != Permissions.WarrantValidate)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new WithdrawWarrantEntryCommand(created.Id, WarrantHistoryKind.Validation, validation, "Wrong warrant")));
        await Send(new WithdrawWarrantEntryCommand(created.Id, WarrantHistoryKind.ServiceAttempt, attempt, "Wrong warrant"));

        ActWith(RecordsClerk);
        await Send(new WithdrawWarrantEntryCommand(created.Id, WarrantHistoryKind.Validation, validation, "Wrong warrant"));
        Assert.DoesNotContain(WarrantAttention.FoundNoLongerValid, (await Send(new GetWarrantByIdQuery(created.Id)))!.Attention);
    }

    [Fact]
    public async Task The_audit_row_says_what_was_recorded_without_its_text_or_a_sealed_warrants_links()
    {
        var subject = await CreateNameAsync("Sample", "Coded");
        var open = await CreateWarrantAsync(subject);
        var sealedOne = await CreateWarrantAsync(subject);
        ActWith(RecordsClerk);
        await Send(new RecordWarrantStatusCommand(open.Id, new(WarrantStatusKind.Cancelled, AgencyToday(), AgencyToday(), WarrantSource.Clerk,
            WarrantCancelReason.Duplicate, Note: "Same as the Elm Street warrant")));
        await Send(new SealWarrantCommand(sealedOne.Id, SealReason));
        var arrest = await ArrestAsync(subject, finalized: true);
        await Send(new RecordWarrantServiceCommand(sealedOne.Id, ByArrest(arrest)));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == open.Id || a.AggregateId == sealedOne.Id)
            .Select(a => new { a.AggregateId, a.Message, a.Payload })
            .ToListAsync();
        Assert.Contains(rows, r => r.AggregateId == open.Id && r.Message == "Warrant closing entry recorded: cancelled, duplicate.");
        Assert.Contains(rows, r => r.AggregateId == sealedOne.Id && r.Message == "Warrant service recorded: arrested.");
        Assert.DoesNotContain(rows, r => (r.Message + AuditLogValues.WithoutValues(r.Payload)).Contains("Elm"));
        Assert.DoesNotContain(rows, r => r.AggregateId == sealedOne.Id && AuditLogValues.WithoutValues(r.Payload).Contains(arrest.ToString()));

        // The values name the arrest, and are shown to nobody who may not read the sealed warrant: one who finds the entry by its person or its day included.
        Assert.Contains(rows, r => r.AggregateId == sealedOne.Id && r.Payload.Contains(arrest.ToString()));
        ActWith(null);
        Assert.All((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest()))).Items.Where(r => r.AggregateId == sealedOne.Id),
            r => Assert.DoesNotContain(arrest.ToString(), r.Payload));
    }

    [Fact]
    public async Task An_attempts_location_is_shown_only_to_a_reader_of_locations()
    {
        var created = await CreateWarrantAsync(await CreateNameAsync("Sample", "Tried"));
        var location = await CreateLocationAsync("Elm St");
        ActWith(Officer);
        var options = await Send(new GetWarrantOptionsQuery());
        await Send(new RecordWarrantServiceAttemptCommand(created.Id,
            new(DateTime.UtcNow.AddHours(-1), options.AttemptResults.First().Id, ByText: "Ofc. Sample", LocationId: location)));

        Assert.Equal(location, Assert.Single((await Send(new GetWarrantByIdQuery(created.Id)))!.History.Attempts).LocationId);
        ActWith(new HashSet<string>(Officer.Where(p => p != Permissions.LocationRead)));
        Assert.Null(Assert.Single((await Send(new GetWarrantByIdQuery(created.Id)))!.History.Attempts).LocationId);
    }

    [Fact]
    public async Task A_deceased_subject_whose_name_was_deleted_is_on_the_worklist_as_on_the_warrant()
    {
        var subject = await CreateNameAsync("Sample", "Deceased");
        var created = await CreateWarrantAsync(subject);
        await using (var db = CreateDb())
            await db.Names.IgnoreQueryFilters().Where(n => n.Id == subject)
                .ExecuteUpdateAsync(n => n.SetProperty(x => x.DeceasedDate, DateTime.UtcNow.Date.AddDays(-3)).SetProperty(x => x.IsDeleted, true));

        ActWith(RecordsClerk);
        Assert.Contains(WarrantAttention.SubjectDeceased, (await Send(new GetWarrantByIdQuery(created.Id)))!.Attention);
        Assert.Contains(created.Id, (await Send(new GetWarrantsPageQuery(NeedsAttentionOnly: true))).Items.Select(i => i.Id));

        // Reading the names to decide lifts their soft-delete filter only, never the warrants': a deleted warrant on a
        // deceased subject stays off the worklist.
        var deletedWarrant = await CreateWarrantAsync(await CreateNameAsync("Sample", "AlsoDeceased", dob: new DateTime(1960, 1, 1)));
        await using (var db = CreateDb())
            await db.Names.IgnoreQueryFilters().Where(n => n.Id == db.Warrants.IgnoreQueryFilters().Single(w => w.Id == deletedWarrant.Id).SubjectNameId)
                .ExecuteUpdateAsync(n => n.SetProperty(x => x.DeceasedDate, DateTime.UtcNow.Date.AddDays(-3)));
        ActWith(null);
        await Send(new SoftDeleteWarrantCommand(deletedWarrant.Id, "Entered in error"));
        ActWith(RecordsClerk);
        var worklist = (await Send(new GetWarrantsPageQuery(NeedsAttentionOnly: true))).Items.Select(i => i.Id).ToList();
        Assert.Contains(created.Id, worklist);
        Assert.DoesNotContain(deletedWarrant.Id, worklist);
    }

    // ---- PR 3, review round 1 ----

    [Fact]
    public async Task The_name_section_of_a_deleted_name_shows_its_closed_warrants_and_says_null_only_when_it_has_none()
    {
        var withClosed = await CreateNameAsync("Sample", "Closed");
        var created = await CreateWarrantAsync(withClosed);
        ActWith(RecordsClerk);
        await Send(new RecordWarrantStatusCommand(created.Id, new(WarrantStatusKind.Recalled, AgencyToday(), AgencyToday(), WarrantSource.Clerk)));
        var without = await CreateNameAsync("Sample", "Nothing");
        ActWith(null);
        await Send(new SoftDeleteNameCommand(withClosed));
        await Send(new SoftDeleteNameCommand(without));

        ActWith(Officer);
        Assert.Equal(created.Id, Assert.Single((await Send(new GetWarrantsForNameQuery(withClosed)))!).Id);
        // Told apart from a name with none without reading the name (no View row): null, a 404 over HTTP.
        Assert.Null(await Send(new GetWarrantsForNameQuery(without)));
        Assert.Null(await Send(new GetWarrantsForNameQuery(Guid.NewGuid())));
        Assert.NotNull(await Send(new GetWarrantsForNameQuery(await CreateNameAsync("Sample", "Present"))));
    }

    [Fact]
    public async Task A_withdrawal_never_makes_a_warrant_active_again_on_a_deleted_name()
    {
        var subject = await CreateNameAsync("Sample", "Withdrawn");
        var created = await CreateWarrantAsync(subject);
        ActWith(RecordsClerk);
        var recall = await Send(new RecordWarrantStatusCommand(created.Id, new(WarrantStatusKind.Recalled, AgencyToday(), AgencyToday(), WarrantSource.Clerk)));
        ActWith(null);
        await Send(new SoftDeleteNameCommand(subject));

        ActWith(RecordsClerk);
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new WithdrawWarrantEntryCommand(created.Id, WarrantHistoryKind.Status, recall.EntryId, "Recorded on the wrong warrant")));
        Assert.Equal("warrant.withdraw.subject-deleted", refused.Code);
        Assert.Equal(WarrantStatus.Recalled, (await Send(new GetWarrantByIdQuery(created.Id)))!.Status);

        // Its notes can still be kept up to date: a closed warrant's unchanged subject is not looked up again.
        await Send(new UpdateWarrantCommand(created.Id, await DetailsAsync(subject) with { Notes = "Paper returned to the court" }));
        Assert.Equal("Paper returned to the court", (await Send(new GetWarrantByIdQuery(created.Id)))!.Notes);
    }

    [Fact]
    public async Task A_history_entry_without_its_input_is_a_validation_failure()
    {
        var created = await CreateWarrantAsync(await CreateNameAsync("Sample", "Empty"));
        ActWith(RecordsClerk);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new RecordWarrantConfirmationCommand(created.Id, null!)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new RecordWarrantServiceAttemptCommand(created.Id, null!)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new RecordWarrantLocateCommand(created.Id, null!)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new RecordWarrantLocateCommand(created.Id, new(" ", AgencyToday()))));
    }

    [Fact]
    public async Task A_relink_records_the_two_names_and_its_reason_and_clears_the_check()
    {
        var from = await CreateNameAsync("Sample", "Wrong");
        var to = await CreateNameAsync("Sample", "Right");
        var created = await CreateWarrantAsync(from);
        ActAs(UserB, AgencyA);
        ActWith(Supervisor);
        await Send(new RecordWarrantSecondPartyCheckCommand(created.Id));

        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.WarrantSubject, created.Id, from, to, "Wrong person chosen at entry"));
        Assert.Contains(WarrantAttention.CheckPending, (await Send(new GetWarrantByIdQuery(created.Id)))!.Attention);

        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.AggregateId == created.Id && a.Message == "Warrant subject relinked to another name.");
        Assert.Contains(from.ToString(), row.Payload);
        Assert.Contains(to.ToString(), row.Payload);
        Assert.Contains("\"Reason\"", row.Payload);
    }

    [Fact]
    public async Task Two_closings_saved_at_once_cannot_both_stand()
    {
        var created = await CreateWarrantAsync(await CreateNameAsync("Sample", "Twice"));
        var today = AgencyToday();
        await using var first = CreateDb();
        await using var second = CreateDb();
        var a = await first.Warrants.SingleAsync(w => w.Id == created.Id);
        var b = await second.Warrants.SingleAsync(w => w.Id == created.Id);

        // D5: every closing changes the warrant's row, so the row version refuses the second of two saved at once.
        a.RecordStatus(new(WarrantStatusKind.Recalled, today, today, WarrantSource.Clerk), UserA, today);
        b.RecordStatus(new(WarrantStatusKind.Expired, today, today, WarrantSource.Clerk), UserA, today);
        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var check = CreateDb();
        var saved = await check.Warrants.SingleAsync(w => w.Id == created.Id);
        Assert.Equal(WarrantStatus.Recalled, saved.WarrantStatus);
        Assert.Single(saved.StatusEntries);
    }

    // ---- PR 3, review round 2 ----

    [Fact]
    public async Task A_warrant_that_supersedes_another_cannot_be_deleted()
    {
        var subject = await CreateNameAsync("Sample", "Later");
        var earlier = await CreateWarrantAsync(subject);
        var later = await CreateWarrantAsync(subject);
        ActWith(RecordsClerk);
        await Send(new RecordWarrantStatusCommand(earlier.Id,
            new(WarrantStatusKind.Superseded, AgencyToday(), AgencyToday(), WarrantSource.Clerk, SupersededByWarrantId: later.Id)));

        ActWith(Supervisor);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteWarrantCommand(later.Id, "Entered in error")));
        Assert.Equal("warrant.delete.not-allowed", refused.Code);
    }

    [Fact]
    public async Task An_arrest_made_before_the_warrant_was_issued_cannot_serve_it()
    {
        var subject = await CreateNameAsync("Sample", "Earlier");
        var created = await CreateWarrantAsync(subject);
        Guid arrestId;
        await using (var db = CreateDb())
        {
            var arrest = new ArrestFactory().Create(JurisdictionId, AgencyA, subject, DateTime.UtcNow.AddDays(-60), "AR-OLD-1");
            arrest.Finalize();
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
        }

        ActWith(Officer);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new RecordWarrantServiceCommand(created.Id, ByArrest(arrestId))));
        Assert.Contains("before the warrant was issued", refused.Message);
    }

    [Fact]
    public async Task A_charge_list_holding_nothing_is_a_validation_failure()
    {
        var subject = await CreateNameAsync("Sample", "NullCharge");
        ActWith(RecordsClerk);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(async () =>
            await Send(new CreateWarrantCommand(await DetailsAsync(subject) with { Charges = [null!] })));
    }

    [Fact]
    public async Task Outside_Texas_the_clear_reminder_names_no_Texas_system()
    {
        await SetAgencySettingAsync(AgencyB, ConfigurationKeys.AgencyState, "OK");
        ActAs(UserB, AgencyB);
        ActWith(RecordsClerk);
        var created = await Send(new CreateWarrantCommand(await DetailsAsync(await CreateNameAsync("Okla", "Clear"), "ARREST")));
        await Send(new RecordWarrantStateFileEntryCommand(created.Id, new(WarrantStateFileEntryKind.Entered, AgencyToday(), ByText: "OLETS")));

        var result = await Send(new RecordWarrantStatusCommand(created.Id, new(WarrantStatusKind.Recalled, AgencyToday(), AgencyToday(), WarrantSource.Clerk)));
        Assert.Equal("Recorded as entered in the state file and NCIC: cancel it there now, and record the cancel here.", result.Reminder);
        Assert.DoesNotContain("TCIC", (await Send(new GetWarrantByIdQuery(created.Id)))!.StatusSentence);
    }

    [Fact]
    public async Task The_attention_worklist_holds_each_kind_a_person_must_act_on_and_history_leaves_the_version_alone()
    {
        var today = AgencyToday();
        var notConfirmed = await CreateWarrantAsync(await CreateNameAsync("Sample", "Unconfirmed"));
        var noLongerValid = await CreateWarrantAsync(await CreateNameAsync("Sample", "Invalid"));
        var located = await CreateWarrantAsync(await CreateNameAsync("Sample", "Held"));
        var quiet = await CreateWarrantAsync(await CreateNameAsync("Sample", "Quiet"));
        ActWith(RecordsClerk);
        var before = (await Send(new GetWarrantByIdQuery(notConfirmed.Id)))!.Version;
        await Send(new RecordWarrantConfirmationCommand(notConfirmed.Id,
            new(DateTime.UtcNow.AddMinutes(-30), WarrantConfirmedWith.Court, WarrantConfirmationOutcome.NotConfirmed)));
        await Send(new RecordWarrantValidationCommand(noLongerValid.Id, new(today, WarrantValidationContact.Court, WarrantValidationOutcome.NoLongerValid)));
        await Send(new RecordWarrantLocateCommand(located.Id, new("Lakeview County Sheriff's Office", today)));

        var worklist = (await Send(new GetWarrantsPageQuery(NeedsAttentionOnly: true))).Items.Select(i => i.Id).ToList();
        Assert.Contains(notConfirmed.Id, worklist);
        Assert.Contains(noLongerValid.Id, worklist);
        Assert.Contains(located.Id, worklist);
        Assert.DoesNotContain(quiet.Id, worklist);

        // A history entry is not an edit of the facts: the version a clerk began editing with still saves.
        Assert.Equal(before, (await Send(new GetWarrantByIdQuery(notConfirmed.Id)))!.Version);
        await Send(new AcquireWarrantLockCommand(notConfirmed.Id));
        await Send(new UpdateWarrantCommand(notConfirmed.Id, await DetailsAsync((await Send(new GetWarrantByIdQuery(notConfirmed.Id)))!.Subject.NameId) with { JudgeName = "Hon. Sample" }, before));
    }

    [Fact]
    public async Task An_unmerge_that_parts_the_arrestee_from_the_subject_flags_the_service_for_review()
    {
        // D15: served by an arrest of the same person through a merge; the unmerge says they were two people.
        var subject = await CreateNameAsync("Sample", "Kept");
        var arrestee = await CreateNameAsync("Sample", "Parted");
        var created = await CreateWarrantAsync(subject);
        var arrest = await ArrestAsync(arrestee, finalized: true);
        ActWith(Supervisor);
        var merge = await Send(new MergeNamesCommand(subject, arrestee, [], "Same person"));

        ActWith(Officer);
        await Send(new RecordWarrantServiceCommand(created.Id, ByArrest(arrest)));
        Assert.DoesNotContain(WarrantAttention.ServiceNeedsReview, (await Send(new GetWarrantByIdQuery(created.Id)))!.Attention);

        ActWith(Supervisor);
        await Send(new UnmergeNameCommand(merge.MergeId, "Not the same person"));
        ActWith(Officer);
        var warrant = (await Send(new GetWarrantByIdQuery(created.Id)))!;
        Assert.Equal(WarrantStatus.Served, warrant.Status);
        Assert.Contains(WarrantAttention.ServiceNeedsReview, warrant.Attention);
    }

    // ---- PR 3, review round 3 ----

    [Fact]
    public async Task Only_a_reader_of_sealed_warrants_changes_what_other_readers_see_of_them()
    {
        // An administrator who may not read sealed warrants must not switch Hidden to the notice and learn who has one.
        ActWith(RolePermissions.For(RoleNames.Admin));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetAgencyConfigurationCommand(ConfigurationKeys.SealedWarrantNotice, SealedWarrantNoticeModes.Hidden)));

        ActWith(new HashSet<string>([.. RolePermissions.For(RoleNames.Admin), Permissions.WarrantConfidential]));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.SealedWarrantNotice, SealedWarrantNoticeModes.Hidden));
    }

    [Fact]
    public async Task A_warrant_number_searched_is_never_readable_in_the_audit_trail()
    {
        var created = await CreateWarrantAsync(await CreateNameAsync("Sample", "Searched"));
        ActWith(RecordsClerk);
        Assert.Single((await Send(new GetWarrantsPageQuery(Search: WarrantNumber))).Items);

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.EventType.Contains("GetWarrantsPage") || a.Message.Contains("GetWarrantsPage"))
            .Select(a => a.Message + " " + a.Payload).ToListAsync();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.DoesNotContain(WarrantNumber, r));
    }

    [Fact]
    public async Task A_subject_changed_on_the_form_is_kept_in_the_relink_history()
    {
        var first = await CreateNameAsync("Sample", "First");
        var second = await CreateNameAsync("Sample", "Second");
        var created = await CreateWarrantAsync(first);
        ActWith(RecordsClerk);
        await Send(new UpdateWarrantCommand(created.Id, await DetailsAsync(second)));

        var relink = Assert.Single((await Send(new GetWarrantByIdQuery(created.Id)))!.History.Relinks);
        Assert.Equal((first, second), (relink.FromNameId, relink.ToNameId));

        // A reader who may not read names sees that it changed, not between whom.
        ActWith(new HashSet<string>(RecordsClerk.Where(p => p != Permissions.NameRead)));
        relink = Assert.Single((await Send(new GetWarrantByIdQuery(created.Id)))!.History.Relinks);
        Assert.Null(relink.FromNameId);
    }

    [Fact]
    public async Task The_history_rules_reach_a_screen_as_field_errors()
    {
        var created = await CreateWarrantAsync(await CreateNameAsync("Sample", "Fields"));
        ActWith(RecordsClerk);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new RecordWarrantStatusCommand(created.Id, new(WarrantStatusKind.Cancelled, AgencyToday(), AgencyToday(), WarrantSource.Clerk, Note: "Dup"))));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new RecordWarrantServiceCommand(created.Id, new(WarrantServiceMethod.Surrendered, DateTime.UtcNow.AddHours(-1)))));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new RecordWarrantStateFileEntryCommand(created.Id, new(WarrantStateFileEntryKind.Entered, AgencyToday(), ByText: "TCIC", Number: "W-12"))));
    }
}

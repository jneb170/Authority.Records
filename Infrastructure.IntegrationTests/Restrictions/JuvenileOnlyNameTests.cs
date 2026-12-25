using Infrastructure.IntegrationTests.Attachments;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Shared.Infrastructure.Attachments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Mugshots.Queries.GetMugshotsByOwner;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Merging.Queries.GetNameMerges;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Names.Queries.GetNamesByJurisdiction;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Search;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Application.Relationships.Queries.GetRecordRelationships;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.ValueObjects;
using Modules.Records.Domain.Warrants;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, D15 (PR 4c, fourth part): a name of the shared index that is only a juvenile subject is hidden, in every read
/// of the index, from a user who does not qualify for Juvenile and can see none of its records. As the four readers of
/// "Where it is enforced": an officer who took no part sees it nowhere; the report's author, a contributor (who saved the
/// report before it became Juvenile) and a holder of <c>restricted.juvenile</c> see it everywhere. Names that are also a
/// victim, a witness or an adult subject stay visible to everyone, and so does the juvenile's duplicate, which is on no record.
/// </summary>
public sealed class JuvenileOnlyNameTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid Contributor = Guid.NewGuid();
    private static readonly Guid Holder = Guid.NewGuid();

    public enum Reader { Outsider, Author, Contributor, Holder }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
    }

    private sealed record People(
        Guid IncidentId, Guid ArrestId, string JuvenileFirst,
        Guid Juvenile, long JuvenileNumber, Guid Duplicate, long DuplicateNumber,
        Guid Witness, Guid AdultSuspect, Guid ChildVictim);

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    /// <summary>
    /// UserA's report: a contributor links an adult witness while it is unrestricted; then UserA links a fourteen-year-old
    /// suspect (the report becomes Juvenile), an adult co-suspect and a twelve-year-old victim, and arrests the juvenile on the
    /// report. The juvenile is also entered a second time, on no record.
    /// </summary>
    private async Task<People> ReportAsync()
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();

        ActAs(Contributor, AgencyA);
        var witness = await CreateNameAsync("ADULT", "WIT" + Suffix(), YearsAgo(40));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, witness,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));

        ActAs(UserA, AgencyA);
        var juvenileFirst = "KID" + Suffix();
        var juvenile = await CreateNameAsync("YOUNG", juvenileFirst, YearsAgo(14));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile, suspect));
        var adultSuspect = await CreateNameAsync("OLDER", "CO" + Suffix(), YearsAgo(35));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, adultSuspect, suspect));
        var childVictim = await CreateNameAsync("SMALL", "VIC" + Suffix(), YearsAgo(12));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, childVictim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var duplicate = await CreateNameAsync("YOUNG", juvenileFirst, YearsAgo(14));
        var today = DateTime.UtcNow.Date;
        var arrestedAt = new DateTime(today.Year, today.Month, today.Day, 10, 0, 0, DateTimeKind.Unspecified).AddDays(-1);
        var arrestNumber = await Send(new CreateArrestCommand(juvenile, arrestedAt, [], NextIncidentNumber("AR-"), incidentId));
        // A photo of the juvenile, on their name record.
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];
        await Send(new UploadMugshotCommand(MugshotOwnerTypes.Name, juvenile, "photo.png", "image/png", png, MakePrimary: true));

        await using var db = CreateDb();
        var arrestId = await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == arrestNumber).Select(a => a.Id).SingleAsync();
        // The juvenile is on two records, the incident and the arrest, as their juvenile subject; nobody else is only one.
        Assert.Equal(
            new[] { incidentId, arrestId }.Order(),
            (await db.JuvenileOnlyNameRecords.Where(j => j.NameId == juvenile).Select(j => j.RecordId).ToListAsync()).Order());
        Assert.Equal(2, await db.JuvenileOnlyNameRecords.CountAsync());
        return new People(
            incidentId, arrestId, juvenileFirst,
            juvenile, await NumberAsync(db, juvenile), duplicate, await NumberAsync(db, duplicate),
            witness, adultSuspect, childVictim);
    }

    private static string Suffix() => Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    private static Task<long> NumberAsync(AppDbContext db, Guid nameId) =>
        db.Names.IgnoreQueryFilters().Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();

    private void ActAsReader(Reader reader)
    {
        switch (reader)
        {
            case Reader.Outsider: ActAs(Outsider, AgencyA); ActWith(Officer); break;
            case Reader.Author: ActAs(UserA, AgencyA); ActWith(Officer); break;
            case Reader.Contributor: ActAs(Contributor, AgencyA); ActWith(Officer); break;
            case Reader.Holder: ActAs(Holder, AgencyA); ActWith(Supervisor); break;
        }
    }

    /// <summary>Runs <paramref name="read"/> with <paramref name="extra"/> added to the reader's permissions.</summary>
    private async Task<T> WithAsync<T>(string extra, Func<Task<T>> read)
    {
        var (_, _, held) = Acting;
        ActWith(new HashSet<string>(held ?? Supervisor) { extra });
        try
        {
            return await read();
        }
        finally
        {
            ActWith(held);
        }
    }

    /// <summary>Whether the search box's person group showed the name for the term.</summary>
    private async Task<bool> InSearchBoxAsync(string term, Guid nameId) =>
        (await Send(new SearchAllQuery(term, SearchKinds.Person))).Groups.SelectMany(g => g.Items).Any(i => i.RecordId == nameId);

    /// <summary>Every read of the name index, each answering whether it showed the juvenile's name to the reader.</summary>
    private async Task<IReadOnlyDictionary<string, bool>> NameSurfacesAsync(People people)
    {
        var page = await Send(new GetNamesPageQuery(PageSize: 100));
        return new Dictionary<string, bool>
        {
            ["by id"] = await Send(new GetNameByIdQuery(people.Juvenile)) is not null,
            ["by number"] = await Send(new GetNameByRecordNumberQuery(people.JuvenileNumber)) is not null,
            ["profile"] = await Send(new GetNameProfileQuery(people.Juvenile)) is not null,
            ["list"] = page.Items.Any(n => n.Id == people.Juvenile),
            // The count and the pager agree with what the list shows: five names in all, one of them hidden.
            ["list count"] = page.TotalCount == 5,
            ["search"] = (await Send(new SearchNamesQuery(NameContains: people.JuvenileFirst))).Any(n => n.Id == people.Juvenile),
            // The search box's person group (roadmap 1.14, D4), by the name and by its record number.
            ["search box"] = await InSearchBoxAsync(people.JuvenileFirst, people.Juvenile),
            ["search box by number"] = await InSearchBoxAsync(people.JuvenileNumber.ToString(), people.Juvenile),
            ["type-ahead (the jurisdiction's names)"] = (await Send(new GetNamesByJurisdictionQuery())).Any(n => n.Id == people.Juvenile),
            // Search before create, as a new name of the same person runs it.
            ["matches"] = (await Send(new FindNameMatchesQuery("Person", "YOUNG", people.JuvenileFirst, YearsAgo(14))))
                .Any(m => m.NameId == people.Juvenile),
            ["relationships"] = await Send(new GetRecordRelationshipsQuery("Name", people.JuvenileNumber)) is not null,
            ["print"] = await PrintsAsync(people.JuvenileNumber),
            // The name export withholds every juvenile's row by age (1.7) and counts it: the juvenile, their duplicate and the
            // child victim for a reader who sees all three; a name hidden from the reader is not reached, so not counted (D33).
            ["export"] = (await WithAsync(Permissions.RecordsExport, () => Send(new ExportNameListCommand(new GetNamesPageQuery(PageSize: 100)))))
                .WithheldCount == 3,
            ["merge preview"] = await WithAsync(Permissions.NameMerge,
                () => Send(new GetNameMergePreviewQuery(people.JuvenileNumber, people.DuplicateNumber))) is not null,
            ["name links"] = (await WithAsync(Permissions.NameMerge, () => Send(new GetNameLinksQuery(people.Juvenile)))).Count > 0,
            // A photo hangs off its name: a hidden name's photos are not found either (the owner check asks D15 itself).
            ["photos of the name"] = (await Send(new GetMugshotsByOwnerQuery(MugshotOwnerTypes.Name, people.Juvenile))).Count > 0,
            // The audit viewer keeps a row about the name, and its time, user and action, but withholds its text.
            ["audit rows"] = (await WithAsync(Permissions.AuditRead, () => Send(new GetJurisdictionAuditLogsQuery(
                    new AuditLogSearchRequest(RecordType: "Name", PageSize: 200))))).Items
                .Where(r => r.AggregateId == people.Juvenile)
                .All(r => !r.RecordRestricted),
        };
    }

    private async Task<bool> PrintsAsync(long recordNumber)
    {
        var (_, _, held) = Acting;
        ActWith(new HashSet<string>(held ?? Supervisor) { Permissions.RecordsPrint });
        try
        {
            await Send(new PrintNameReportCommand(RecordNumber: recordNumber));
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        finally
        {
            ActWith(held);
        }
    }

    private static void AssertEverywhere(IReadOnlyDictionary<string, bool> surfaces, bool expected, Reader reader)
    {
        var wrong = surfaces.Where(s => s.Value != expected).Select(s => s.Key).ToList();
        Assert.True(wrong.Count == 0,
            $"{reader} should {(expected ? "" : "not ")}see the juvenile's name on: {string.Join(", ", wrong)}");
    }

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, true)]
    [InlineData(Reader.Holder, true)]
    public async Task A_name_that_is_only_a_juvenile_subject_shows_in_the_index_only_to_those_who_may_see_one_of_its_records(Reader reader, bool sees)
    {
        var people = await ReportAsync();

        ActAsReader(reader);
        AssertEverywhere(await NameSurfacesAsync(people), sees, reader);
    }

    [Theory]
    [InlineData(Reader.Outsider)]
    [InlineData(Reader.Author)]
    [InlineData(Reader.Contributor)]
    [InlineData(Reader.Holder)]
    public async Task A_name_held_for_a_court_order_shows_in_the_index_only_to_those_who_carry_orders_out(Reader reader)
    {
        var people = await ReportAsync();
        await HoldForCourtOrderAsync(CourtOrders.NameRecord, people.Juvenile);

        ActAsReader(reader);
        AssertEverywhere(await NameSurfacesAsync(people), false, reader);

        // The same user, once they may carry orders out: what the juvenile rule alone would show them.
        ActWith(new HashSet<string>(Acting.Permissions!) { Permissions.CourtOrderCarryOut });
        AssertEverywhere(await NameSurfacesAsync(people), reader != Reader.Outsider, reader);
    }

    /// <summary>
    /// Another court's warrant or protection order is not this order's to empty, and cannot be served or enforced without the name
    /// on it: it keeps saying whom it is on, and leads to no name record.
    /// </summary>
    [Fact]
    public async Task A_warrant_and_a_protection_order_still_name_whoever_they_are_on_while_the_name_is_held()
    {
        var people = await ReportAsync();
        var (orderId, _) = await OrderRestrainingTheJuvenileAsync(people);
        var warrantId = await WarrantOnAsync(people.Juvenile);
        await HoldForCourtOrderAsync(CourtOrders.NameRecord, people.Juvenile);

        ActAsReader(Reader.Outsider);
        Assert.Equal("YOUNG, KID", (await Send(new GetWarrantByIdQuery(warrantId)))!.Subject.NameAsOnWarrant);
        Assert.Equal("YOUNG, " + people.JuvenileFirst,
            (await Send(new GetProtectionOrderByIdQuery(orderId)))!.Parties.Single(p => p.Role == ProtectionOrderPartyRole.Restrained).DisplayName);
        Assert.Null(await Send(new GetNameByIdQuery(people.Juvenile)));
    }

    [Fact]
    public async Task A_name_held_for_a_court_order_is_hidden_from_every_agency_that_shares_the_index()
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var name = await CreateNameAsync("SHARED", "ADULT" + Suffix(), YearsAgo(40));
        ActAs(UserB, AgencyB);
        ActWith(Supervisor);
        Assert.NotNull(await Send(new GetNameByIdQuery(name)));

        await HoldForCourtOrderAsync(CourtOrders.NameRecord, name);

        Assert.Null(await Send(new GetNameByIdQuery(name)));
        Assert.DoesNotContain((await Send(new GetNamesPageQuery(PageSize: 100))).Items, n => n.Id == name);
        Assert.Empty(await Send(new SearchNamesQuery(NameContains: "SHARED")));
        Assert.False(await InSearchBoxAsync("SHARED", name));
        await using (var db = CreateDb())
            Assert.False(await db.Names.AnyAsync(n => n.Id == name));

        ActWith(new HashSet<string>(Supervisor) { Permissions.CourtOrderCarryOut });
        Assert.NotNull(await Send(new GetNameByIdQuery(name)));
    }

    [Fact]
    public async Task A_juvenile_only_name_shows_only_through_a_record_within_the_readers_scope()
    {
        // Roadmap 1.3, PR 5: a contributor sees the juvenile's name through the report they took part in, but only while their
        // read scope covers the report; a contributor is not "assigned" (D21), so own and assigned scope do not.
        var people = await ReportAsync();
        var reads = new HashSet<string>(Officer);

        async Task<bool> SeesAsync()
            => await Send(new GetNameByIdQuery(people.Juvenile)) is not null
               & (await Send(new GetNamesPageQuery(PageSize: 100))).Items.Any(n => n.Id == people.Juvenile)
               & (await Send(new SearchNamesQuery(NameContains: people.JuvenileFirst))).Any(n => n.Id == people.Juvenile)
               & await InSearchBoxAsync(people.JuvenileFirst, people.Juvenile);

        ActAs(Contributor, AgencyA);
        ActWith(reads);
        Assert.True(await SeesAsync());

        foreach (var scope in new[] { PermissionScope.Own, PermissionScope.Assigned })
        {
            ActWith(reads, new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = scope, [Permissions.ArrestRead] = scope });
            Assert.False(await SeesAsync());
        }

        // The juvenile is also on the arrest, which the contributor took no part in: reading arrests agency-wide does not show it.
        ActWith(reads, new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        Assert.False(await SeesAsync());

        // The author reads both records at own scope, and still sees the name.
        ActAs(UserA, AgencyA);
        ActWith(reads, new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own, [Permissions.ArrestRead] = PermissionScope.Own });
        Assert.True(await SeesAsync());
    }

    [Fact]
    public async Task The_audit_viewer_keeps_a_hidden_names_rows_and_withholds_their_text()
    {
        var people = await ReportAsync();

        ActAsReader(Reader.Outsider);
        var rows = (await WithAsync(Permissions.AuditRead, () => Send(new GetJurisdictionAuditLogsQuery(
            new AuditLogSearchRequest(RecordType: "Name", PageSize: 200))))).Items.Where(r => r.AggregateId == people.Juvenile).ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, r =>
        {
            Assert.True(r.RecordRestricted);
            Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, r.Message);
            Assert.Equal(string.Empty, r.Payload);
        });
    }

    /// <summary>
    /// A Super user reads every jurisdiction's rows and has none of their own to ask an agency's field contact holds by: the page that names
    /// a hidden name is read all the same, that name's rows withheld and the others' not.
    /// </summary>
    [Fact]
    public async Task The_super_users_viewer_reads_a_page_that_names_a_hidden_name_and_withholds_its_rows()
    {
        var people = await ReportAsync();

        ActAs(Holder, Guid.Empty);
        ActInRole(RoleNames.Super);
        var rows = (await Send(new GetSuperAuditLogsQuery(new AuditLogSearchRequest(RecordType: "Name", PageSize: 200)))).Items;

        var hidden = rows.Where(r => r.AggregateId == people.Juvenile).ToList();
        Assert.NotEmpty(hidden);
        Assert.All(hidden, r => Assert.Equal(
            (true, AuditLogQueryExecutor.RestrictedMessage, string.Empty, null), (r.RecordRestricted, r.Message, r.Payload, r.NavigationUrl)));
        var open = rows.Where(r => r.AggregateId == people.Witness).ToList();
        Assert.NotEmpty(open);
        Assert.All(open, r => Assert.False(r.RecordRestricted));
    }

    [Fact]
    public async Task The_audit_viewer_withholds_the_rows_of_a_file_on_a_hidden_name_as_the_names_own()
    {
        // Roadmap 1.8 PR 4c, D34: a name's file is about the name.
        var people = await ReportAsync();
        await using var uploads = new TestUploads();
        var file = await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Name, people.Juvenile,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Tattoo, left forearm"));

        async Task<List<AuditLogEntryDto>> RowsAsync(Reader reader)
        {
            ActAsReader(reader);
            return (await WithAsync(Permissions.AuditRead, () => Send(new GetJurisdictionAuditLogsQuery(
                new AuditLogSearchRequest(RecordType: AuditSubjects.Attachment, PageSize: 200))))).Items
                .Where(r => r.AggregateId == file.Id).ToList();
        }

        var hidden = await RowsAsync(Reader.Outsider);
        Assert.NotEmpty(hidden);
        Assert.All(hidden, r =>
        {
            Assert.True(r.RecordRestricted);
            Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, r.Message);
        });
        var shown = await RowsAsync(Reader.Holder);
        Assert.NotEmpty(shown);
        Assert.All(shown, r => Assert.False(r.RecordRestricted));

        // To the outsider the name and its files are not there.
        ActAsReader(Reader.Outsider);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Name, people.Juvenile)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetAttachmentQuery(file.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Name,
            people.Juvenile, await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Another")));
    }

    [Theory]
    [InlineData(Reader.Outsider)]
    [InlineData(Reader.Holder)]
    public async Task A_victim_a_witness_an_adult_co_suspect_and_a_duplicate_on_no_record_stay_visible_to_everyone(Reader reader)
    {
        var people = await ReportAsync();

        ActAsReader(reader);
        foreach (var name in new[] { people.Witness, people.AdultSuspect, people.ChildVictim, people.Duplicate })
            Assert.NotNull(await Send(new GetNameByIdQuery(name)));
    }

    [Fact]
    public async Task A_place_on_a_record_as_a_witness_opens_the_name_and_its_unlinking_hides_it_again()
    {
        var people = await ReportAsync();

        // The author, who sees the name, puts the juvenile on an unrestricted report as a witness: the name is not only a
        // juvenile subject now. (The outsider could not: the name is not found for them, as the last test shows.)
        ActAsReader(Reader.Author);
        var other = await CreateIncidentAsync();
        var link = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, other, people.Juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        ActAsReader(Reader.Outsider);
        Assert.NotNull(await Send(new GetNameByIdQuery(people.Juvenile)));
        await using (var db = CreateDb())
            Assert.False(await db.JuvenileOnlyNameRecords.AnyAsync(j => j.NameId == people.Juvenile));

        ActAsReader(Reader.Author);
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, link));
        ActAsReader(Reader.Outsider);
        Assert.Null(await Send(new GetNameByIdQuery(people.Juvenile)));
    }

    [Fact]
    public async Task A_save_of_one_person_works_out_only_that_person_and_a_save_of_the_report_everyone_on_it()
    {
        var people = await ReportAsync();
        // The juvenile's rows are taken away by hand, so any save that works the juvenile out again puts them back.
        async Task<int> JuvenileRowsAsync()
        {
            await using var db = CreateDb();
            return await db.JuvenileOnlyNameRecords.CountAsync(j => j.NameId == people.Juvenile);
        }
        await using (var db = CreateDb())
            await db.JuvenileOnlyNameRecords.Where(j => j.NameId == people.Juvenile).ExecuteDeleteAsync();

        // Opening the juvenile's own record for editing changes nothing D15 reads, so it works out nothing.
        ActAsReader(Reader.Author);
        await Send(new AcquireNameLockCommand(people.Juvenile));
        await Send(new ReleaseNameLockCommand(people.Juvenile));
        Assert.Equal(0, await JuvenileRowsAsync());

        // Changing the adult co-suspect works out the co-suspect, not everyone beside them on their reports (review).
        (string Last, string? First, DateTime? Born) adult;
        await using (var db = CreateDb())
            adult = await db.Names.IgnoreQueryFilters().Where(n => n.Id == people.AdultSuspect)
                .Select(n => new ValueTuple<string, string?, DateTime?>(n.LastOrBusinessName, n.FirstName, n.DateOfBirth)).SingleAsync();
        await Send(new AcquireNameLockCommand(people.AdultSuspect));
        await Send(Versioned(new UpdateNameDetailsCommand(people.AdultSuspect, NameTypes.Person, adult.Last, adult.First, null, null, null,
            adult.Born, null, null, null, 181, null, null, null, null, null, null, null, false, null)));
        Assert.Equal(0, await JuvenileRowsAsync());

        // A save of the report works out everyone on it.
        var another = await CreateNameAsync("ADULT", "TWO" + Suffix(), YearsAgo(50));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, people.IncidentId, another,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        Assert.Equal(2, await JuvenileRowsAsync()); // the incident and the arrest
    }

    [Fact]
    public async Task Correcting_a_linked_incidents_date_works_out_its_arrests_arrestee_again()
    {
        // An arrestee who is seventeen on the arrest, on an arrest linked to a draft incident (review, round 3).
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var incidentNumber = NextIncidentNumber("26-");
        var incidentId = await CreateIncidentAsync(open: false, number: incidentNumber);
        var today = DateTime.UtcNow.Date;
        var arrestee = await CreateNameAsync("NEARLY", "GROWN" + Suffix(), today.AddYears(-17).AddMonths(-2));
        var arrestedAt = new DateTime(today.Year, today.Month, today.Day, 10, 0, 0, DateTimeKind.Unspecified).AddDays(-1);
        await Send(new CreateArrestCommand(arrestee, arrestedAt, [], NextIncidentNumber("AR-"), incidentId));

        async Task<bool> OutsiderFindsAsync()
        {
            var acting = Acting;
            ActAsReader(Reader.Outsider);
            var found = await Send(new GetNameByIdQuery(arrestee)) is not null;
            ActAs(acting.UserId, acting.AgencyId);
            ActWith(acting.Permissions);
            return found;
        }
        async Task CorrectOccurredOnAsync(DateTime on) =>
            await Send(new UpdateIncidentDetailsCommand(incidentId,
                new IncidentDetails { IncidentNum = incidentNumber, Description = "Corrected", LocalNum = string.Empty },
                null, on, null));
        Assert.True(await OutsiderFindsAsync());

        // The incident happened six months ago, when the arrestee was sixteen: the arrest's conduct date is the incident's,
        // so the arrestee is a juvenile subject of it, and only that.
        await CorrectOccurredOnAsync(today.AddMonths(-6));
        Assert.False(await OutsiderFindsAsync());

        // Corrected back to the day of the arrest: an adult again, and found.
        await CorrectOccurredOnAsync(today.AddDays(-1));
        Assert.True(await OutsiderFindsAsync());
    }

    [Fact]
    public async Task A_name_merged_into_a_hidden_one_follows_it_and_whoever_sees_the_survivor_sees_both()
    {
        var people = await ReportAsync();
        ActAsReader(Reader.Holder);
        await WithAsync(Permissions.NameMerge, () => Send(new MergeNamesCommand(people.Juvenile, people.Duplicate, [], "The same child entered twice.")));

        ActAsReader(Reader.Outsider);
        Assert.Null(await Send(new GetNameByIdQuery(people.Duplicate)));
        Assert.Null(await Send(new GetNameByRecordNumberQuery(people.DuplicateNumber)));
        Assert.Empty(await Send(new GetNameMergesQuery(people.Duplicate)));

        ActAsReader(Reader.Author);
        Assert.NotNull(await Send(new GetNameByIdQuery(people.Duplicate)));
        Assert.Single(await Send(new GetNameMergesQuery(people.Juvenile)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_duplicate_scan_keeps_a_hidden_names_pair_which_only_reviewers_who_may_see_it_are_shown(bool scheduled)
    {
        var people = await ReportAsync();

        // The administrator holds name.merge but not restricted.juvenile: the scan still matches the whole index.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(RolePermissions.For(RoleNames.Admin));
        // Before any scan there are no counts to withhold: the queue says nothing that a hidden name exists.
        Assert.False((await Send(new GetNameDuplicateCandidatesQuery())).LastScanCountsWithheld);
        // The counts the administrator is told leave the hidden pair out, so "scan now" is no probe for a hidden name. The host's own scan,
        // with nobody signed in, tells nobody its counts.
        if (scheduled)
            await RunNameDuplicateScanAsync();
        else
            Assert.Equal(0, (await Send(new ScanNameDuplicatesCommand(FullScan: true))).PairsFound);
        var adminQueue = await Send(new GetNameDuplicateCandidatesQuery());
        Assert.Equal(0, adminQueue.LastPairsFound);
        // And says so, so the queue shows when the scan ran, never "0 pairs added" (classic retirement B9).
        Assert.True(adminQueue.LastScanCountsWithheld);
        Assert.DoesNotContain(adminQueue.Items, p => p.First.NameId == people.Juvenile || p.Second.NameId == people.Juvenile);
        Assert.Equal(adminQueue.Items.Count, adminQueue.OpenCount);

        await using (var db = CreateDb())
            Assert.True(await db.NameDuplicateCandidates.AnyAsync(c =>
                c.Status == NameDuplicateStatuses.Open
                && (c.FirstNameId == people.Juvenile || c.SecondNameId == people.Juvenile)));

        ActAsReader(Reader.Holder);
        var queue = await WithAsync(Permissions.NameMerge, () => Send(new GetNameDuplicateCandidatesQuery()));
        Assert.Contains(queue.Items, p => p.First.NameId == people.Juvenile || p.Second.NameId == people.Juvenile);
        Assert.False(queue.LastScanCountsWithheld);

        // A second scan by the administrator does not take the pair off as no longer matching.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(RolePermissions.For(RoleNames.Admin));
        await Send(new ScanNameDuplicatesCommand(FullScan: true));
        await using (var db = CreateDb())
            Assert.True(await db.NameDuplicateCandidates.AnyAsync(c =>
                c.Status == NameDuplicateStatuses.Open
                && (c.FirstNameId == people.Juvenile || c.SecondNameId == people.Juvenile)));
    }

    [Fact]
    public async Task The_rows_are_the_same_after_a_rebuild_by_an_administrator_who_does_not_qualify()
    {
        var people = await ReportAsync();
        // Taken away first, so the rows below are the rebuild's own.
        await using (var cleared = CreateDb())
            await cleared.JuvenileOnlyNameRecords.ExecuteDeleteAsync();
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.AdminMaintenance });
        await Send(new RebuildReadModelsCommand());

        ActAsReader(Reader.Outsider);
        Assert.Null(await Send(new GetNameByIdQuery(people.Juvenile)));
        ActAsReader(Reader.Contributor);
        Assert.NotNull(await Send(new GetNameByIdQuery(people.Juvenile)));
        await using var db = CreateDb();
        Assert.Equal(2, await db.JuvenileOnlyNameRecords.CountAsync(j => j.NameId == people.Juvenile));
    }

    [Fact]
    public async Task The_start_up_step_works_out_the_names_of_records_saved_before_it_once()
    {
        var people = await ReportAsync();
        // A database from before this part: no rows, and the step not yet run.
        await using (var db = CreateDb())
        {
            await db.JuvenileOnlyNameRecords.ExecuteDeleteAsync();
            await db.Set<CompletedDataStep>().ExecuteDeleteAsync();
        }
        ActAsReader(Reader.Outsider);
        Assert.NotNull(await Send(new GetNameByIdQuery(people.Juvenile)));

        await RecordRestrictionBackfill.RunAsync(Provider, NullLogger.Instance);

        Assert.Null(await Send(new GetNameByIdQuery(people.Juvenile)));
        await using (var db = CreateDb())
        {
            Assert.Equal(2, await db.JuvenileOnlyNameRecords.CountAsync(j => j.NameId == people.Juvenile));
            Assert.True(await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == "1.3/juvenile-only-names"));
            // Once only: a row taken away by hand is not put back by the next start.
            await db.JuvenileOnlyNameRecords.ExecuteDeleteAsync();
        }
        await RecordRestrictionBackfill.RunAsync(Provider, NullLogger.Instance);
        await using (var db = CreateDb())
            Assert.False(await db.JuvenileOnlyNameRecords.AnyAsync());
    }

    [Fact]
    public async Task A_reviewer_who_may_not_see_a_hidden_name_cannot_merge_it_and_one_who_may_can()
    {
        var people = await ReportAsync();

        ActAsReader(Reader.Outsider);
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => WithAsync(Permissions.NameMerge,
            () => Send(new MergeNamesCommand(people.Duplicate, people.Juvenile, [], "The same child entered twice."))));
        Assert.Contains("not found", refused.Message, StringComparison.OrdinalIgnoreCase);
        await using (var db = CreateDb())
            Assert.Null(await db.Names.IgnoreQueryFilters().Where(n => n.Id == people.Juvenile).Select(n => n.MergedIntoNameId).SingleAsync());

        ActAsReader(Reader.Holder);
        await WithAsync(Permissions.NameMerge,
            () => Send(new MergeNamesCommand(people.Duplicate, people.Juvenile, [], "The same child entered twice.")));
        // The survivor took the juvenile's places, so it is only a juvenile subject now, and the retired name follows it.
        ActAsReader(Reader.Outsider);
        Assert.Null(await Send(new GetNameByIdQuery(people.Duplicate)));
        Assert.Null(await Send(new GetNameByIdQuery(people.Juvenile)));
        ActAsReader(Reader.Author);
        Assert.NotNull(await Send(new GetNameByIdQuery(people.Duplicate)));
        Assert.NotNull(await Send(new GetNameByIdQuery(people.Juvenile)));
    }

    /// <summary>An order in force restraining the juvenile and protecting the child victim, entered by records staff who qualify.</summary>
    private async Task<(Guid OrderId, ProtectionOrderDetails Details)> OrderRestrainingTheJuvenileAsync(People people)
    {
        ActAs(Holder, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Records));
        var options = await Send(new GetProtectionOrderOptionsQuery());
        // A day back: the agency (US Central) is still on the previous date for six hours after UTC midnight, and a
        // received date after the agency's today is refused.
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
        var details = new ProtectionOrderDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasProtectionOrderTypes.EmergencyProtection).Id,
            IssuingCourtName = "Magistrate, Precinct 2",
            CourtCaseNumber = "MAG-2026-0100",
            IssuedOn = today.AddDays(-1),
            ReceivedOn = today,
            ReceivedFrom = ProtectionOrderSource.Magistrate,
            Parties =
            [
                new(null, ProtectionOrderPartyRole.Restrained, people.Juvenile),
                new(null, ProtectionOrderPartyRole.Protected, people.ChildVictim),
            ],
            Conditions = [new(options.Conditions.Single(c => c.Value == NcicProtectionOrderConditions.StayAway).Id, ConditionAppliesTo.RestrainedPerson, "500 feet")],
            Places = [],
        };
        var order = await Send(new CreateProtectionOrderCommand(details,
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(75))));
        return (order.Id, details);
    }

    [Fact]
    public async Task A_protection_order_names_its_restrained_juvenile_to_every_reader_of_orders_without_opening_the_name_record()
    {
        var people = await ReportAsync();
        var (orderId, details) = await OrderRestrainingTheJuvenileAsync(people);

        // Family Code 86.001: the officer who may not open the juvenile's name record is told whom the order restrains, as
        // a holder is, so the order does not mark which of its parties' records are hidden; the name record itself is not
        // found for them.
        ActAsReader(Reader.Outsider);
        var seen = (await Send(new GetProtectionOrderByIdQuery(orderId)))!.Parties.Single(p => p.Role == ProtectionOrderPartyRole.Restrained);
        Assert.Equal("YOUNG, " + people.JuvenileFirst, seen.DisplayName);
        Assert.Equal(people.JuvenileNumber, seen.NameRecordNumber);
        Assert.Null(await Send(new GetNameByIdQuery(people.Juvenile)));

        ActAsReader(Reader.Holder);
        var full = (await Send(new GetProtectionOrderByIdQuery(orderId)))!.Parties.Single(p => p.Role == ProtectionOrderPartyRole.Restrained);
        Assert.Equal(people.JuvenileNumber, full.NameRecordNumber);

        // An administrator, who may write orders but not see juvenile records, corrects the court: the parties kept as they
        // are need no sight of their name records.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(RolePermissions.For(RoleNames.Admin));
        var read = (await Send(new GetProtectionOrderByIdQuery(orderId)))!;
        await Send(new UpdateProtectionOrderCommand(orderId, details with
        {
            IssuingCourtName = "County Court at Law No. 2",
            Parties = read.Parties.Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId)).ToList(),
        }, read.Version));
        Assert.Equal("County Court at Law No. 2", (await Send(new GetProtectionOrderByIdQuery(orderId)))!.IssuingCourtName);
    }

    /// <summary>
    /// A Super user, to whom the juvenile's rows say only who read what and when, is not told by an order's number that the order is about them. The
    /// order's own rows are found.
    /// </summary>
    [Fact]
    public async Task An_orders_number_finds_for_a_super_user_no_row_of_the_hidden_name_that_lists_it()
    {
        var people = await ReportAsync();
        // Two, so that a list of the juvenile's orders, filed under the first it found, lists another.
        Guid[] orders = [(await OrderRestrainingTheJuvenileAsync(people)).OrderId, (await OrderRestrainingTheJuvenileAsync(people)).OrderId];
        ActAsReader(Reader.Holder);
        Assert.Equal(2, (await Send(new GetProtectionOrdersForNameQuery(people.Juvenile)))!.Count);
        var first = (await Send(new GetProtectionOrdersPageQuery(NameId: people.Juvenile))).Items[0].Id;
        var orderId = orders.Single(o => o != first);
        long number;
        await using (var db = CreateDb())
            number = await db.ProtectionOrders.Where(o => o.Id == orderId).Select(o => o.RecordNumber).SingleAsync();

        async Task<IReadOnlyList<AuditLogEntryDto>> RowsAsync(AuditLogSearchRequest asked)
        {
            ActAs(Holder, Guid.Empty);
            ActInRole(RoleNames.Super);
            return (await Send(new GetSuperAuditLogsQuery(asked))).Items;
        }
        Assert.Contains(await RowsAsync(new(RecordType: "Name", PageSize: 200)),
            r => r.AggregateId == people.Juvenile && r.EventType == nameof(GetProtectionOrdersForNameQuery) && r.RecordRestricted);
        foreach (var type in new[] { "ProtectionOrder", null })
        {
            var found = await RowsAsync(new(RecordNumber: number, SubjectRecordType: type, PageSize: 200));
            Assert.NotEmpty(found);
            Assert.All(found, r => Assert.Equal(("ProtectionOrder", orderId, false), (r.RecordType, r.AggregateId, r.RecordRestricted)));
        }

        // A deleted order's number is no record's (D30): its rows are still found by type.
        ActAs(UserA, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Admin));
        await Send(new SoftDeleteProtectionOrderCommand(orderId, "Entered twice"));
        Assert.Contains(await RowsAsync(new(RecordType: "ProtectionOrder", PageSize: 200)), r => r.AggregateId == orderId && r.ActionType == "Created");
        Assert.DoesNotContain(await RowsAsync(new(RecordNumber: number, PageSize: 200)), r => r.AggregateId == orderId);
    }

    /// <summary>An active warrant on <paramref name="subject"/>, entered by records staff who qualify for Juvenile.</summary>
    private async Task<Guid> WarrantOnAsync(Guid subject)
    {
        ActAs(Holder, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Records));
        var options = await Send(new GetWarrantOptionsQuery());
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
        var created = await Send(new CreateWarrantCommand(new WarrantDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasWarrantTypes.CapiasProFine).Id,
            WarrantNumber = "MC-" + Suffix(),
            CourtCaseNumber = "C-118-2026",
            IssuingCourtName = "Springfield Municipal Court",
            IssuedOn = today.AddDays(-10),
            ReceivedOn = today.AddDays(-9),
            SubjectNameId = subject,
            SubjectNameAsOnWarrant = "YOUNG, KID",
            Level = WarrantLevel.Misdemeanor,
            Charges = [new(null, "Failure to appear (traffic)", 1, "5015", "C-118-2026")],
            BondKind = WarrantBondKind.Amount,
            BondAmount = 425m,
            BondTypeId = options.BondTypes.Single(b => b.Value == "Cash").Id,
            CautionIds = [],
            Extradition = ExtraditionLimit.InStatePickupOnly,
            ExtraditionLimits = "Within the county only",
        }));
        return created.Id;
    }

    /// <summary>
    /// Roadmap 1.3, decision 6c (owner, 6 December 2026): the warrant checks on a name look past D15. An officer who may not
    /// see the juvenile finds only the duplicate (the same name and date of birth, on no record) and enters the person
    /// there; its warrant section and its marker in a name list still say a warrant is on file, as one restricted item that
    /// names neither the warrant nor the hidden name. A reader who may see the juvenile finds the juvenile itself, so the
    /// duplicate tells them nothing more; and no name that does not match is told anything.
    /// </summary>
    [Theory]
    [InlineData(Reader.Outsider, true)]
    [InlineData(Reader.Author, false)]
    [InlineData(Reader.Holder, false)]
    public async Task A_warrant_on_a_hidden_juvenile_is_on_file_for_their_duplicate_to_a_reader_who_may_not_see_them(Reader reader, bool told)
    {
        var people = await ReportAsync();
        var warrantId = await WarrantOnAsync(people.Juvenile);

        ActAsReader(reader);
        var section = await Send(new GetWarrantsForNameQuery(people.Duplicate));
        var markers = await Send(new GetActiveWarrantsForNamesQuery([people.Duplicate, people.Witness, people.ChildVictim]));
        Assert.Empty((await Send(new GetWarrantsForNameQuery(people.Witness)))!);

        Assert.NotNull(section);
        if (told)
        {
            var item = Assert.Single(section);
            Assert.True(item.Restricted);
            Assert.True(item.IsActive);
            Assert.False(item.IsSealed);
            Assert.Equal((null, null, null, null, null), (item.Id, item.RecordNumber, item.WarrantNumber, item.IssuingCourtName, item.TypeLabel));
            Assert.Empty(item.Offenses);
            Assert.Empty(item.Cautions);
            var marker = Assert.Single(markers);
            Assert.Equal((people.Duplicate, 0, true), (marker.NameId, marker.ActiveCount, marker.Restricted));

            // The access row names the warrant behind the item, which never reached the reader.
            await using var db = CreateDb();
            var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.UserId == Outsider && a.RequestName == nameof(GetWarrantsForNameQuery))
                .Select(a => a.Id).ToListAsync();
            Assert.True(await db.Set<AuditEntrySubjectReadModel>().IgnoreQueryFilters()
                .AnyAsync(e => rows.Contains(e.AuditEntryId) && e.RecordType == AuditSubjects.Warrant && e.RecordId == warrantId));
        }
        else
        {
            Assert.Empty(section);
            Assert.Empty(markers);
        }

        // The juvenile's own section stays not found to the officer, and shows the warrant itself to those who see them.
        var own = await Send(new GetWarrantsForNameQuery(people.Juvenile));
        if (told)
            Assert.Null(own);
        else
            Assert.Equal(warrantId, Assert.Single(own!).Id);
    }

    /// <summary>
    /// Roadmap 1.3, decision 6c: the order check on a name looks past D15 too. The order in force restraining the hidden
    /// juvenile is one restricted item on their duplicate's section for an officer who may not see them: no number, side,
    /// type, status, party or link. The child victim, whom the order protects and who is visible, has the order itself, and
    /// no restricted item beside it; a reader who may see the juvenile is told nothing on the duplicate.
    /// </summary>
    [Theory]
    [InlineData(Reader.Outsider, true)]
    [InlineData(Reader.Holder, false)]
    public async Task An_order_in_force_on_a_hidden_juvenile_is_on_file_for_their_duplicate_to_a_reader_who_may_not_see_them(Reader reader, bool told)
    {
        var people = await ReportAsync();
        var (orderId, _) = await OrderRestrainingTheJuvenileAsync(people);

        ActAsReader(reader);
        var section = await Send(new GetProtectionOrdersForNameQuery(people.Duplicate));
        Assert.NotNull(section);
        if (told)
        {
            var item = Assert.Single(section);
            Assert.True(item.Restricted);
            Assert.True(item.InForce);
            Assert.Equal(ProtectionOrderPresenter.RestrictedSentence, item.StatusSentence);
            Assert.Equal((null, null, null, null, null, null), (item.Id, item.RecordNumber, item.Role, item.Status, item.TypeLabel, item.ServiceState));
            Assert.Empty(item.OtherParties);
            Assert.Empty(item.Conditions);
            Assert.Null(item.ExpiresOn);

            // The access row names the order behind the item, which never reached the reader.
            await using var db = CreateDb();
            var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.UserId == Outsider && a.RequestName == nameof(GetProtectionOrdersForNameQuery))
                .Select(a => a.Id).ToListAsync();
            Assert.True(await db.Set<AuditEntrySubjectReadModel>().IgnoreQueryFilters()
                .AnyAsync(e => rows.Contains(e.AuditEntryId) && e.RecordType == AuditSubjects.ProtectionOrder && e.RecordId == orderId));
        }
        else
            Assert.Empty(section);

        var victim = Assert.Single((await Send(new GetProtectionOrdersForNameQuery(people.ChildVictim)))!);
        Assert.Equal((orderId, false), (victim.Id!.Value, victim.Restricted));
        Assert.Empty((await Send(new GetProtectionOrdersForNameQuery(people.Witness)))!);
    }

    [Fact]
    public async Task An_order_no_longer_in_force_on_a_hidden_juvenile_is_not_on_file_for_their_duplicate()
    {
        var people = await ReportAsync();
        var (orderId, _) = await OrderRestrainingTheJuvenileAsync(people);
        await using (var db = CreateDb())
        {
            // Expired a week ago, past any window the law can move it by for this type.
            var order = await db.ProtectionOrders.IgnoreQueryFilters().SingleAsync(o => o.Id == orderId);
            db.Entry(order).Property(o => o.ExpiresOn).CurrentValue = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-7));
            db.Entry(order).Property(o => o.EffectiveOn).CurrentValue = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30));
            await db.SaveChangesAsync();
        }

        ActAsReader(Reader.Outsider);
        Assert.Empty((await Send(new GetProtectionOrdersForNameQuery(people.Duplicate)))!);
    }

    [Fact]
    public async Task A_property_owner_place_on_an_unrestricted_report_keeps_the_name_visible()
    {
        var people = await ReportAsync();

        // The author, who sees the juvenile, records them as the owner of an item on an unrestricted report.
        ActAsReader(Reader.Author);
        var other = await CreateIncidentAsync();
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, Make = "Apple",
            SerialNumberState = PropertySerialStates.Known, SerialNumber = "C02" + Suffix(),
        }))).Id;
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, other, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null, new ReportPropertyFactsInput { OwnerNameId = people.Juvenile }));

        ActAsReader(Reader.Outsider);
        Assert.NotNull(await Send(new GetNameByIdQuery(people.Juvenile)));
        Assert.Single((await Send(new GetPropertyItemsPageQuery(OwnerNameId: people.Juvenile))).Items);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_vehicles_driver_or_owner_place_on_an_unrestricted_report_keeps_the_name_visible(bool driver)
    {
        var people = await ReportAsync();

        // The author, who sees the juvenile, records them as a vehicle's driver or registered owner on an unrestricted report.
        ActAsReader(Reader.Author);
        var other = await CreateIncidentAsync();
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Unknown, ModelYear = 2003, MakeCode = "HOND", Model = "Accord", StyleCode = "4D",
            PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
        }, null))).Id;
        var facts = driver ? new ReportVehicleFactsInput { DriverNameId = people.Juvenile } : new ReportVehicleFactsInput { OwnerNameId = people.Juvenile };
        await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, other, vehicle,
            await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null, facts));

        ActAsReader(Reader.Outsider);
        Assert.NotNull(await Send(new GetNameByIdQuery(people.Juvenile)));
    }

    [Fact]
    public async Task A_search_of_property_by_a_hidden_owner_finds_nothing_from_their_restricted_report()
    {
        var people = await ReportAsync();
        ActAsReader(Reader.Author);
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, Make = "Apple",
            SerialNumberState = PropertySerialStates.Known, SerialNumber = "C02" + Suffix(),
        }))).Id;
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, people.IncidentId, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null, new ReportPropertyFactsInput { OwnerNameId = people.Juvenile }));
        Assert.Single((await Send(new GetPropertyItemsPageQuery(OwnerNameId: people.Juvenile))).Items);

        ActAsReader(Reader.Outsider);
        Assert.Empty((await Send(new GetPropertyItemsPageQuery(OwnerNameId: people.Juvenile))).Items);
    }

    // ---- Court orders: a clerk who may not see the juvenile still cannot leave their records out (3.3, D8) ----

    private static readonly IReadOnlySet<string> Clerk = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> ClerkWithoutJuvenile =
        new HashSet<string>(Permissions.Agency.Where(p => p != Permissions.RestrictedJuvenile));

    /// <summary>A fourteen-year-old suspect on UserA's report, on no arrest: only their name leads to the report.</summary>
    private async Task<(Guid Incident, Guid Juvenile, string Last, string First, DateTime Born)> JuvenileSuspectAsync()
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var incident = await CreateIncidentAsync();
        var (last, first, born) = ("QUILL" + Suffix(), "MARLOWE", YearsAgo(14));
        var juvenile = await CreateNameAsync(last, first, born);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        return (incident, juvenile, last, first, born);
    }

    private Task<LoggedCourtOrder> LogOrderAsync(string subject, DateTime born) =>
        Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, "County Court at Law No. 9", "CR-2025-00417-EXP", "Example", null, null,
            subject, DateOnly.FromDateTime(born), null,
            ReceivedOn: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-4)), ReceivedFrom: CourtOrders.FromCourt,
            ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property", new DateOnly(2025, 3, 9), null, null, null, null)]));

    [Fact]
    public async Task A_court_orders_candidates_count_a_hidden_juveniles_report_for_a_clerk_who_may_not_open_it()
    {
        var (incident, _, last, first, born) = await JuvenileSuspectAsync();

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Clerk);
        var holder = (await Send(new GetCourtOrderCandidatesQuery((await LogOrderAsync($"{first} {last}", born)).Id)))!;
        Assert.Contains(holder.Candidates, c => c.RecordId == incident);

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(ClerkWithoutJuvenile);
        var clerk = (await Send(new GetCourtOrderCandidatesQuery((await LogOrderAsync($"{first} {last}", born)).Id)))!;
        Assert.DoesNotContain(clerk.Candidates, c => c.RecordId == incident);
        Assert.True(clerk.HiddenCount >= 1, $"The juvenile's report was left out, not counted: {clerk.HiddenCount} hidden");
    }

    [Fact]
    public async Task A_clerk_who_may_not_see_a_hidden_name_cannot_take_its_line_off_a_court_order()
    {
        var (_, juvenile, last, first, born) = await JuvenileSuspectAsync();
        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        var order = await LogOrderAsync($"{first} {last}", born);
        await Send(new AddCourtOrderScopeLineCommand(order.Id, null, CourtOrders.NameRecord, juvenile, CourtOrders.Remove));
        var lineId = (await Send(new GetCourtOrderQuery(order.Id)))!.ScopeLines.Single(l => l.RecordType == CourtOrders.NameRecord).Id;

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(ClerkWithoutJuvenile);
        Assert.False((await Send(new GetCourtOrderQuery(order.Id)))!.ScopeLines.Single(l => l.Id == lineId).Readable);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new RemoveCourtOrderScopeLineCommand(order.Id, null, lineId)));

        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        Assert.Contains((await Send(new GetCourtOrderQuery(order.Id)))!.ScopeLines, l => l.Id == lineId);
    }

    [Fact]
    public async Task A_hidden_name_cannot_be_linked_to_a_record_by_a_reader_who_may_not_see_it()
    {
        var people = await ReportAsync();

        ActAsReader(Reader.Outsider);
        var incident = await CreateIncidentAsync();
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident,
            people.Juvenile, witness)));
        await using var db = CreateDb();
        Assert.False(await db.NameInvolvements.IgnoreQueryFilters().AnyAsync(i => i.OwnerId == incident && i.NameId == people.Juvenile));
    }
}

using System.Text.Json;
using Infrastructure.IntegrationTests.Attachments;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.FinalizeArrest;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.ClearAttachmentOfProtectedNames;
using Modules.Records.Application.Attachments.Commands.DownloadAttachment;
using Modules.Records.Application.Attachments.Commands.UnclearAttachmentOfProtectedNames;
using Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Locations.Commands;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Queries.FindLocationMatches;
using Modules.Records.Application.Locations.Queries.GetLocationByRecordNumber;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Locations.Queries.SearchLocations;
using Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Mugshots.Queries.GetMugshotsByOwner;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.ResolveNameProposedUpdate;
using Modules.Records.Application.Names.Duplicates.Commands.DismissNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Names.Queries.GetNameProposedUpdates;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Search;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Warrants;
using Shared.Infrastructure.Attachments;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// The audit log's rows about name records where a victim's pseudonym is in force (roadmap 1.27; the owner's ruling of 22
/// December 2026): the name, its files and photos, its merges, possible duplicates and proposed updates. A reader without
/// <c>records.pseudonym</c> agency-wide sees who did what to which record and not what the row says, for every name alike, so
/// neither the rows nor what a filter finds says which name is protected. The rows themselves are stored as they were.
/// </summary>
public sealed partial class ProtectedNameAuditLogTests : MasterIndexHarness, IAsyncLifetime
{
    private static readonly DateTime Adult = new(1980, 6, 1);
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];
    private const string Surname = "Pseudovictim";

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    private readonly TestUploads _uploads = new();

    public ProtectedNameAuditLogTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
        services.AddSingleton<IAuditIdentifierTokenLookup, OneToken>();
        services.AddScoped<ILifecyclePolicy<Arrest>>(_ => new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
    }

    /// <summary>Every identifier looked up has this token: a test writes it into the rows a lookup should or should not find.</summary>
    private sealed class OneToken : IAuditIdentifierTokenLookup
    {
        public const string Token = "tok:every-identifier";

        public Task<IReadOnlyList<string>> TokensForAsync(AuditIdentifier identifier, string value, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([Token]);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    // ---- What is written ----

    private async Task<Guid> VictimOnAsync(Guid incidentId, Guid nameId) =>
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));

    private Task<Guid> PseudonymAsync(Guid involvementId, string pseudonym = "A.B.") =>
        Send(new RecordVictimPseudonymCommand(involvementId, pseudonym, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

    /// <summary>Alma Pseudovictim, the victim of a report of UserA's with a pseudonym in force.</summary>
    private async Task<(Guid NameId, Guid IncidentId, Guid PseudonymId)> VictimAsync()
    {
        var victim = await CreateNameAsync(Surname, "Alma", Adult);
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-PNA"));
        return (victim, incidentId, await PseudonymAsync(await VictimOnAsync(incidentId, victim)));
    }

    /// <summary>The person's home, a place named for them.</summary>
    private async Task HomeOfAsync(Guid nameId, string surname, string street)
    {
        var number = await Send(new CreateLocationCommand(street, "Plano", "9", Kind: LocationKinds.Address, PlaceNames: [$"{surname} residence"]));
        await using var db = CreateDb();
        var home = await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync();
        await db.Names.Where(n => n.Id == nameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, home));
    }

    private async Task<long> NumberAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.IgnoreQueryFilters().Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
    }

    /// <summary>Names enough that no name after them has an incident's number: a number alone finds the records of every type that hold it.</summary>
    private async Task PastTheIncidentNumbersAsync()
    {
        for (var i = 0; i < 6; i++)
            await CreateNameAsync($"Filler{(char)('a' + i)}", "Fay", Adult.AddYears(-i - 1));
    }

    private async Task<Guid> FileOnAsync(Guid nameId, string title)
    {
        var upload = await _uploads.BufferAsync(TestUploads.Jpeg());
        return (await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Name, nameId, upload, "ScenePhotograph", title))).Id;
    }

    private async Task<long> FileVersionAsync(Guid attachmentId)
    {
        await using var db = CreateDb();
        return await db.Attachments.IgnoreQueryFilters().Where(a => a.Id == attachmentId).Select(a => a.Version).SingleAsync();
    }

    // ---- How it is read ----

    private static AuditLogSearchRequest Search(string? text = null, long? number = null, string? type = null, Guid? correlation = null) =>
        new(SearchText: text, RecordNumber: number, SubjectRecordType: type, CorrelationId: correlation,
            FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200);

    private async Task<Dictionary<Guid, AuditLogEntryDto>> RowsAsync(AuditLogSearchRequest? search = null)
    {
        var result = await Send(new GetJurisdictionAuditLogsQuery(search ?? Search()));
        Assert.Equal(result.Items.Count, result.TotalCount); // one page holds the test's rows, so a count says no more than the page
        return result.Items.ToDictionary(r => r.Id);
    }

    /// <summary>Everything as a holder reads it.</summary>
    private async Task<Dictionary<Guid, AuditLogEntryDto>> InFullAsync()
    {
        ActAs(UserA, AgencyA);
        ActWith(Holder);
        return await RowsAsync();
    }

    /// <summary>Command: reads the audit log and does not hold <c>records.pseudonym</c>. Another person than the one who did it all.</summary>
    private void AsCommand()
    {
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
    }

    private static bool Names(AuditLogEntryDto row, params Guid[] ids) =>
        ids.Any(id => row.AggregateId == id || row.Payload.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The requests whose row is filed under the first record they found.</summary>
    private static readonly string[] Finds =
    [
        nameof(GetNamesPageQuery), nameof(SearchNamesQuery), nameof(SearchAllQuery), nameof(ExportNameListCommand),
        nameof(GetNameDuplicateCandidatesQuery), nameof(SearchFieldContactsQuery), nameof(CreateNameCommand),
        nameof(GetLocationsPageQuery), nameof(SearchLocationsQuery), nameof(ExportLocationListCommand),
    ];

    /// <summary>The same of the location index's duplicate check, which nobody does with a name.</summary>
    private static readonly string[] PlaceChecks = [nameof(FindLocationMatchesQuery), nameof(CreateLocationCommand)];

    /// <summary>The row as a holder reads it, but for what it says and the request it was written in.</summary>
    private static void AssertDetailsWithheld(AuditLogEntryDto full, AuditLogEntryDto shown)
    {
        Assert.False(full.NameDetailsWithheld);
        // A search, a list or a refused creation is filed under the first name it found: a holder's finds are not everybody's.
        if (Finds.Contains(full.EventType) || PlaceChecks.Contains(full.EventType))
            full = full with { RecordNumber = null, NavigationUrl = null, AggregateId = Guid.Empty };
        Assert.Equal(full with { Message = AuditLogNameRows.WithheldMessage, Payload = string.Empty, CorrelationId = null, NameDetailsWithheld = true }, shown);
    }

    /// <summary>No text and no request finds any of <paramref name="rows"/> (read in full).</summary>
    private async Task AssertNotFoundByWhatTheySayAsync(IReadOnlyCollection<AuditLogEntryDto> rows)
    {
        var hidden = rows.Select(r => r.Id).ToHashSet();
        Assert.NotEmpty(hidden);
        foreach (var correlation in rows.Select(r => r.CorrelationId).OfType<Guid>().Distinct())
            Assert.DoesNotContain((await RowsAsync(Search(correlation: correlation))).Keys, hidden.Contains);
        foreach (var text in rows.Select(r => r.Message).Append(Surname).Append(AuditLogNameRows.WithheldMessage).Distinct())
            Assert.DoesNotContain((await RowsAsync(Search(text))).Keys, hidden.Contains);
    }

    /// <summary>
    /// What a records clerk does with a name, the same for each: read, printed, searched for, given a file (renamed, downloaded)
    /// and a photo, compared, merged with a second record of the person that has a file too, taken off the duplicate queue from a
    /// third, locked. The ids it involves.
    /// </summary>
    private async Task<Guid[]> WorkOnAsync(Guid nameId, string surname, string first)
    {
        var number = await NumberAsync(nameId);
        var merged = await CreateNameAsync(surname, first + "h", Adult);
        var similar = await CreateNameAsync(surname, first, Adult);
        var own = await FileOnAsync(nameId, "Driver license");
        await Send(new UpdateAttachmentDetailsCommand(own, "ScenePhotograph", "Driver license, front", null, null, await FileVersionAsync(own)));
        await Send(new DownloadAttachmentCommand(own));
        var file = await FileOnAsync(merged, "Injury photo");
        var photo = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Name, nameId, "front.png", "image/png", Png, MakePrimary: true));
        await Send(new GetMugshotsByOwnerQuery(MugshotOwnerTypes.Name, nameId));
        await Send(new GetNameByIdQuery(nameId));
        await Send(new GetNameByRecordNumberQuery(number));
        await Send(new PrintNameReportCommand(RecordNumber: number));
        await Send(new GetNamesPageQuery(new NameSearchCriteria(NameContains: $"{first} {surname}")));
        await Send(new GetNameMergePreviewQuery(await NumberAsync(merged), number));
        await Send(new ScanNameDuplicatesCommand(FullScan: true));
        var pair = (await Send(new GetNameDuplicateCandidatesQuery())).Items.First(p =>
            new HashSet<Guid> { p.First.NameId, p.Second.NameId }.SetEquals([nameId, similar])).Id;
        await Send(new DismissNameDuplicateCommand(pair));
        var merge = await Send(new MergeNamesCommand(nameId, merged, [], "Same person: fingerprints match"));
        await Send(new DownloadAttachmentCommand(file)); // from the record it moved to
        await Send(new AcquireNameLockCommand(nameId));
        await Send(new ReleaseNameLockCommand(nameId));
        return [nameId, merged, similar, own, file, photo, pair, merge.MergeId];
    }

    /// <summary>All a reader has of each row but whose it is, when, and its own ids.</summary>
    private static List<string> Shapes(IEnumerable<AuditLogEntryDto> rows) => [.. rows.Select(r => JsonSerializer.Serialize(new
    {
        r.RecordType, r.Category, r.ActionType, r.EventType, r.Message, r.Payload, r.Outcome, r.AccessOutcome, r.CorrelationId, r.Severity,
        r.Source, r.AggregateVersion, Numbered = r.RecordNumber is not null, Linked = r.NavigationUrl is not null, HasId = r.AggregateId != Guid.Empty,
        r.RecordDeleted, r.RecordRestricted, r.VictimPseudonymWithheld, r.NameDetailsWithheld,
    })).Order()];

    // ---- The rule ----

    [Fact]
    public async Task Every_row_about_a_name_and_what_is_part_of_it_says_who_did_what_to_it_and_not_what_it_says()
    {
        var (victim, incident, _) = await VictimAsync();
        var parts = await WorkOnAsync(victim, Surname, "Alma");

        var full = await InFullAsync();
        var about = full.Values.Where(r => r.EventType != "InvolvementLinked" && r.AggregateId != incident && Names(r, parts)).ToList();
        // What the rows are: each kind of part, by its own row.
        Assert.Contains(about, r => r.RecordType == "Name" && r.ActionType == "Created" && r.Payload.Contains(Surname));
        Assert.Contains(about, r => r.EventType.Contains("Attachment") && r.ActionType == "Moved");
        Assert.Contains(about, r => r.EventType == nameof(DownloadAttachmentCommand));
        Assert.Contains(about, r => r.EventType.Contains("MugshotLinked"));
        Assert.Contains(about, r => r.RecordType == "Mugshot");
        Assert.Contains(about, r => r.EventType.Contains("NameDuplicate"));
        Assert.Contains(about, r => r.EventType.Contains("NameMerged"));
        Assert.Contains(about, r => r.EventType == nameof(GetNameByIdQuery));
        Assert.Contains(about, r => r.EventType == nameof(GetNamesPageQuery));
        // And those that name it by its number alone, or as a print does.
        about = [.. about.UnionBy(full.Values.Where(r => r.EventType is nameof(GetNameByRecordNumberQuery) or nameof(GetNameMergePreviewQuery)
            or nameof(PrintNameReportCommand)), r => r.Id)];
        Assert.Equal(3, about.Select(r => r.EventType).Intersect([nameof(GetNameByRecordNumberQuery), nameof(GetNameMergePreviewQuery), nameof(PrintNameReportCommand)]).Count());

        // A holder's change to the victim's own file showed them the true name, so it has a second row, which no other name's has.
        var onlyHers = about.Where(r => r.Category == AuditCategories.Command && r.Outcome == AuditOutcomes.Succeeded).ToList();
        Assert.Equal([nameof(AddAttachmentCommand), nameof(UpdateAttachmentDetailsCommand)], onlyHers.Select(r => r.EventType).Order());

        AsCommand();
        var shown = await RowsAsync();
        Assert.DoesNotContain(onlyHers, r => shown.ContainsKey(r.Id));
        var theirRequests = onlyHers.Select(r => r.CorrelationId).ToHashSet();
        about = [.. about.Except(onlyHers).Select(r => theirRequests.Contains(r.CorrelationId) ? r with { AccessOutcome = null } : r)];
        Assert.All(about, r => AssertDetailsWithheld(r, shown[r.Id]));
        Assert.DoesNotContain(Surname, JsonSerializer.Serialize(shown.Values), StringComparison.OrdinalIgnoreCase);
        await AssertNotFoundByWhatTheySayAsync(about);
        // A file's row does not say which name it is on: the name's page leaves the victim's files out, so the two would tell.
        Assert.All(about.Where(r => r.RecordType == "Attachment").Select(r => shown[r.Id]), r => Assert.Null(r.RecordNumber));
        Assert.DoesNotContain((await RowsAsync(Search(number: await NumberAsync(victim)))).Values, r => r.RecordType == "Attachment");
        // The report's request that entered the person is found by its other rows, not by the name's.
        Assert.All(shown.Values.Where(r => r.NameDetailsWithheld), r => Assert.Null(r.CorrelationId));
    }

    [Fact]
    public async Task Nothing_the_log_shows_or_finds_says_which_name_is_protected()
    {
        // Two people, the same work on each; one is a victim with a pseudonym in force.
        await PastTheIncidentNumbersAsync();
        var (victim, _, _) = await VictimAsync();
        var bystander = await CreateNameAsync("Bystanderson", "Lee", Adult);
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(number: NextIncidentNumber("26-PNW")), bystander, witness));
        var victims = await WorkOnAsync(victim, Surname, "Alma");
        // What nobody asks of a file no pseudonym withholds: that it be cleared (refused for the victim's own), or no longer be.
        var version = await FileVersionAsync(victims[3]);
        await Assert.ThrowsAsync<DomainException>(() => Send(new ClearAttachmentOfProtectedNamesCommand(victims[3], DateTime.UtcNow, version)));
        await Assert.ThrowsAsync<DomainException>(() => Send(new UnclearAttachmentOfProtectedNamesCommand(victims[3], "Cleared by mistake")));
        var bystanders = await WorkOnAsync(bystander, "Bystanderson", "Lee");
        var afterward = await CreateNameAsync("Afterward", "Ann", Adult);
        await HomeOfAsync(victim, Surname, "Harborview Ln");
        await HomeOfAsync(bystander, "Bystanderson", "Lakeside Dr");
        // One search that returned both, whichever it lists first; and those of a user who may not see the victim, whose searches
        // return the bystander alone, whose attempts at the victim's file are refused, and who is stopped at a likely duplicate.
        await Send(new GetNamesPageQuery(new NameSearchCriteria(DateOfBirthFrom: Adult, DateOfBirthTo: Adult)));
        ActWith(NonHolder);
        await Send(new GetNamesPageQuery(new NameSearchCriteria()));
        await Send(new ExportNameListCommand(new GetNamesPageQuery(new NameSearchCriteria())));
        foreach (var surname in new[] { Surname, "Bystanderson" })
        {
            await Send(new SearchNamesQuery(NameContains: surname));
            await Send(new SearchAllQuery(surname));
            await Send(new SearchFieldContactsQuery(Name: surname));
            await Send(new GetLocationsPageQuery(PlaceName: surname));
            await Send(new SearchLocationsQuery(CommonPlaceName: surname));
            await Send(new ExportLocationListCommand(new GetLocationsPageQuery(PlaceName: surname)));
        }
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new GetAttachmentQuery(victims[3])));
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new DownloadAttachmentCommand(victims[3])));
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new UpdateAttachmentDetailsCommand(victims[3], "ScenePhotograph", "Mine", null, null, version)));
        // And who is refused every merge, comparison and undoing of one, of whichever name (PseudonymMergeTests).
        foreach (var worked in new[] { victims, bystanders })
        {
            await Assert.ThrowsAsync<DomainException>(() => Send(new MergeNamesCommand(worked[0], afterward, [], "Same person")));
            await Assert.ThrowsAsync<DomainException>(() => Send(new UnmergeNameCommand(worked[7], "Two people after all")));
            var (number, others) = (await NumberAsync(worked[0]), await NumberAsync(afterward));
            await Assert.ThrowsAsync<DomainException>(() => Send(new GetNameMergePreviewQuery(number, others)));
        }

        AsCommand();
        var shown = await RowsAsync();
        async Task<List<string>> AboutAsync(Guid[] ids)
        {
            var found = new List<AuditLogEntryDto>(shown.Values.Where(r => ids.Contains(r.AggregateId)));
            foreach (var name in ids.Take(3))
            {
                var number = await NumberAsync(name);
                found.AddRange((await RowsAsync(Search(number: number))).Values);
                found.AddRange((await RowsAsync(Search(number: number, type: "Name"))).Values);
            }
            return Shapes(found);
        }
        var ofVictim = await AboutAsync(victims);
        Assert.True(ofVictim.Count > 40, $"{ofVictim.Count} rows");
        Assert.Equal(await AboutAsync(bystanders), ofVictim);

        // No search shows the name it found first: the newest name's number missing from one would say whose it is.
        Assert.All(shown.Values.Where(r => Finds.Contains(r.EventType)), r => Assert.Equal((null, null, Guid.Empty), (r.RecordNumber, r.NavigationUrl, r.AggregateId)));
        Assert.Equal(Finds.Order(), shown.Values.Select(r => r.EventType).Intersect(Finds).Order());
        // A file refused as a protected victim's is not listed, and so not counted.
        Assert.Equal(0, (await Send(new GetJurisdictionAuditLogsQuery(Search() with { RecordType = "Attachment", Outcome = AuditOutcomes.Denied }))).TotalCount);
        // Nor do the counts, or the lists the filters offer.
        Assert.DoesNotContain(shown.Values, r => r.EventType.Contains("OfProtectedNames"));
        Assert.Equal(0, (await Send(new GetJurisdictionAuditLogsQuery(Search() with
        {
            Category = AuditCategories.Command, Outcome = AuditOutcomes.Succeeded, RecordType = "Name",
        }))).TotalCount);

        // No number is missing among the names the log says were created.
        var created = shown.Values.Where(r => r.RecordType == "Name" && r.ActionType == "Created").Select(r => r.RecordNumber!.Value).Order().ToList();
        Assert.Contains(await NumberAsync(victim), created);
        Assert.Equal(Enumerable.Range(0, created.Count).Select(i => created[0] + i), created);
    }

    [Fact]
    public async Task A_name_search_says_nothing_of_what_was_typed_whatever_it_found()
    {
        // A non-holder's search for the victim leaves them out, so it finds nothing where a search for anyone else finds them.
        await VictimAsync();
        await CreateNameAsync("Bystanderson", "Lee", Adult);
        ActAs(UserA, AgencyA);
        ActWith(NonHolder);
        foreach (var name in new[] { "Alma Pseudovictim", "Lee Bystanderson", "Nobody Atall" })
        {
            await Send(new GetNamesPageQuery(new NameSearchCriteria(NameContains: name)));
            await Send(new SearchNamesQuery(NameContains: name));
            await Send(new SearchAllQuery(name));
            await Send(new SearchFieldContactsQuery(Name: name));
            await Send(new ExportNameListCommand(new GetNamesPageQuery(new NameSearchCriteria(NameContains: name))));
        }

        string[] lookups = [nameof(GetNamesPageQuery), nameof(SearchNamesQuery), nameof(SearchAllQuery), nameof(SearchFieldContactsQuery), nameof(ExportNameListCommand)];
        var searches = (await InFullAsync()).Values
            .Where(r => lookups.Contains(r.EventType) || r.Payload.Contains("\"OutputType\":\"NameList\"")).ToList();
        Assert.Equal(18, searches.Count); // each export has its output's row as well
        Assert.Contains(searches, r => r.RecordType == string.Empty && r.Payload.Contains("Alma Pseudovictim"));
        Assert.Contains(searches, r => r.RecordType == "Export" && r.Message.Contains("Alma Pseudovictim"));

        AsCommand();
        var shown = await RowsAsync();
        Assert.All(searches, r => AssertDetailsWithheld(r, shown[r.Id]));
        await AssertNotFoundByWhatTheySayAsync(searches);
    }

    [Fact]
    public async Task A_location_search_says_nothing_of_what_was_typed_whatever_it_found()
    {
        // The victim's home is named for her, so what a holder typed to find it is not kept in words, and a non-holder's search
        // for it finds nothing. Either, beside the rows of a search for anyone else's place, would say who is protected.
        await HomeOfAsync((await VictimAsync()).NameId, Surname, "Harborview Ln");
        await HomeOfAsync(await CreateNameAsync("Bystanderson", "Lee", Adult), "Bystanderson", "Lakeside Dr");
        ActAs(UserA, AgencyA);
        foreach (var permissions in new[] { Holder, NonHolder })
        {
            ActWith(permissions);
            foreach (var place in new[] { Surname, "Bystanderson" })
            {
                // Sorted another way the second time: the same list again within minutes is not recorded again.
                await Send(new GetLocationsPageQuery(PlaceName: place, SortDescending: permissions == Holder));
                await Send(new SearchLocationsQuery(AddressContains: place));
                await Send(new ExportLocationListCommand(new GetLocationsPageQuery(CommonPlaceName: place)));
            }
        }

        string[] lookups = [nameof(GetLocationsPageQuery), nameof(SearchLocationsQuery), nameof(ExportLocationListCommand)];
        var searches = (await InFullAsync()).Values
            .Where(r => lookups.Contains(r.EventType) || r.Payload.Contains("\"OutputType\":\"LocationList\"")).ToList();
        Assert.Equal(16, searches.Count); // each export has its output's row as well
        // As stored, they do differ: what the holder typed for the victim's is not in them.
        Assert.Equal((3, 6), (searches.Count(r => Says(r, Surname)), searches.Count(r => Says(r, "Bystanderson"))));

        AsCommand();
        var shown = await RowsAsync();
        Assert.All(searches, r => AssertDetailsWithheld(r, shown[r.Id]));
        await AssertNotFoundByWhatTheySayAsync(searches);

        static bool Says(AuditLogEntryDto row, string text) => (row.Message + row.Payload).Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_duplicate_check_of_a_place_says_nothing_of_what_it_found()
    {
        // The search for matches, and the create or save refused for them, are lookups of the index by a place's name too.
        var (homes, saves) = (new List<long>(), new List<long>());
        foreach (var (nameId, surname) in new[] { ((await VictimAsync()).NameId, Surname), (await CreateNameAsync("Bystanderson", "Lee", Adult), "Bystanderson") })
        {
            var place = new CreateLocationCommand("", "Plano", Kind: LocationKinds.NamedPlace, PlaceNames: [$"{surname} residence"]);
            var number = await Send(place);
            await using (var db = CreateDb())
            {
                var home = await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync();
                await db.Names.Where(n => n.Id == nameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, home));
            }
            await Send(new FindLocationMatchesQuery(LocationKinds.NamedPlace, City: "Plano", PlaceNames: place.PlaceNames));
            await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(place with { CheckMatches = true }));
            // One of the same name in another city, that is to move to this one.
            var elsewhere = await Send(place with { City = "Allen" });
            Guid id, version;
            await using (var db = CreateDb())
                (id, version) = await db.Locations.Where(l => l.RecordNumber == elsewhere).Select(l => new ValueTuple<Guid, Guid>(l.Id, l.ContentVersion)).SingleAsync();
            await Send(new AcquireLocationLockCommand(id));
            await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(new SaveLocationCommand(
                id, LocationKinds.NamedPlace, City: "Plano", PlaceNames: place.PlaceNames, ExpectedVersion: version, CheckMatches: true)));
            homes.Add(number);
            saves.Add(elsewhere);
        }

        var checks = (await InFullAsync()).Values.Where(r => r.EventType == nameof(FindLocationMatchesQuery)
            || (r.EventType is nameof(CreateLocationCommand) or nameof(SaveLocationCommand) && r.Outcome != AuditOutcomes.Succeeded)).ToList();
        Assert.Equal(6, checks.Count);
        async Task<int> RefusedSavesAsync(long number, string? type) =>
            (await RowsAsync(Search(number: number, type: type))).Values.Count(r => r.EventType == nameof(SaveLocationCommand));
        foreach (var number in homes.Concat(saves))
            Assert.Equal(1, await RefusedSavesAsync(number, "Location"));

        AsCommand();
        var shown = await RowsAsync();
        Assert.All(checks, r => AssertDetailsWithheld(r, shown[r.Id]));
        await AssertNotFoundByWhatTheySayAsync(checks);
        // The number of the place that was saved finds its refusal, and the number of the home that it matched does not.
        foreach (var type in new[] { null, "Location" })
        {
            foreach (var number in saves)
                Assert.Equal(1, await RefusedSavesAsync(number, type));
            foreach (var number in homes)
                Assert.Equal(0, await RefusedSavesAsync(number, type));
        }
    }

    [Fact]
    public async Task The_view_of_a_place_reads_the_same_whether_or_not_it_named_a_protected_person()
    {
        // The view of a place is withheld from nobody, so it may not say that the place holds a name its reader may not know.
        await HomeOfAsync((await VictimAsync()).NameId, Surname, "Harborview Ln");
        await HomeOfAsync(await CreateNameAsync("Bystanderson", "Lee", Adult), "Bystanderson", "Lakeside Dr");
        ActAs(UserA, AgencyA);
        ActWith(Holder);
        long[] numbers;
        await using (var db = CreateDb())
            numbers = await db.Locations.Where(l => l.StreetAddress == "Harborview Ln" || l.StreetAddress == "Lakeside Dr").Select(l => l.RecordNumber).ToArrayAsync();
        foreach (var number in numbers)
            await Send(new GetLocationByRecordNumberQuery(number));

        AsCommand();
        var views = (await RowsAsync()).Values.Where(r => r.EventType == nameof(GetLocationByRecordNumberQuery)).Select(r => r.Message).ToList();
        Assert.Equal(numbers.Select(n => $"Viewed location {n} (GetLocationByRecordNumber).").Order(), views.Order());
        Assert.DoesNotContain((await RowsAsync(Search(text: "1 more"))).Values, r => r.EventType == nameof(GetLocationByRecordNumberQuery));
    }

    [Fact]
    public async Task No_identifier_finds_a_search_of_names_and_a_plate_still_finds_a_search_of_vehicles()
    {
        // The search box reads any short word as a plate as well, so a surname's token is among its plate tokens.
        await VictimAsync();
        AuditLogReadModel Searched(string request, string? found) => AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Of(AuditKind.Search), ActionType = "Search", EventType = request, RequestName = request,
            Outcome = AuditOutcomes.Succeeded, Severity = "Information", OccurredOnUtc = DateTime.UtcNow, JurisdictionId = JurisdictionId,
            AgencyId = AgencyA, UserId = UserA, Source = "Web", Message = "Searched.", Payload = $$"""{"Token":"{{OneToken.Token}}"}""",
            Subjects = found is null ? [] : [AuditSubject.ById(found, Guid.NewGuid())],
        }, "User A");
        AuditLogReadModel[] rows =
        [
            Searched(nameof(GetVehiclesPageQuery), AuditSubjects.Vehicle), Searched(nameof(SearchAllQuery), null),
            Searched(nameof(SearchAllQuery), AuditSubjects.Vehicle), Searched(nameof(SearchAllQuery), AuditSubjects.Name),
            Searched(nameof(GetNamesPageQuery), null), Searched(nameof(SearchFieldContactsQuery), AuditSubjects.FieldContact),
            Searched(nameof(SearchAllQuery), AuditSubjects.FieldContact),
        ];
        var ids = rows.Select(r => r.Id).ToArray();
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange(rows);
            await db.SaveChangesAsync();
        }
        async Task<List<Guid>> LookUpAsync(AuditIdentifier kind) =>
            [.. (await RowsAsync(Search() with { IdentifierKind = kind.ToString(), Identifier = "ALVAREZ" })).Keys.Intersect(ids)];

        AsCommand();
        foreach (var kind in new[] { AuditIdentifier.PlateNumber, AuditIdentifier.SerialNumber, AuditIdentifier.Phone, AuditIdentifier.SearchTerm })
            Assert.Equal(ids[0], Assert.Single(await LookUpAsync(kind)));

        ActAs(UserA, AgencyA);
        ActWith(Holder);
        Assert.Equal(ids.Order(), (await LookUpAsync(AuditIdentifier.PlateNumber)).Order());
    }

    [Fact]
    public async Task A_name_row_that_names_a_protected_or_restricted_report_reads_as_every_names_does()
    {
        // A detail taken from the report names it in the row: "a victim on this record" beside the name's number would be the answer.
        var (victim, incident, _) = await VictimAsync();
        AuditLogReadModel Row() => AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), "NameProfileItemAdded", "Information",
            DateTime.UtcNow, JurisdictionId, victim, 2, "Name", "DetailAdded", UserA, "Name alias added.",
            $$"""{"NameId":"{{victim}}","SourceOwnerType":"Incident","SourceOwnerId":"{{incident}}"}""", agencyId: AgencyA);
        AuditLogReadModel[] rows = [Row(), Row()];
        rows[1].StampRestrictedRecord(incident);
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange(rows);
            await db.SaveChangesAsync();
        }
        var full = await InFullAsync();
        AsCommand();
        var shown = await RowsAsync();
        Assert.All(rows, r => AssertDetailsWithheld(full[r.Id], shown[r.Id]));
    }

    [Fact]
    public async Task A_reports_own_row_that_lists_the_name_is_not_found_by_its_number()
    {
        // The people of a report, read together: the row is the report's, and finding it by a name's number would tie the two.
        await PastTheIncidentNumbersAsync();
        var (victim, incident, _) = await VictimAsync();
        var other = await CreateIncidentAsync(number: NextIncidentNumber("26-PNL"));
        var bystander = await CreateNameAsync("Bystanderson", "Lee", Adult);
        AuditLogReadModel View(Guid report, Guid name) => AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Of(AuditKind.View), ActionType = "View", EventType = "GetPeopleQuery", RequestName = "GetPeopleQuery",
            Outcome = AuditOutcomes.Succeeded, Severity = "Information", OccurredOnUtc = DateTime.UtcNow, JurisdictionId = JurisdictionId,
            AgencyId = AgencyA, UserId = UserA, Source = "Web", Message = "Viewed incident and 1 more (GetPeople).", Payload = "{}",
            Subjects = [AuditSubject.ById(AuditSubjects.Incident, report), AuditSubject.ById(AuditSubjects.Name, name)],
        }, "User A");
        AuditLogReadModel[] rows = [View(incident, victim), View(other, bystander)];
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange(rows);
            await db.SaveChangesAsync();
        }

        await InFullAsync();
        Assert.Contains(rows[0].Id, (await RowsAsync(Search(number: await NumberAsync(victim)))).Keys);
        AsCommand();
        Assert.DoesNotContain(rows[0].Id, (await RowsAsync(Search(number: await NumberAsync(victim)))).Keys);
        Assert.DoesNotContain(rows[1].Id, (await RowsAsync(Search(number: await NumberAsync(bystander)))).Keys);
        Assert.True((await RowsAsync())[rows[0].Id].VictimPseudonymWithheld);
        Assert.False((await RowsAsync())[rows[1].Id].NameDetailsWithheld);
    }

    [Fact]
    public async Task The_stored_rows_keep_every_word()
    {
        var (victim, _, _) = await VictimAsync();
        async Task<string> StoredAsync()
        {
            await using var db = CreateDb();
            return JsonSerializer.Serialize(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.RecordType == "Name" && r.AggregateId == victim).OrderBy(r => r.Id)
                .Select(r => new { r.Id, r.Message, r.Payload, r.RecordNumber, r.AggregateId, r.CorrelationId }).ToListAsync());
        }
        var before = await StoredAsync();
        Assert.Contains(Surname, before);
        AsCommand();
        await RowsAsync();
        Assert.Equal(before, await StoredAsync());
    }

    [Fact]
    public async Task A_record_that_names_the_person_elsewhere_reads_as_its_own_screens_do()
    {
        var (victim, _, _) = await VictimAsync();
        // The same person, arrested, and a witness on another report: neither has a pseudonym, and both screens name them.
        var other = await CreateIncidentAsync(number: NextIncidentNumber("26-PNO"));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, other, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await Send(new CreateArrestCommand(victim, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [], NextIncidentNumber("AR-"), null));

        var full = await InFullAsync();
        var elsewhere = full.Values.Where(r => Names(r, victim) && (r.RecordType == "Arrest" || (r.EventType == "InvolvementLinked" && Names(r, other)))).ToList();
        Assert.Contains(elsewhere, r => r.RecordType == "Arrest");
        Assert.Contains(elsewhere, r => r.EventType == "InvolvementLinked");

        AsCommand();
        var shown = await RowsAsync();
        // The old and new values are the exception: no record's are shown while a name is hidden, since one of them can be the name.
        const string withheld = $",\"{AuditLogValues.WithheldProperty}\":\"{AuditLogValues.WithheldMessage}\"}}";
        Assert.All(elsewhere.Where(r => r.EventType == "InvolvementLinked"), r => Assert.Contains(AuditLogValues.Marker, r.Payload, StringComparison.Ordinal));
        Assert.All(elsewhere, r => Assert.Equal(
            r with { Payload = AuditLogValues.WithoutValues(r.Payload) }, shown[r.Id] with { Payload = shown[r.Id].Payload.Replace(withheld, "}", StringComparison.Ordinal) }));
    }

    [Fact]
    public async Task A_duplicate_warning_that_showed_the_name_does_not_say_so()
    {
        // A new entry that matches the victim is stopped, and its refused row lists the records it showed; confirmed as someone
        // else, the new name's own row names them. Both would give the victim's record to a reader who may not know it is one.
        var (victim, _, _) = await VictimAsync();
        var command = new CreateNameCommand("Person", Surname, "Alma", null, null, null, Adult, null, null, null, null, null, null,
            null, null, null, null, null, false, null);
        await Assert.ThrowsAsync<PossibleDuplicateNameException>(() => Send(command));
        await CreateNamePastDuplicateCheckAsync(command);

        var full = await InFullAsync();
        var refused = full.Values.Where(r => r.EventType == nameof(CreateNameCommand) && r.Outcome != AuditOutcomes.Succeeded).ToList();
        var confirmed = full.Values.Where(r => r.RecordType == "Name" && r.AggregateId != victim && Names(r, victim)).ToList();
        Assert.NotEmpty(refused);
        Assert.NotEmpty(confirmed);

        AsCommand();
        var shown = await RowsAsync();
        Assert.All(refused.Concat(confirmed), r => AssertDetailsWithheld(r, shown[r.Id]));
        await AssertNotFoundByWhatTheySayAsync([.. refused, .. confirmed]);
    }

    [Fact]
    public async Task A_proposed_update_of_the_name_is_part_of_it()
    {
        CreateNameCommand Entry(int? height) => new("Person", Surname, "Alma", null, null, null, null, null, null, height, null, null, null,
            null, null, "123456AB7", null, null, false, null);
        var number = (await Send(Entry(null))).RecordNumber;
        await SetNameLinkingAsync(on: true);
        await Send(Entry(70));
        Guid victim;
        await using (var db = CreateDb())
            victim = await db.Names.Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
        await PseudonymAsync(await VictimOnAsync(await CreateIncidentAsync(number: NextIncidentNumber("26-PNU")), victim));
        var proposal = Assert.Single(await Send(new GetNameProposedUpdatesQuery(victim))).Id;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ResolveNameProposedUpdateCommand(proposal, Applied: true)));
        await Send(new ResolveNameProposedUpdateCommand(proposal, Applied: false));

        var rows = (await InFullAsync()).Values.Where(r => r.AggregateId == proposal).ToList();
        Assert.Contains(rows, r => r.Outcome != AuditOutcomes.Succeeded);
        Assert.Contains(rows, r => r.ActionType == "UpdateProposed");

        AsCommand();
        var shown = await RowsAsync();
        Assert.All(rows, r => AssertDetailsWithheld(r, shown[r.Id]));
        await AssertNotFoundByWhatTheySayAsync(rows);
    }

    [Fact]
    public async Task A_search_of_the_text_finds_what_it_may_past_any_number_of_newer_rows_about_names()
    {
        // The newest 500 that match are checked: the rows of names and of locations' changes, which it may not find, must not use up their places.
        await VictimAsync();
        AuditLogReadModel Row(string type, int minutesAgo) => AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), "Probe", "Information",
            DateTime.UtcNow.AddMinutes(-minutesAgo), JurisdictionId, Guid.NewGuid(), 1, type, "Probe", UserA, "Quarterly probe.", "{}", agencyId: AgencyA);
        var older = Row(AuditSubjects.Vehicle, minutesAgo: 60);
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange(Enumerable.Range(0, AuditLogQueryExecutor.SearchCheckLimit)
                .Select(i => Row(i % 2 == 0 ? AuditSubjects.Name : AuditSubjects.Location, minutesAgo: 1)).Append(older));
            await db.SaveChangesAsync();
        }

        AsCommand();
        Assert.Equal(older.Id, Assert.Single(await RowsAsync(Search("quarterly probe"))).Key);
    }

    // ---- Whose names are hidden, and from whom ----

    [Fact]
    public async Task A_narrowed_holder_reads_them_as_one_who_holds_nothing()
    {
        // Their grant covers UserA's report, not UserB's: rows in full for the one victim and not the other would tell them apart.
        var own = new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own };
        var (covered, _, _) = await VictimAsync();
        var uncovered = await CreateNameAsync("Twicevictim", "Bea", Adult);
        ActAs(UserB, AgencyA);
        await PseudonymAsync(await VictimOnAsync(await CreateIncidentAsync(number: NextIncidentNumber("26-PNC")), uncovered), "B.C.");
        var bystander = await CreateNameAsync("Bystanderson", "Lee", Adult);
        var created = (await InFullAsync()).Values.Where(r => r.RecordType == "Name" && r.ActionType == "Created").ToList();
        Assert.Equal(new[] { covered, uncovered, bystander }.Order(), created.Select(r => r.AggregateId).Order());

        ActAs(UserA, AgencyA);
        ActWith(Holder, own);
        var shown = await RowsAsync();
        Assert.All(created, r => AssertDetailsWithheld(r, shown[r.Id]));
    }

    [Fact]
    public async Task Rows_read_in_full_again_once_no_pseudonym_is_in_force()
    {
        var (victim, _, pseudonym) = await VictimAsync();
        var created = (await InFullAsync()).Values.Single(r => r.RecordType == "Name" && r.ActionType == "Created" && r.AggregateId == victim);
        AsCommand();
        AssertDetailsWithheld(created, (await RowsAsync())[created.Id]);

        ActAs(UserA, AgencyA);
        ActWith(Holder);
        await Send(new WithdrawVictimPseudonymCommand(pseudonym, null, "Recorded in error."));
        var full = await InFullAsync();
        AsCommand();
        var shown = await RowsAsync();
        var log = full.Values.Where(r => r.ActionType != "AuditRead").ToList(); // for the log's managers only
        Assert.All(log.Where(r => r.RecordType != "VictimPseudonym"), r => Assert.Equal(r, shown[r.Id]));
        // What was recorded of a pseudonym is for who may see the name it stood for, though it was withdrawn.
        Assert.All(log.Where(r => r.RecordType == "VictimPseudonym"), r => Assert.Equal(AuditLogValues.WithoutValues(r.Payload),
            shown[r.Id].Payload.Replace($",\"{AuditLogValues.WithheldProperty}\":\"{AuditLogValues.WithheldMessage}\"}}", "}", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_photo_taken_off_a_name_keeps_its_rows_withheld()
    {
        var (victim, _, _) = await VictimAsync();
        var photo = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Name, victim, "Alma Pseudovictim.png", "image/png", Png));
        await Send(new UnlinkMugshotFromOwnerCommand(photo, MugshotOwnerTypes.Name, victim));
        // Its link is deleted, so nothing says any more that the photo was the victim's; its own rows hold the file's name.
        var rows = (await InFullAsync()).Values.Where(r => r.EventType.Contains("Mugshot")).ToList();
        Assert.Contains(rows, r => r.EventType.Contains("Unlinked"));
        Assert.Contains(rows, r => r.ActionType == "Created" && !r.Payload.Contains(victim.ToString()) && r.Payload.Contains(Surname));

        AsCommand();
        var shown = await RowsAsync();
        Assert.All(rows, r => AssertDetailsWithheld(r, shown[r.Id]));
    }

    [Fact]
    public async Task An_agency_whose_screens_show_true_names_keeps_the_rows_until_it_turns_pseudonyms_on()
    {
        var (victim, _, _) = await VictimAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var rows = (await InFullAsync()).Values.Where(r => r.RecordType == "Name" && r.AggregateId == victim).ToList();
        AsCommand();
        var shown = await RowsAsync();
        Assert.All(rows, r => Assert.Equal(r, shown[r.Id]));

        ActAs(UserA, AgencyA);
        ActWith(Holder);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.On));
        AsCommand();
        shown = await RowsAsync();
        Assert.All(rows, r => AssertDetailsWithheld(r, shown[r.Id]));
    }

    [Fact]
    public async Task Another_agencys_reader_keeps_the_rows_of_a_shared_name()
    {
        // Every search and screen of theirs still shows the person (roadmap 1.14, Risks).
        var (victim, _, _) = await VictimAsync();
        ActAs(UserB, AgencyB);
        ActWith(NonHolder);
        var shown = (await RowsAsync()).Values.Where(r => r.RecordType == "Name" && r.AggregateId == victim).ToList();
        Assert.NotEmpty(shown);
        Assert.All(shown, r => Assert.False(r.NameDetailsWithheld));
    }

    [Fact]
    public async Task A_name_held_for_a_court_order_stays_marked_and_unlinked()
    {
        // Restricted itself, which says nothing of a pseudonym; a name's row that only names a restricted report is not marked.
        await VictimAsync();
        var held = await CreateNameAsync("Bystanderson", "Lee", Adult);
        await HoldForCourtOrderAsync(CourtOrders.NameRecord, held);
        static void AssertMarked(AuditLogEntryDto row) => Assert.Equal(
            (true, true, null, AuditLogNameRows.WithheldMessage), (row.RecordRestricted, row.NameDetailsWithheld, row.NavigationUrl, row.Message));

        AsCommand();
        AssertMarked((await RowsAsync()).Values.Single(r => r.ActionType == "Created" && r.AggregateId == held));
        ActAs(UserB, Guid.Empty);
        ActInRole(RoleNames.Super);
        AssertMarked((await Send(new GetSuperAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Single(r => r.ActionType == "Created" && r.AggregateId == held));
    }

    [Fact]
    public async Task The_super_users_viewer_withholds_them_while_any_agencys_screens_show_pseudonyms()
    {
        await VictimAsync();
        await CreateNameAsync("Bystanderson", "Lee", Adult);
        var about = (await InFullAsync()).Values.Where(r => r.RecordType == "Name").ToList();
        async Task<Dictionary<Guid, AuditLogEntryDto>> SuperRowsAsync()
        {
            ActAs(UserB, Guid.Empty);
            ActInRole(RoleNames.Super);
            return (await Send(new GetSuperAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items.ToDictionary(r => r.Id);
        }

        var shown = await SuperRowsAsync();
        Assert.True(about.Select(r => r.AggregateId).Distinct().Count() >= 2);
        Assert.All(about, r => Assert.Equal((AuditLogNameRows.WithheldMessage, string.Empty, null, true, r.RecordNumber),
            (shown[r.Id].Message, shown[r.Id].Payload, shown[r.Id].CorrelationId, shown[r.Id].NameDetailsWithheld, shown[r.Id].RecordNumber)));

        ActAs(UserA, AgencyA);
        ActWith(Holder);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        shown = await SuperRowsAsync();
        Assert.All(about, r => Assert.Equal((r.Message, r.Payload, r.CorrelationId, false),
            (shown[r.Id].Message, shown[r.Id].Payload, shown[r.Id].CorrelationId, shown[r.Id].NameDetailsWithheld)));
    }

    /// <summary>What a record's number finds for the two who may not see a protected name: Command, in the agency's log, and a Super user, in theirs.</summary>
    private async Task<IReadOnlyList<AuditLogEntryDto>[]> FoundByCommandAndSuperAsync(long number, string? type)
    {
        AsCommand();
        var byCommand = (await RowsAsync(Search(number: number, type: type))).Values.ToList();
        ActAs(UserB, Guid.Empty);
        ActInRole(RoleNames.Super);
        return [byCommand, (await Send(new GetSuperAuditLogsQuery(Search(number: number, type: type)))).Items];
    }

    /// <summary>Of two lists that found the record first, the one asked for by <paramref name="person"/> does not say so, and the one asked for by nobody reads as it is.</summary>
    private static void AssertOnlyTheListByAPersonIsWithheld(IEnumerable<AuditLogEntryDto> found, string request, Guid person)
    {
        var lists = found.Where(r => r.EventType == request).ToList();
        Assert.Equal(2, lists.Count);
        var withheld = Assert.Single(lists, r => r.NameDetailsWithheld);
        Assert.Equal((AuditLogNameRows.WithheldMessage, string.Empty), (withheld.Message, withheld.Payload));
        Assert.All(found, r => Assert.DoesNotContain(person.ToString(), r.Payload, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_property_items_number_finds_its_own_rows_and_not_the_report_that_lists_it()
    {
        // The item may be a protected victim's vehicle, so the log treats every item alike.
        var (victim, protectedReport, _) = await VictimAsync();
        // One of its agency's alone, as it cannot be told apart from another: a Super user finds it all the same.
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "03", IsIdentifiable = false, SerialNumberState = PropertySerialStates.Unknown,
        }))).Id;
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, protectedReport, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossStolen), null, new ReportPropertyFactsInput { Value = 9000, OwnerNameId = victim }));
        Assert.Single((await Send(new GetPropertyItemsPageQuery(OwnerNameId: victim))).Items);
        Assert.Single((await Send(new GetPropertyItemsPageQuery(IdentifiableOnly: false))).Items);
        // Put on the report in a role there is none of: the refused change's row is the report's, and lists the item.
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, protectedReport, item, Guid.NewGuid(), null, new ReportPropertyFactsInput { Value = 9000 })));
        long number;
        await using (var db = CreateDb())
            number = await db.PropertyItems.Where(p => p.Id == item).Select(p => p.RecordNumber).SingleAsync();
        async Task<List<AuditLogEntryDto>> FoundAsync() => [.. (await RowsAsync(Search(number: number, type: AuditSubjects.PropertyItem))).Values];

        ActAs(UserA, AgencyA);
        ActWith(Holder);
        Assert.Contains(await FoundAsync(), r => r.RecordType == "Incident" && r.AggregateId == protectedReport);

        foreach (var found in await FoundByCommandAndSuperAsync(number, AuditSubjects.PropertyItem))
        {
            Assert.Contains(found, r => r.ActionType == "Created" && !r.NameDetailsWithheld);
            Assert.All(found, r => Assert.Equal((AuditSubjects.PropertyItem, item), (r.RecordType, r.AggregateId)));
            AssertOnlyTheListByAPersonIsWithheld(found, nameof(GetPropertyItemsPageQuery), victim);
        }
    }

    [Fact]
    public async Task A_vehicles_number_finds_its_own_rows_and_neither_the_report_that_has_it_nor_the_contacts_it_was_on()
    {
        // The victim's vehicle leads back to them (the owner's ruling of 23 December 2026), so the log treats every vehicle alike.
        var (victim, protectedReport, _) = await VictimAsync();
        var bystander = await CreateNameAsync("Bystanderson", "Lee", Adult);
        var plainReport = await CreateIncidentAsync(number: NextIncidentNumber("26-PNA"));
        var role = await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle");
        async Task<(Guid Id, long Number)> VehicleAsync(string vin, Guid owner, Guid report)
        {
            var id = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
            {
                VinState = VehicleVinStates.Known, Vin = vin, ModelYear = 2003, MakeCode = "HOND", Model = "Accord", VehicleTypeCode = VehicleTypes.Automobile,
            }, null))).Id;
            await Send(new LinkVehiclePersonCommand(id, owner, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
            // Put on the report, and once more in a role there is none of: the refused change's row is the report's, and lists the vehicle.
            var link = new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, report, id, role, null, new ReportVehicleFactsInput { NoPlateSeen = true });
            await Send(link);
            await Assert.ThrowsAnyAsync<Exception>(() => Send(link with { RoleId = Guid.NewGuid() }));
            await Send(new GetFieldContactsForVehicleQuery(id));
            await using var db = CreateDb();
            return (id, await db.Vehicles.Where(v => v.Id == id).Select(v => v.RecordNumber).SingleAsync());
        }
        var theirs = await VehicleAsync("1HGCM82633A004352", victim, protectedReport);
        var other = await VehicleAsync("1FADP3F23FL201234", bystander, plainReport);
        async Task<List<AuditLogEntryDto>> FoundAsync(long number) => [.. (await RowsAsync(Search(number: number, type: AuditSubjects.Vehicle))).Values];

        ActAs(UserA, AgencyA);
        ActWith(Holder);
        Assert.Contains(await FoundAsync(theirs.Number), r => r.RecordType == "Incident" && r.AggregateId == protectedReport);

        // One nobody could identify is its agency's alone, and a Super user finds it all the same.
        ActAs(UserA, AgencyA);
        ActWith(Holder);
        var unidentified = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Unknown, ModelYear = 2003, MakeCode = "HOND", Model = "Accord", VehicleTypeCode = VehicleTypes.Automobile,
        }, null))).Id;
        long unidentifiedNumber;
        await using (var db = CreateDb())
            unidentifiedNumber = await db.Vehicles.Where(v => v.Id == unidentified && !v.IsIdentified).Select(v => v.RecordNumber).SingleAsync();
        foreach (var rows in await FoundByCommandAndSuperAsync(unidentifiedNumber, AuditSubjects.Vehicle))
            Assert.Contains(rows, r => r.AggregateId == unidentified && r.ActionType == "Created");

        var ofTheirs = await FoundByCommandAndSuperAsync(theirs.Number, AuditSubjects.Vehicle);
        var ofOther = await FoundByCommandAndSuperAsync(other.Number, AuditSubjects.Vehicle);
        foreach (var (found, foundOther) in ofTheirs.Zip(ofOther))
        {
            Assert.All(found.Concat(foundOther), r => Assert.Equal("Vehicle", r.RecordType));
            Assert.Equal(found.Select(r => r.EventType).Order(), foundOther.Select(r => r.EventType).Order());
        }
        foreach (var rows in ofTheirs.Concat(ofOther))
        {
            var list = Assert.Single(rows, r => r.EventType == nameof(GetFieldContactsForVehicleQuery));
            Assert.Equal((AuditLogNameRows.WithheldMessage, string.Empty, true), (list.Message, list.Payload, list.NameDetailsWithheld));
            Assert.Contains(rows, r => r.ActionType == "Created" && !r.NameDetailsWithheld);
        }
    }

    /// <summary>An order that protects <paramref name="entered"/> from <paramref name="restrained"/>.</summary>
    private async Task<Guid> OrderAsync(Guid restrained, Guid entered)
    {
        var options = await Send(new GetProtectionOrderOptionsQuery());
        // A day back: for some hours after UTC midnight the agency is still on the day before, and a received date after its today is refused.
        var received = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
        var details = new ProtectionOrderDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasProtectionOrderTypes.EmergencyProtection).Id,
            IssuingCourtName = "Magistrate, Precinct 2",
            CourtCaseNumber = "MAG-2026-0100",
            IssuedOn = received.AddDays(-1),
            ReceivedOn = received,
            ReceivedFrom = ProtectionOrderSource.Magistrate,
            Parties = [new(null, ProtectionOrderPartyRole.Restrained, restrained), new(null, ProtectionOrderPartyRole.Protected, entered)],
            Conditions = [new(options.Conditions.Single(c => c.Value == NcicProtectionOrderConditions.StayAway).Id, ConditionAppliesTo.RestrainedPerson, "500 feet")],
            Places = [],
        };
        return (await Send(new CreateProtectionOrderCommand(details, new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(75))))).Id;
    }

    /// <summary>
    /// An order names whom it protects to whoever reads it, and a warrant its person, and neither says which report hides them. So nothing in the log says it of one:
    /// each row of theirs reads as the same row of another that goes with a report that hides nobody.
    /// </summary>
    [Fact]
    public async Task No_row_of_a_warrant_or_an_order_says_that_its_report_protects_whom_it_names()
    {
        var (victim, protectedReport, _) = await VictimAsync();
        var bystander = await CreateNameAsync("Bystanderson", "Lee", Adult);
        var plainReport = await CreateIncidentAsync(number: NextIncidentNumber("26-PNA"));
        var restrained = await CreateNameAsync("Restrainedman", "Rob", Adult);
        var types = (await Send(new GetWarrantOptionsQuery())).Types;
        async Task<(Guid Order, Guid Warrant)> PapersAsync(Guid person, Guid report)
        {
            ActAs(UserA, AgencyA);
            ActWith(Holder);
            var issued = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3));
            var order = await OrderAsync(restrained, person);
            var warrant = (await Send(new CreateWarrantCommand(new WarrantDetails
            {
                TypeId = types.Single(t => t.Value == TexasWarrantTypes.CapiasProFine).Id, WarrantNumber = NextIncidentNumber("MC"),
                IssuingCourtName = "Springfield Municipal Court", IssuedOn = issued, ReceivedOn = issued, SubjectNameId = person, SubjectNameAsOnWarrant = "AS WRITTEN",
                Level = WarrantLevel.Misdemeanor, Charges = [new(null, "Failure to appear")], BondKind = WarrantBondKind.NoBond,
                Extradition = ExtraditionLimit.InStatePickupOnly, ExtraditionLimits = "Within the county only",
            }))).Id;
            await Send(new LinkProtectionOrderRecordsCommand(order, report, null));
            await Send(new LinkWarrantRecordsCommand(warrant, report, null, null));
            // Refused for another reason, neither row says which report was sent.
            await Assert.ThrowsAnyAsync<Exception>(() => Send(new LinkProtectionOrderRecordsCommand(order, report, Guid.NewGuid())));
            await Assert.ThrowsAnyAsync<Exception>(() => Send(new LinkWarrantRecordsCommand(warrant, report, null, Guid.NewGuid())));
            Assert.NotNull((await Send(new GetProtectionOrderByIdQuery(order)))!.LinkedIncident);
            Assert.NotNull((await Send(new GetWarrantByIdQuery(warrant)))!.LinkedIncident);
            await Send(new AcquireProtectionOrderLockCommand(order));
            await Send(new AcquireWarrantLockCommand(warrant));
            ActAs(UserB, AgencyA);
            ActInRole(RoleNames.Supervisor, Holder);
            await Send(new TakeOverProtectionOrderLockCommand(order, "They are on the phone about it"));
            await Send(new TakeOverWarrantLockCommand(warrant, "They are on the phone about it"));
            // The arrest that serves it is on the report too.
            long number;
            await using (var db = CreateDb())
                number = await db.Incidents.Where(i => i.Id == report).Select(i => i.RecordNumber).SingleAsync();
            await Send(new CreateArrestCommand(person, DateTime.UtcNow.Date.AddDays(-2).AddHours(9), [number], NextIncidentNumber("AR-PNA")));
            Guid arrest;
            await using (var db = CreateDb())
                arrest = await db.Arrests.Where(a => a.NameId == person).Select(a => a.Id).SingleAsync();
            await Send(new OpenArrestCommand(arrest));
            await Send(new FinalizeArrestCommand(arrest));
            await Send(new RecordWarrantServiceCommand(warrant, new(WarrantServiceMethod.Arrested, DateTime.UtcNow.AddHours(-2), ArrestId: arrest, ByText: "Ofc. Sample")));
            return (order, warrant);
        }
        var theirs = await PapersAsync(victim, protectedReport);
        var others = await PapersAsync(bystander, plainReport);

        AsCommand();
        var rows = (await RowsAsync()).Values;
        IReadOnlyList<string> Of(Guid id) => rows.Where(r => r.AggregateId == id)
            .Select(r => $"{r.EventType}|{r.Outcome}|{r.VictimPseudonymWithheld}|{r.RecordRestricted}|{r.NameDetailsWithheld}|{r.Payload.Length == 0}").Order().ToList();
        foreach (var (hiding, other) in new[] { (theirs.Order, others.Order), (theirs.Warrant, others.Warrant) })
        {
            Assert.NotEmpty(Of(hiding));
            Assert.Equal(Of(other), Of(hiding));
        }
        // What was typed, and which record either goes with, is withheld of every one alike, and nothing else of theirs is.
        foreach (var id in new[] { theirs.Order, theirs.Warrant, others.Order, others.Warrant })
        {
            var own = rows.Where(r => r.AggregateId == id).ToList();
            Assert.All(own, r => Assert.Equal(r.ActionType == "LockOverridden" || r.EventType is "ProtectionOrderHistoryRecorded" or "WarrantHistoryRecorded",
                r.NameDetailsWithheld));
            Assert.Equal(2, own.Count(r => r.NameDetailsWithheld));
        }
        Assert.DoesNotContain(rows, r => (r.Message + r.Payload).Contains("on the phone", StringComparison.Ordinal));
        Assert.DoesNotContain(rows.Where(r => r.AggregateId == theirs.Order || r.AggregateId == theirs.Warrant),
            r => r.Payload.Contains(protectedReport.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_protection_orders_number_finds_its_own_rows_and_not_the_person_it_protects()
    {
        // The person whom the order protects is a victim whom its report hides, so the log treats every order alike.
        var (victim, protectedReport, _) = await VictimAsync();
        var restrained = await CreateNameAsync("Restrainedman", "Rob", Adult);
        // The order names a second record of theirs, merged into theirs below.
        var entered = await CreateNameAsync(Surname, "Alma", Adult);
        var order = await OrderAsync(restrained, entered);
        await Send(new LinkProtectionOrderRecordsCommand(order, protectedReport, null));
        await Send(new MergeNamesCommand(victim, entered, [], "Same person: fingerprints match"));
        foreach (var nameId in new[] { victim, restrained })
            Assert.Single(await Send(new GetProtectionOrdersForNameQuery(nameId)) ?? []);
        // Two lists that found the order first, whose rows are filed under it: one of the orders on the victim, and one of all.
        Assert.Single((await Send(new GetProtectionOrdersPageQuery(NameId: victim))).Items);
        Assert.Single((await Send(new GetProtectionOrdersPageQuery())).Items);
        long number;
        await using (var db = CreateDb())
            number = await db.ProtectionOrders.Where(o => o.Id == order).Select(o => o.RecordNumber).SingleAsync();

        var inFull = (await RowsAsync(Search(number: number, type: AuditSubjects.ProtectionOrder))).Values;
        Assert.Equal(new[] { restrained, victim }.Order(), inFull.Where(r => r.RecordType == "Name").Select(r => r.AggregateId).Order());

        // Asked for as an order's number, and as any record's.
        foreach (var type in new[] { AuditSubjects.ProtectionOrder, null })
            foreach (var found in await FoundByCommandAndSuperAsync(number, type))
            {
                Assert.DoesNotContain(found, r => r.VictimPseudonymWithheld);
                Assert.True(Assert.Single(found, r => r.EventType == "ProtectionOrderHistoryRecorded").NameDetailsWithheld);
                Assert.All(found, r => Assert.Equal((AuditSubjects.ProtectionOrder, order), (r.RecordType, r.AggregateId)));
                AssertOnlyTheListByAPersonIsWithheld(found, nameof(GetProtectionOrdersPageQuery), victim);
                Assert.True(Assert.Single(found, r => r.ActionType == "PartyNameMoved").NameDetailsWithheld);
            }
    }
}

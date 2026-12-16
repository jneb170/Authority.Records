using System.Text;
using System.Text.Json;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Queries.GetNamesByJurisdiction;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Search;

/// <summary>
/// Roadmap 1.14 PR 3b, second part: the pseudonym rule on every lookup of the name index by what the caller typed (D12,
/// D13, A1), through the real pipeline on SQLite. Where the agency's screens show pseudonyms, a user without
/// <c>records.pseudonym</c> finds a victim with a pseudonym in force by no reading, in the search box, the Names search,
/// the Names list and its export, or the jurisdiction's names, and no count includes them; the victim's record is followed
/// through merges, a relink and an unmerge. A holder whose grant covers every protecting incident sees the true name (with
/// the pseudonym beside it in the box), the view is named on the audit row, and the row keeps what they typed only as its
/// token (D16). A user in no agency lists no name (A10). Command's audit log is in <c>PseudonymAuditLogTests</c>; PostgreSQL's
/// plans in <c>PostgresSearchAllTests</c>.
/// </summary>
public sealed class SearchPseudonymTests : MasterIndexHarness
{
    private static readonly DateTime Adult = new(1980, 6, 1);
    private const string Surname = "Pseudovictim";

    private readonly CapturingAuditWriter _audit = new();

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public SearchPseudonymTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private sealed record Report(Guid IncidentId, Guid VictimInvolvement, Guid VictimNameId, long VictimRecordNumber, Guid PseudonymId);

    /// <summary>
    /// An incident on which <paramref name="victimNameId"/> (by default Alma Pseudovictim, born 1 June 1980) is a victim with
    /// the pseudonym "A.B." in force, recorded by the acting user.
    /// </summary>
    private async Task<Report> ReportAsync(Guid? victimNameId = null, bool open = true)
    {
        var incidentId = await CreateIncidentAsync(open, NextIncidentNumber("26-SPS"));
        var victim = victimNameId ?? await CreateNameAsync(Surname, "Alma", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        return new Report(incidentId, involvement, victim, await RecordNumberOfAsync(victim), pseudonymId);
    }

    private async Task<long> RecordNumberOfAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
    }

    private Task<SearchAllResult> SearchAsync(string term) => Send(new SearchAllQuery(term, null, 1, 25));

    private static List<Guid> PersonsOf(SearchAllResult result) =>
        result.Groups.SingleOrDefault(g => g.Kind == SearchKinds.Person)?.Items.Select(i => i.RecordId).ToList() ?? [];

    private static int PersonCountOf(SearchAllResult result) =>
        result.Groups.SingleOrDefault(g => g.Kind == SearchKinds.Person)?.Count ?? 0;

    private async Task<List<Guid>> NamesListAsync(string contains)
    {
        var page = await Send(new GetNamesPageQuery(new NameSearchCriteria(NameContains: contains), PageSize: 100));
        Assert.Equal(page.Items.Count, page.TotalCount);
        return page.Items.Select(n => n.Id).ToList();
    }

    private async Task<List<Guid>> NamesSearchAsync(string contains) =>
        (await Send(new SearchNamesQuery(NameContains: contains))).Select(n => n.Id).ToList();

    /// <summary>Whether any lookup of the name index by what was typed finds <paramref name="nameId"/> by <paramref name="term"/>.</summary>
    private async Task<bool> FoundAnywhereAsync(Guid nameId, string term) =>
        PersonsOf(await SearchAsync(term)).Contains(nameId)
        || (await NamesListAsync(term)).Contains(nameId)
        || (await NamesSearchAsync(term)).Contains(nameId);

    private IReadOnlyList<AuditAccessEntry> Rows(string requestName) =>
        _audit.Entries.Where(e => e.RequestName == requestName).ToList();

    private static bool NamesPseudonym(AuditAccessEntry row, Guid pseudonymId) =>
        row.Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId));

    /// <summary>
    /// The row's criteria hold <paramref name="property"/> (wherever it is nested) only as its token: this host has no audit
    /// key ring, so a token is written as "provided" (the keyed token itself is <c>AuditBehaviorTests</c>').
    /// </summary>
    private static void KeptOnlyAsToken(AuditAccessEntry row, string property)
    {
        static string? Find(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return null;
            foreach (var child in element.EnumerateObject())
            {
                if (child.Name == name)
                    return child.Value.GetString();
                if (Find(child.Value, name) is { } found)
                    return found;
            }
            return null;
        }

        using var criteria = JsonDocument.Parse(row.Payload);
        var value = Find(criteria.RootElement, property);
        Assert.True(value == AuditCriteria.Provided || value?.StartsWith(AuditIdentifierTokens.Prefix, StringComparison.Ordinal) == true,
            $"{row.RequestName}: {row.Payload}");
        Assert.DoesNotContain(Surname, row.Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_user_without_the_permission_finds_the_victim_by_no_reading_and_no_count_includes_them()
    {
        var report = await ReportAsync();
        await Send(new SaveNameAliasCommand(report.VictimNameId, null, null, "Quellinger", "Almie", null));
        var namesake = await CreateNameAsync(Surname, "Bert", new DateTime(1971, 3, 9));
        var sameBirth = await CreateNameAsync("Suspectson", "Dale", Adult);
        // The holder finds the victim by each reading, so a miss below is the rule's.
        foreach (var term in new[] { Surname, "Alma Pseudovictim", "Pseudovictim, Alma", "Quellinger", "Pseudovictim 6/1/1980" })
            Assert.True(await FoundAnywhereAsync(report.VictimNameId, term), term);
        Assert.Contains(report.VictimNameId, PersonsOf(await SearchAsync(report.VictimRecordNumber.ToString())));
        Assert.Contains(report.VictimNameId, PersonsOf(await SearchAsync("6/1/1980")));
        Assert.Contains(report.VictimNameId, PersonsOf(await SearchAsync("Pseudovictem Alma")));

        ActWith(NonHolder);
        _audit.Clear();

        foreach (var term in new[] { Surname, "Alma Pseudovictim", "Pseudovictim, Alma", "Quellinger", "almie quellinger", "Pseudovictim 6/1/1980" })
            Assert.False(await FoundAnywhereAsync(report.VictimNameId, term), term);
        Assert.Empty(PersonsOf(await SearchAsync(report.VictimRecordNumber.ToString())));
        Assert.Equal([sameBirth], PersonsOf(await SearchAsync("6/1/1980")));
        // Sounds-like (on by default): the misspelt surname finds the namesake alone.
        Assert.Equal([namesake], PersonsOf(await SearchAsync("Pseudovictem")));
        Assert.Empty(PersonsOf(await SearchAsync("Pseudovictem Alma")));

        // The counts say what the rows show.
        var bySurname = await SearchAsync(Surname);
        Assert.Equal([namesake], PersonsOf(bySurname));
        Assert.Equal(1, PersonCountOf(bySurname));
        Assert.Equal([namesake], await NamesListAsync(Surname));
        Assert.Equal([namesake], await NamesSearchAsync(Surname));

        // The Names list with no filter, its export, and the jurisdiction's names.
        var all = await Send(new GetNamesPageQuery(new NameSearchCriteria(), PageSize: 100));
        Assert.DoesNotContain(all.Items, n => n.Id == report.VictimNameId);
        Assert.Contains(all.Items, n => n.Id == namesake);
        Assert.Equal(all.Items.Count, all.TotalCount);
        var export = await Send(new ExportNameListCommand(new GetNamesPageQuery(new NameSearchCriteria(NameContains: Surname))));
        Assert.Equal([namesake], export.Records.Select(r => r.Id));
        Assert.DoesNotContain("Alma", Encoding.UTF8.GetString(export.Content));
        var jurisdiction = await Send(new GetNamesByJurisdictionQuery());
        Assert.DoesNotContain(jurisdiction, n => n.Id == report.VictimNameId);
        Assert.Contains(jurisdiction, n => n.Id == sameBirth);

        // Nothing named the pseudonym: no true name was shown.
        Assert.DoesNotContain(_audit.Entries, r => NamesPseudonym(r, report.PseudonymId));
    }

    [Fact]
    public async Task A_holder_sees_the_true_name_with_the_pseudonym_beside_it_the_view_is_audited_and_the_typed_text_kept_only_as_its_token()
    {
        var report = await ReportAsync();
        var other = await CreateNameAsync("Suspectson", "Dale", Adult);
        _audit.Clear();

        var row = Assert.Single((await SearchAsync("Alma Pseudovictim")).Groups.Single(g => g.Kind == SearchKinds.Person).Items);
        Assert.Equal(report.VictimNameId, row.RecordId);
        Assert.StartsWith("Pseudovictim, Alma", row.Title);
        Assert.Equal("A.B.", row.Pseudonym);
        var searched = Assert.Single(Rows(nameof(SearchAllQuery)));
        Assert.True(NamesPseudonym(searched, report.PseudonymId));
        KeptOnlyAsToken(searched, nameof(SearchAllQuery.Term));
        Assert.DoesNotContain(Surname, searched.Message, StringComparison.OrdinalIgnoreCase);

        // A search that showed no protected victim keeps its term readable, and its row names no pseudonym.
        _audit.Clear();
        var plain = Assert.Single(PersonsOf(await SearchAsync("Dale Suspectson")));
        Assert.Equal(other, plain);
        Assert.Null(Assert.Single((await SearchAsync("Dale Suspectson")).Groups.Single(g => g.Kind == SearchKinds.Person).Items).Pseudonym);
        Assert.NotEmpty(Rows(nameof(SearchAllQuery)));
        Assert.All(Rows(nameof(SearchAllQuery)), r =>
        {
            Assert.Contains("Dale Suspectson", r.Payload);
            Assert.False(NamesPseudonym(r, report.PseudonymId));
        });

        // The Names list and search: shown as any other row, the view named, the typed name only as its token.
        _audit.Clear();
        Assert.Equal([report.VictimNameId], await NamesListAsync("Alma Pseudovictim"));
        Assert.Equal([report.VictimNameId], await NamesSearchAsync("Pseudovictim"));
        foreach (var listed in new[] { Assert.Single(Rows(nameof(GetNamesPageQuery))), Assert.Single(Rows(nameof(SearchNamesQuery))) })
        {
            Assert.True(NamesPseudonym(listed, report.PseudonymId), listed.RequestName);
            KeptOnlyAsToken(listed, nameof(NameSearchCriteria.NameContains));
        }

        // The export: its row likewise, and the output log says a name was searched, never which.
        _audit.Clear();
        var export = await Send(new ExportNameListCommand(new GetNamesPageQuery(new NameSearchCriteria(NameContains: "Alma Pseudovictim"))));
        Assert.Equal([report.VictimNameId], export.Records.Select(r => r.Id));
        var exported = Assert.Single(Rows(nameof(ExportNameListCommand)));
        Assert.True(NamesPseudonym(exported, report.PseudonymId));
        // An export's row keeps no criteria; its output log row describes the filter.
        Assert.DoesNotContain(Surname, exported.Payload, StringComparison.OrdinalIgnoreCase);
        await using var db = CreateDb();
        var output = await db.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Contains("name search", output.FilterDescription);
        Assert.DoesNotContain(Surname, output.FilterDescription, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Alma", output.FilterDescription, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_victims_record_is_followed_through_one_merge_and_a_chain_of_two()
    {
        // One hop: the victim's record merged into another moves the involvement there; both are hidden.
        var report = await ReportAsync();
        var survivor = await CreateNameAsync("Survivorton", "Alma", Adult);
        await Send(new MergeNamesCommand(survivor, report.VictimNameId, [], "Same person"));
        ActWith(NonHolder);
        Assert.False(await FoundAnywhereAsync(survivor, "Survivorton"));
        Assert.False(await FoundAnywhereAsync(report.VictimNameId, Surname));

        // Two hops: a victim record whose involvement stays behind (the survivor was already a victim on the report), merged
        // into a record that is then merged into a third. The first merge is not re-pointed, so the chain is followed.
        ActWith(Holder);
        var chained = await CreateNameAsync("Chainvictim", "Rosa", Adult);
        var first = await CreateNameAsync("Chainmiddle", "Rosa", Adult);
        var last = await CreateNameAsync("Chainend", "Rosa", Adult);
        var chain = await ReportAsync(chained);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, chain.IncidentId, first,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var merged = await Send(new MergeNamesCommand(first, chained, [], "Same person"));
        Assert.Equal(1, merged.InvolvementsLeft);
        await Send(new MergeNamesCommand(last, first, [], "Same person"));
        Assert.True(await FoundAnywhereAsync(last, "Chainend"));

        ActWith(NonHolder);
        Assert.False(await FoundAnywhereAsync(last, "Chainend"));
        Assert.False(await FoundAnywhereAsync(last, "Rosa Chainend"));
    }

    [Fact]
    public async Task After_a_relink_or_an_unmerge_the_involvements_current_name_is_hidden_and_a_record_no_longer_tied_shows()
    {
        // A relink: "Victim 2 turns out to be someone else". The involvement's new name is the victim now; the pseudonym's
        // own name stays hidden too, as the screens take both.
        var report = await ReportAsync();
        var actual = await CreateNameAsync("Relinkedperson", "Nora", Adult);
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Involvement, report.VictimInvolvement, report.VictimNameId, actual,
            "The victim was her sister"));
        ActWith(NonHolder);
        Assert.False(await FoundAnywhereAsync(actual, "Relinkedperson"));
        Assert.False(await FoundAnywhereAsync(report.VictimNameId, Surname));

        // An unmerge: the involvement moves back to the victim's record, and the record it had been merged into is no longer
        // tied to the incident, so it shows again.
        ActWith(Holder);
        var unmerged = await ReportAsync(await CreateNameAsync("Unmergevictim", "Ida", Adult));
        var survivor = await CreateNameAsync("Unmergesurvivor", "Ida", Adult);
        var merge = await Send(new MergeNamesCommand(survivor, unmerged.VictimNameId, [], "Same person"));
        ActWith(NonHolder);
        Assert.False(await FoundAnywhereAsync(survivor, "Unmergesurvivor"));

        ActWith(Holder);
        await Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"));
        ActWith(NonHolder);
        Assert.True(await FoundAnywhereAsync(survivor, "Unmergesurvivor"));
        Assert.False(await FoundAnywhereAsync(unmerged.VictimNameId, "Unmergevictim"));
    }

    [Fact]
    public async Task A_holder_whose_grant_covers_one_of_two_protecting_incidents_or_an_incident_they_cannot_read_does_not_find_the_victim()
    {
        var ownOnly = new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own };
        ActAs(UserA, AgencyA);
        var report = await ReportAsync();

        ActWith(Holder, ownOnly);
        Assert.True(await FoundAnywhereAsync(report.VictimNameId, Surname));
        _audit.Clear();
        Assert.Equal("A.B.", Assert.Single((await SearchAsync(Surname)).Groups.Single(g => g.Kind == SearchKinds.Person).Items).Pseudonym);
        Assert.True(NamesPseudonym(Assert.Single(Rows(nameof(SearchAllQuery))), report.PseudonymId));
        ActAs(UserB, AgencyA);
        ActWith(Holder, ownOnly);
        Assert.False(await FoundAnywhereAsync(report.VictimNameId, Surname));

        // The same victim on a second incident, UserB's: neither user's grant covers both.
        ActWith(Holder);
        await ReportAsync(report.VictimNameId);
        ActWith(Holder, ownOnly);
        Assert.False(await FoundAnywhereAsync(report.VictimNameId, Surname));
        ActAs(UserA, AgencyA);
        ActWith(Holder, ownOnly);
        Assert.False(await FoundAnywhereAsync(report.VictimNameId, Surname));
        // An agency-wide grant covers both.
        ActWith(Holder);
        Assert.True(await FoundAnywhereAsync(report.VictimNameId, Surname));

        // A grant on the user's own incident that they can no longer read (deleted, and they may not see deleted incidents).
        var drafted = await ReportAsync(await CreateNameAsync("Draftvictim", "Una", Adult), open: false);
        var noDeleted = Holder.Where(p => p != Permissions.IncidentDelete).ToHashSet();
        ActWith(noDeleted, ownOnly);
        Assert.True(await FoundAnywhereAsync(drafted.VictimNameId, "Draftvictim"));
        ActWith(Holder);
        await Send(new SoftDeleteIncidentCommand(drafted.IncidentId));
        ActWith(noDeleted, ownOnly);
        Assert.False(await FoundAnywhereAsync(drafted.VictimNameId, "Draftvictim"));
        // One who may see deleted incidents is still covered.
        ActWith(Holder, ownOnly);
        Assert.True(await FoundAnywhereAsync(drafted.VictimNameId, "Draftvictim"));
    }

    [Fact]
    public async Task A_row_the_screens_would_hide_fails_the_search_with_a_message_that_names_nothing()
    {
        // The two reads of one request disagreeing, as when a grant is narrowed between them: a holder's screen, which lets
        // every protected name through, shows its rows to a user the screens hide the victim from. The search fails rather
        // than show the row, and the refusal names nothing.
        var report = await ReportAsync();
        ActWith(NonHolder);
        using var scope = Provider.CreateScope();
        var hiding = new NameSearchScreen(scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            scope.ServiceProvider.GetRequiredService<ICurrentUserContext>(), leftOut: null,
            shownToHolder: new ProtectedNames(new HashSet<Guid> { report.VictimNameId }));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => hiding.ShownAsync([report.VictimNameId], CancellationToken.None));
        Assert.Equal("The search could not be completed. Try it again.", refused.Message);
    }

    [Fact]
    public async Task A_withdrawn_pseudonym_hides_nothing()
    {
        var report = await ReportAsync();
        ActWith(NonHolder);
        Assert.False(await FoundAnywhereAsync(report.VictimNameId, Surname));

        ActWith(Holder);
        await Send(new WithdrawVictimPseudonymCommand(report.PseudonymId, null, "The victim asked to use her name."));
        ActWith(NonHolder);
        Assert.True(await FoundAnywhereAsync(report.VictimNameId, Surname));
        Assert.Null(Assert.Single((await SearchAsync(Surname)).Groups.Single(g => g.Kind == SearchKinds.Person).Items).Pseudonym);
    }

    [Fact]
    public async Task An_agency_outside_Texas_with_the_screens_off_shows_the_name_until_it_turns_them_on()
    {
        var report = await ReportAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        ActWith(NonHolder);
        Assert.True(await FoundAnywhereAsync(report.VictimNameId, Surname));

        ActWith(Holder);
        _audit.Clear();
        Assert.Null(Assert.Single((await SearchAsync(Surname)).Groups.Single(g => g.Kind == SearchKinds.Person).Items).Pseudonym);
        Assert.Contains(Surname, Assert.Single(Rows(nameof(SearchAllQuery))).Payload);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, "On"));
        ActWith(NonHolder);
        Assert.False(await FoundAnywhereAsync(report.VictimNameId, Surname));
    }

    [Fact]
    public async Task Another_agencys_pseudonym_does_not_hide_the_shared_name_from_this_agency()
    {
        ActAs(UserB, AgencyB);
        var theirs = await ReportAsync();
        ActWith(NonHolder);
        Assert.False(await FoundAnywhereAsync(theirs.VictimNameId, Surname));

        ActAs(UserA, AgencyA);
        ActWith(NonHolder);
        Assert.True(await FoundAnywhereAsync(theirs.VictimNameId, Surname));
        Assert.Contains(theirs.VictimNameId, (await Send(new GetNamesByJurisdictionQuery())).Select(n => n.Id));
    }

    [Fact]
    public async Task A_user_working_in_no_agency_lists_and_searches_no_name()
    {
        var name = await CreateNameAsync("Agencylessname", "Ora", Adult);
        Assert.Equal([name], await NamesListAsync("Agencylessname"));

        ActAs(UserA, Guid.Empty);
        Assert.Empty(await NamesListAsync("Agencylessname"));
        Assert.Empty((await Send(new GetNamesPageQuery(new NameSearchCriteria(), PageSize: 100))).Items);
        Assert.Empty(await NamesSearchAsync("Agencylessname"));
        Assert.Empty(await Send(new GetNamesByJurisdictionQuery()));
        var result = await SearchAsync("Agencylessname");
        Assert.DoesNotContain(SearchKinds.Person, result.SearchedKinds);
        Assert.DoesNotContain(SearchKinds.Organization, result.SearchedKinds);
    }
}

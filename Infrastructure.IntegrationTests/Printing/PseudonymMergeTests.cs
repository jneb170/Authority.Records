using System.Text.Json;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;
using PermissionScope = Modules.Records.Application.Abstractions.PermissionScope;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// Merging two names, comparing them for it and undoing a merge (<c>name.merge</c>) by a user who may not see a protected victim's name (roadmap
/// 1.27; the owner's ruling of 25 December 2026). Somebody on the victim's report merged into the right guess at the victim's name record was shown
/// there by the pseudonym from then on. The refusal must not tell either: one answer, whichever names are sent.
/// </summary>
public sealed class PseudonymMergeTests : MasterIndexHarness
{
    private static readonly DateTime Adult = new(1980, 6, 1);
    private static readonly Guid Nobody = Guid.NewGuid();
    private const long NobodysNumber = 987_654_321;

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();
    private static readonly Dictionary<string, PermissionScope> OwnOnly = new() { [Permissions.RecordsPseudonym] = PermissionScope.Own };

    private static readonly (string, string) Refusal = (NameMergePseudonyms.HeldCode, NameMergePseudonyms.HeldMessage);

    public PseudonymMergeTests()
    {
        ActAs(UserA, AgencyA);
        ActWith(Holder);
    }

    /// <summary>A report with a victim and a suspect on it, and two people who are on none.</summary>
    private sealed record People(Guid Incident, Guid Victim, Guid VictimOnReport, Guid Suspect, Guid Stranger, Guid Other);

    private async Task<People> ReportAsync()
    {
        var incident = await CreateIncidentAsync(open: false, NextIncidentNumber("26-PMG"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var onReport = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, suspect, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        return new People(incident, victim, onReport, suspect,
            await CreateNameAsync("Wrong", "Guess", new DateTime(1970, 1, 1)), await CreateNameAsync("Another", "Guess", new DateTime(1971, 1, 1)));
    }

    private Task<Guid> PseudonymAsync(People report) =>
        Send(new RecordVictimPseudonymCommand(report.VictimOnReport, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

    private Task<MergeNamesResult> MergeAsync(Guid survivor, Guid retired) => Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));

    private async Task<long> NumberAsync(Guid name)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == name).Select(n => n.RecordNumber).SingleAsync();
    }

    private async Task<Guid?> MergedIntoAsync(Guid name)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == name).Select(n => n.MergedIntoNameId).SingleAsync();
    }

    private static async Task<(string, string)> AnswerAsync(Func<Task> act) => await Record.ExceptionAsync(act) switch
    {
        DomainException refused => (refused.Code, refused.Message),
        { } other => (other.GetType().Name, other.Message),
        null => ("done", "done"),
    };

    /// <summary>Every pair a guess could be: the victim's record and a wrong one, beside somebody on the report and somebody on none.</summary>
    private static IEnumerable<(Guid, Guid)> Pairs(People p)
    {
        var pairs = new[] { (p.Victim, p.Suspect), (p.Stranger, p.Suspect), (p.Victim, p.Stranger), (p.Other, p.Stranger), (Nobody, p.Suspect), (Nobody, p.Victim) };
        return pairs.Concat(pairs.Select(x => (x.Item2, x.Item1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // sealed: the user cannot open the report either
    public async Task A_merge_or_a_comparison_gets_one_answer_whichever_names_are_sent(bool reportHidden)
    {
        var report = await ReportAsync();
        await PseudonymAsync(report);
        var numbers = new Dictionary<Guid, long> { [Nobody] = NobodysNumber };
        foreach (var name in new[] { report.Victim, report.Suspect, report.Stranger, report.Other })
            numbers[name] = await NumberAsync(name);
        if (reportHidden)
        {
            await SealAsync(RestrictableRecordTypes.Incident, report.Incident);
            ActAs(Guid.NewGuid(), AgencyA);
        }
        ActWith(NonHolder.Where(p => !reportHidden || p != Permissions.RestrictedSealed).ToHashSet());

        var answers = new List<(string, string)>();
        foreach (var (first, second) in Pairs(report))
        {
            answers.Add(await AnswerAsync(() => MergeAsync(first, second)));
            answers.Add(await AnswerAsync(() => Send(new MergeNamesCommand(first, second, [], "From the queue", Guid.NewGuid()))));
            answers.Add(await AnswerAsync(() => Send(new GetNameMergePreviewQuery(numbers[first], numbers[second]))));
        }

        Assert.Equal(Refusal, Assert.Single(answers.Distinct()));
        await using (var db = CreateDb())
            Assert.False(await db.NameMerges.AnyAsync());

        // Whoever may see the victim's name compares and merges, as before.
        if (reportHidden)
            return;
        ActWith(Holder);
        Assert.True((await Send(new GetNameMergePreviewQuery(numbers[report.Victim], numbers[report.Stranger])))!.CanMerge);
        await MergeAsync(report.Victim, report.Stranger);
        Assert.Equal(report.Victim, await MergedIntoAsync(report.Stranger));
    }

    /// <summary>Undone, a merge that a holder made shows somebody by name again whom the report showed by the pseudonym.</summary>
    [Fact]
    public async Task Undoing_a_merge_gets_one_answer_whichever_merge_is_sent()
    {
        var report = await ReportAsync();
        await PseudonymAsync(report);
        var ofVictim = await MergeAsync(report.Victim, report.Suspect);
        var ofOthers = await MergeAsync(report.Stranger, report.Other);
        ActWith(NonHolder);
        Assert.All((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.Incident))).People, p => Assert.Equal("A.B.", p.Pseudonym));

        var answers = new List<(string, string)>();
        foreach (var merge in new[] { ofVictim.MergeId, ofOthers.MergeId, Guid.NewGuid() })
            answers.Add(await AnswerAsync(() => Send(new UnmergeNameCommand(merge, "Two people after all"))));

        Assert.Equal(Refusal, Assert.Single(answers.Distinct()));
        Assert.Equal((report.Victim, report.Stranger), (await MergedIntoAsync(report.Suspect), await MergedIntoAsync(report.Other)));

        ActWith(Holder);
        await Send(new UnmergeNameCommand(ofVictim.MergeId, "Two people after all"));
        Assert.Null(await MergedIntoAsync(report.Suspect));
    }

    /// <summary>The rule is about whose name is hidden from the user, so where nobody's is they merge and undo as anyone does.</summary>
    [Theory]
    [InlineData("no pseudonym")]
    [InlineData("a pseudonym withdrawn")]
    [InlineData("another agency's pseudonym")]
    [InlineData("screens that show true names")]
    public async Task Where_nobodys_name_is_hidden_from_them_the_same_user_merges_and_undoes(string where)
    {
        if (where == "another agency's pseudonym")
            ActAs(UserB, AgencyB);
        var report = await ReportAsync();
        if (where != "no pseudonym")
        {
            var pseudonym = await PseudonymAsync(report);
            if (where == "a pseudonym withdrawn")
                await Send(new WithdrawVictimPseudonymCommand(pseudonym, null, "Recorded in error."));
        }
        ActAs(UserA, AgencyA);
        if (where == "screens that show true names")
        {
            await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
            await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.Off));
        }
        ActWith(NonHolder);

        Assert.True((await Send(new GetNameMergePreviewQuery(await NumberAsync(report.Stranger), await NumberAsync(report.Other))))!.CanMerge);
        var merge = await MergeAsync(report.Stranger, report.Other);
        Assert.Equal(report.Stranger, await MergedIntoAsync(report.Other));
        await Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"));
        Assert.Null(await MergedIntoAsync(report.Other));
    }

    [Fact]
    public async Task A_holder_merges_only_while_their_grant_covers_every_protecting_incident()
    {
        var report = await ReportAsync(); // UserA's
        await PseudonymAsync(report);

        ActAs(UserB, AgencyA);
        ActWith(Holder, OwnOnly);
        Assert.Equal(Refusal, await AnswerAsync(() => MergeAsync(report.Stranger, report.Other)));

        ActAs(UserA, AgencyA);
        ActWith(Holder, OwnOnly);
        var merge = await MergeAsync(report.Stranger, report.Other);
        Assert.Equal(report.Stranger, await MergedIntoAsync(report.Other));

        // Their own report, but one they can no longer open: a grant covers only what its holder can open, and the screens hide the name there too.
        await SealAsync(RestrictableRecordTypes.Incident, report.Incident);
        ActWith(Holder.Where(p => p != Permissions.RestrictedSealed).ToHashSet(), OwnOnly);
        Assert.Equal(Refusal, await AnswerAsync(() => Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"))));
        Assert.Equal(Refusal, await AnswerAsync(() => MergeAsync(report.Stranger, report.Suspect)));
    }

    /// <summary>The queue of possible duplicates reads the same before the pseudonym and after it, and after the refused merges of its pairs.</summary>
    [Fact]
    public async Task The_queue_of_possible_duplicates_says_nothing_of_a_pseudonym()
    {
        var report = await ReportAsync();
        foreach (var (last, first) in new[] { ("Pseudovictim", "Alma"), ("Suspectson", "Dale") })
            await CreateNameAsync(last, first, Adult);
        await Send(new ScanNameDuplicatesCommand(FullScan: true));
        async Task<string> QueueAsync(string status) => JsonSerializer.Serialize(await Send(new GetNameDuplicateCandidatesQuery(status)));
        async Task<string> EveryQueueAsync() =>
            string.Join("\n", await QueueAsync(NameDuplicateStatuses.Open), await QueueAsync(NameDuplicateStatuses.Closed), await QueueAsync(NameDuplicateStatuses.Merged));
        ActWith(NonHolder);
        var before = await EveryQueueAsync();

        ActWith(Holder);
        await PseudonymAsync(report);
        ActWith(NonHolder);
        var pairs = (await Send(new GetNameDuplicateCandidatesQuery())).Items;
        Assert.Contains(pairs, p => p.First.NameId == report.Victim || p.Second.NameId == report.Victim);
        Assert.Contains(pairs, p => p.First.NameId == report.Suspect || p.Second.NameId == report.Suspect);
        foreach (var pair in pairs)
            Assert.Equal(Refusal, await AnswerAsync(() =>
                Send(new MergeNamesCommand(pair.First.NameId, pair.Second.NameId, [], "Same person: fingerprints match", pair.Id))));

        Assert.Equal(before, await EveryQueueAsync());
    }

    /// <summary>The rows of the refused attempts, in full: alike but for the names, numbers and merges sent.</summary>
    [Fact]
    public async Task The_audit_rows_of_the_refusals_differ_only_in_what_was_sent()
    {
        var report = await ReportAsync();
        await PseudonymAsync(report);
        var merges = new Dictionary<Guid, Guid> { [report.Victim] = Guid.Empty, [report.Stranger] = Guid.Empty };
        var numbers = new Dictionary<Guid, long>();
        foreach (var name in merges.Keys.ToList())
        {
            merges[name] = (await MergeAsync(name, await CreateNameAsync("Duplicate", $"Of{merges.Values.Count(m => m != Guid.Empty)}", Adult))).MergeId;
            numbers[name] = await NumberAsync(name);
        }
        var suspectNumber = await NumberAsync(report.Suspect);
        ActWith(NonHolder);

        var shapes = new List<string>();
        foreach (var guess in new[] { report.Victim, report.Stranger })
        {
            HashSet<Guid> earlier;
            await using (var db = CreateDb())
                earlier = [.. await db.AuditLogReadModels.Select(r => r.Id).ToListAsync()];
            Assert.Equal(Refusal, await AnswerAsync(() => MergeAsync(guess, report.Suspect)));
            Assert.Equal(Refusal, await AnswerAsync(() => Send(new GetNameMergePreviewQuery(numbers[guess], suspectNumber))));
            Assert.Equal(Refusal, await AnswerAsync(() => Send(new UnmergeNameCommand(merges[guess], "Two people after all"))));

            await using var after = CreateDb();
            var rows = (await after.AuditLogReadModels.Include(r => r.Subjects).ToListAsync()).Where(r => !earlier.Contains(r.Id)).ToList();
            Assert.Equal(3, rows.Count);
            Assert.All(rows, r => Assert.Equal(AuditOutcomes.Rejected, r.Outcome));
            shapes.Add(string.Join("\n", rows.OrderBy(r => r.EventType, StringComparer.Ordinal).Select(r => JsonSerializer.Serialize(new
            {
                r.EventType, r.Category, r.ActionType, r.Outcome, r.RecordType, r.RecordNumber, r.AggregateId, r.Message, r.Payload, r.Severity,
                Subjects = r.Subjects.OrderBy(s => s.RecordId == report.Suspect || s.RecordNumber == suspectNumber)
                    .Select(s => new { s.RecordType, s.RecordId, s.RecordNumber }).ToList(),
            }))).Replace(guess.ToString(), "the guess").Replace(merges[guess].ToString(), "the merge").Replace(numbers[guess].ToString(), "the number"));
        }

        Assert.Equal(shapes[0], shapes[1]);
    }
}

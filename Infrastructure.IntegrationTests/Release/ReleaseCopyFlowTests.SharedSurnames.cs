using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// A protected person and somebody else with the same surname (roadmap 1.19, "Follow-up: shared surnames"): the word by itself is withheld without
/// the pseudonym, and the other person's whole name stays on a copy that names them anyway, and on no other.
/// </summary>
public sealed partial class ReleaseCopyFlowTests
{
    /// <summary>A report with a victim (pseudonym A.B.) and somebody else, and a narrative.</summary>
    private async Task<Report> SharedAsync((string Last, string First) victim, (string Last, string First) other, string text, string? middle = null)
    {
        var report = await ReportAsync((victim.Last, victim.First, Adult, "Victim"), (other.Last, other.First, Adult, "Suspect"));
        await using (var db = CreateDb())
        {
            var names = await db.NameInvolvements.Where(x => report.People.Contains(x.Id)).Select(x => new { x.Id, x.NameId }).ToListAsync();
            var victimName = names.Single(x => x.Id == report.People[0]).NameId;
            if (middle is not null)
                await db.Names.Where(n => n.Id == victimName).ExecuteUpdateAsync(s => s.SetProperty(n => n.MiddleName, middle));
        }
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", text));
        return report;
    }

    /// <summary>The text of the copy's only narrative, below its title and byline, as the copy prints it so far; "[?]" where no pseudonym stands in.</summary>
    private async Task<string> PrintedNarrativeAsync(Guid copyId) => Printed(Assert.Single(Of(await WorkbenchAsync(copyId), "narrative.")));

    private static string Printed(ReleaseCopyElementDto element)
    {
        var spans = element.MandatorySpans.Select(s => new ReleaseSpan(s.Start, s.Length, s.ReasonCode, s.Replacement, Mandatory: true)).ToList();
        var text = ReleaseSpanFinder.Apply(element.Value!, ReleaseSpanFinder.Merge(spans), _ => "?").Replace("[Withheld: ?]", "[?]", StringComparison.Ordinal);
        return element.Key.StartsWith("narrative.", StringComparison.Ordinal) ? text[(text.IndexOf('\n', text.IndexOf('\n') + 1) + 1)..].Trim() : text;
    }

    private async Task DecideNameAsync(Guid copyId, string key, bool include) =>
        await DecideAsync(copyId, [include ? Include(key) : new ReleaseDecisionEntry(key, ReleaseCopies.Withheld, ReleaseReasons.Privacy, null, false, null)]);

    [Theory]
    // One word, a part of a hyphenated name, and spouses with the same compound name.
    [InlineData("Garcia, Maria", "Garcia, John", "John Garcia struck Maria Garcia. Ms. Garcia left; Maria called.", "John Garcia struck [A.B.] Ms. [?] left; [A.B.] called.")]
    [InlineData("Garcia-Lopez, Maria", "Garcia, John", "John Garcia struck Maria Garcia-Lopez twice. Ms. Garcia left, and Ms. Lopez called.",
        "John Garcia struck [A.B.] twice. Ms. [?] left, and Ms. [A.B.] called.")]
    [InlineData("Garcia, Maria", "Garcia-Lopez, John", "John Garcia-Lopez struck Maria Garcia twice. Mr. Garcia-Lopez left.",
        "John Garcia-Lopez struck [A.B.] twice. Mr. [?]-Lopez left.")]
    [InlineData("Garcia Lopez, Maria", "Garcia Lopez, John", "John Garcia Lopez struck Maria Garcia Lopez twice. Ms. Garcia Lopez left, and John Garcia ran.",
        "John Garcia Lopez struck [A.B.] twice. Ms. [?] left, and John Garcia ran.")]
    [InlineData("Garcia Lopez, Maria", "Garcia Lopez, John", "John Garcia-Lopez ran from the Garcia-Lopez home.", "John Garcia-Lopez ran from the [?] home.")]
    // A first name they share.
    [InlineData("Littlewren, Jordan", "Reyes, Jordan", "Jordan Reyes struck Jordan Littlewren twice. Jordan left.", "Jordan Reyes struck [A.B.] twice. [?] left.")]
    // Surname first, over a line and with a stop between, the surname can be the victim's.
    [InlineData("Garcia, Maria", "Garcia, John", "He struck Ms. Garcia, John ran.", "He struck Ms. [?], John ran.")]
    [InlineData("Garcia, Maria", "Garcia, John", "I spoke to John. Garcia left.", "I spoke to John. [?] left.")]
    // Beside his name, hers.
    [InlineData("Garcia, Maria", "Garcia, John", "John Garcia, Maria's husband, ran. JOHN GARCIA's car was gone.", "John Garcia, [A.B.]'s husband, ran. JOHN GARCIA's car was gone.")]
    // Somebody whom only the text names: his name would tell the surname, and the pseudonym would tell that it is hers.
    [InlineData("Garcia, Maria", "Garcia, John", "Pedro Garcia and J. Garcia ran.", "Pedro [?] and J. [?] ran.")]
    [InlineData("Garcia, Maria", "Reyes, John", "Pedro Garcia ran.", "Pedro [A.B.] ran.")]
    // A first name that is also an ordinary word.
    [InlineData("Garcia, Maria", "Garcia, Chase", "He began to chase Garcia twice. Chase Garcia ran.", "He began to chase [?] twice. Chase Garcia ran.")]
    // Her first name is in somebody else's name on the next sentence.
    [InlineData("Garcia, Maria", "Reyes, Maria", "I met Garcia. Maria Reyes called.", "I met [A.B.] Maria Reyes called.")]
    // A figure typed onto a name.
    [InlineData("Garcia, Maria", "Reyes, John", "Garcia2 ran. 12/01/26Maria fell. Maria2 Garcia left.", "[A.B.]2 ran. 12/01/26[A.B.] fell. [A.B.] left.")]
    [InlineData("Garcia, Maria", "Garcia, John", "John Garcia2 struck Maria2 Garcia. Ms. Garcia2 left. Maria2 John Garcia fell.",
        "John Garcia2 struck [A.B.] Ms. [?]2 left. [A.B.]2 John [?] fell.")]
    [InlineData("Garcia Lopez, Maria", "Garcia, John", "Maria2 Garcia ran from John Garcia2.", "[A.B.] ran from John Garcia2.")]
    public async Task Somebody_elses_whole_name_stays_on_a_copy_that_names_them(string victim, string other, string text, string printed)
    {
        static (string, string) Name(string name) => (name.Split(", ")[0], name.Split(", ")[1]);
        var report = await SharedAsync(Name(victim), Name(other), text);
        var copyId = await CopyAsync(report);

        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: true);

        Assert.Equal(printed, await PrintedNarrativeAsync(copyId));
    }

    /// <summary>
    /// Behind his name, her first name reads as hers with the surname in front ("Garcia, Maria"): the surname is in his name all the same, and a word of
    /// a compound name of hers that he has too is not looked for by itself.
    /// </summary>
    [Theory]
    [InlineData("I spoke to John Garcia. Maria cried.", "I spoke to John [?]. [A.B.] cried.")]
    [InlineData("I spoke to John Garcia\n\nMaria cried.", "I spoke to John [?]\n\n[A.B.] cried.")]
    [InlineData("He fought John Garcia, Maria cried.", "He fought John [?], [A.B.] cried.")]
    public async Task A_surname_before_the_victims_first_name_is_withheld_until_the_copy_gives_the_name_it_is_in(string text, string withheld)
    {
        var report = await SharedAsync(("Garcia Lopez", "Maria"), ("Garcia", "John"), text);
        var copyId = await CopyAsync(report);
        Assert.Equal(withheld, await PrintedNarrativeAsync(copyId));

        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: true);

        Assert.Equal(withheld.Replace("John [?]", "John Garcia", StringComparison.Ordinal), await PrintedNarrativeAsync(copyId));
    }

    /// <summary>
    /// "John Garcia" can be the suspect and, by one of two surnames, the witness John Garcia-Reyes: a copy with the witness alone would give the name
    /// that the clerk withheld. Where only the witness can be meant, the copy that has him names him.
    /// </summary>
    [Theory]
    [InlineData("Garcia, John", false, true, "John [?] struck [A.B.] twice.")]
    [InlineData("Garcia, John", true, false, "John Garcia struck [A.B.] twice.")]
    [InlineData("Garcia, John", true, true, "John Garcia struck [A.B.] twice.")]
    [InlineData("Garcia, John Edward", true, false, "John [?] struck [A.B.] twice.")]
    [InlineData("Garcia, John Edward", true, true, "John Garcia struck [A.B.] twice.")]
    [InlineData("Garcia, Pedro", false, true, "John Garcia struck [A.B.] twice.")]
    public async Task A_name_that_two_people_can_be_written_by_stays_only_where_the_copy_gives_it(string suspect, bool givesSuspect, bool givesWitness, string printed)
    {
        var report = await ReportAsync(("Garcia", "Maria", Adult, "Victim"), ("Garcia", suspect.Split(' ')[1], Adult, "Suspect"), ("Garcia-Reyes", "John", Adult, "Witness"));
        if (suspect.EndsWith("Edward", StringComparison.Ordinal))
            await using (var db = CreateDb())
                await db.NameInvolvements.Where(x => x.Id == report.People[1]).ExecuteUpdateAsync(s => s.SetProperty(x => x.Snapshot!.MiddleName, "Edward"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", "John Garcia struck Maria Garcia twice."));
        var copyId = await CopyAsync(report);

        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", givesSuspect);
        await DecideNameAsync(copyId, $"person.{report.People[2]}.name", givesWitness);

        Assert.Equal(printed, await PrintedNarrativeAsync(copyId));
    }

    /// <summary>"Michael Garcia" stands in his father's name too, which the clerk withheld: only by itself is it the son, whom the copy names.</summary>
    [Fact]
    public async Task A_name_inside_a_longer_one_that_the_copy_does_not_give_does_not_keep_it()
    {
        var report = await ReportAsync(("Garcia", "Maria", Adult, "Victim"), ("Garcia", "John Michael", Adult, "Suspect"), ("Garcia", "Michael", Adult, "Witness"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", "John Michael Garcia struck Maria Garcia twice. Michael Garcia ran."));
        var copyId = await CopyAsync(report);
        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: false);
        await DecideNameAsync(copyId, $"person.{report.People[2]}.name", include: true);

        Assert.Equal("John Michael [?] struck [A.B.] twice. Michael Garcia ran.", await PrintedNarrativeAsync(copyId));
    }

    /// <summary>
    /// A deputy of another agency entered as "Garcia, John" is John Garcia: with the surname first he would keep it in a sentence where it is hers.
    /// </summary>
    [Fact]
    public async Task An_officer_entered_surname_first_is_looked_for_first_name_first()
    {
        var report = await SharedAsync(("Garcia", "Maria"), ("Garcia", "John"), "He struck Ms. Garcia, John ran. John Garcia fell.");
        await using (var db = CreateDb())
        {
            db.OfficersOfRecord.Add(OfficerOfRecord.FromOtherAgency(await db.Incidents.SingleAsync(i => i.Id == report.IncidentId),
                "Garcia, John", "Travis County Sheriff", null, 0, UserA, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        var copyId = await CopyAsync(report);

        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: true);

        Assert.Equal("He struck Ms. [?], John ran. John Garcia fell.", await PrintedNarrativeAsync(copyId));
    }

    /// <summary>"Garcia, Inc." is a whole name as it stands: turned round as a person's is, it would be found in "at Acme Inc. Garcia left".</summary>
    [Fact]
    public async Task A_business_with_the_victims_surname_is_looked_for_as_it_is_written()
    {
        var report = await SharedAsync(("Garcia", "Maria"), ("Garcia, Inc.", "John"), "She works at Acme Inc. Garcia left early. Garcia, Inc. was closed.");
        await using (var db = CreateDb())
        {
            await db.NameInvolvements.Where(x => x.Id == report.People[1])
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Snapshot!.FirstName, (string?)null).SetProperty(x => x.Snapshot!.NameType, NameTypes.Business));
            var nameId = await db.NameInvolvements.Where(x => x.Id == report.People[1]).Select(x => x.NameId).SingleAsync();
            await db.Names.Where(n => n.Id == nameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.FirstName, (string?)null).SetProperty(n => n.NameType, NameTypes.Business));
        }
        await Send(new RebuildReadModelsCommand());
        var copyId = await CopyAsync(report);
        var name = Element(await WorkbenchAsync(copyId), $"person.{report.People[1]}.name");

        await DecideNameAsync(copyId, name.Key, include: true);

        Assert.Equal("She works at Acme Inc. [?] left early. Garcia, Inc. was closed.", await PrintedNarrativeAsync(copyId));
    }

    /// <summary>
    /// The writer of a narrative has the victim's surname, and a second preparer may not read narratives. The text of the description withholds the same for both, so
    /// the second one's save takes nothing off what the first one read.
    /// </summary>
    [Fact]
    public async Task A_text_withholds_the_same_for_a_preparer_who_cannot_read_the_narratives()
    {
        UserNames[UserA] = "Preparer Pat";
        UserNames[UserB] = "Ana Garcia";
        var report = await SharedAsync(("Garcia", "Maria"), ("Reyes", "John"), "Nothing more.");
        ActAs(UserB, AgencyA);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Second", "Nothing else."));
        ActAs(UserA, AgencyA);
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == report.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, "Ms. Garcia left."));
        await Send(new RebuildReadModelsCommand());
        var copyId = await CopyAsync(report);
        await DecideAsync(copyId, [Include("incident.description", reviewed: true)]);
        Assert.Equal("Ms. [?] left.", Printed(Element(await WorkbenchAsync(copyId), "incident.description")));

        ActWith(Clerk.Except([Permissions.RecordsRead]).ToHashSet());
        await DecideAsync(copyId, [Include("incident.number")]);

        var description = Element(await WorkbenchAsync(copyId), "incident.description");
        Assert.Equal(("Ms. [?] left.", ReleaseCopies.Included, false), (Printed(description), description.Decision, description.ChangedSinceDecided));
    }

    /// <summary>
    /// A linked arrest that is sealed: whether its person has the victim's surname changes nothing in a text, for the custodian of records either. The
    /// seal stops every copy.
    /// </summary>
    [Theory]
    [InlineData("Garcia")]
    [InlineData("Reyes")]
    public async Task A_text_does_not_tell_whom_a_sealed_arrest_is_of(string surname)
    {
        var report = await SharedAsync(("Garcia", "Maria"), ("Complainanta", "Rhea"), "Ms. Garcia left.");
        var arrestId = await ArrestAsync(report, Adult, "AR-26-REL43", surname, "John");
        var copyId = await CopyAsync(report);
        Assert.Equal(surname == "Garcia" ? "Ms. [?] left." : "Ms. [A.B.] left.", await PrintedNarrativeAsync(copyId));

        await SealAsync(RestrictableRecordTypes.Arrest, arrestId);

        foreach (var permissions in new[] { Clerk, Clerk.Except([Permissions.RestrictedSealed]).ToHashSet() })
        {
            ActWith(permissions);
            Assert.Equal("Ms. [A.B.] left.", await PrintedNarrativeAsync(copyId));
        }
    }

    /// <summary>
    /// While the copy does not name him, "John Garcia" beside "Ms. [Withheld]" would tell what was withheld. The clerk who decides on his name after
    /// reading the text need not read it again.
    /// </summary>
    [Fact]
    public async Task Somebody_elses_name_is_withheld_with_the_surname_until_the_copy_gives_it()
    {
        UserNames[UserA] = "Preparer Pat";
        UserNames[UserB] = "Issuer Ivy";
        var report = await SharedAsync(("Garcia", "Maria"), ("Garcia", "John"), "John Garcia struck Maria Garcia twice. Ms. Garcia left.");
        var copyId = await CopyAsync(report);
        var name = $"person.{report.People[1]}.name";
        const string withheld = "John [?] struck [A.B.] twice. Ms. [?] left.";
        const string given = "John Garcia struck [A.B.] twice. Ms. [?] left.";
        Assert.Equal(withheld, await PrintedNarrativeAsync(copyId));

        var narrative = Assert.Single(Of(await WorkbenchAsync(copyId), "narrative.")).Key;
        await DecideAsync(copyId, [Include(narrative, reviewed: true)]);
        foreach (var (include, printed) in new[] { (true, given), (false, withheld), (true, given) })
        {
            await DecideNameAsync(copyId, name, include);
            var element = Element(await WorkbenchAsync(copyId), narrative);
            Assert.Equal((printed, ReleaseCopies.Included, false), (Printed(element), element.Decision, element.ChangedSinceDecided));
        }

        await DecideAllAsync(copyId);
        ActAs(UserB, AgencyA);
        await IssueAsync(copyId);
        var issued = await IssuedTextAsync(copyId);
        Assert.Contains("John Garcia struck [A.B.] twice. Ms. [Withheld: Gov't Code 552.101] left.", issued);
        Assert.DoesNotContain("Maria", issued);
        Assert.Equal(2, issued.Split("Garcia").Length - 1); // his name, in the list of persons and in the narrative
    }

    [Fact]
    public async Task A_copy_issued_without_somebody_elses_name_does_not_say_the_surname_anywhere()
    {
        UserNames[UserA] = "Preparer Pat";
        UserNames[UserB] = "Issuer Ivy";
        var report = await SharedAsync(("Garcia", "Maria"), ("Garcia", "John"), "John Garcia struck Maria Garcia twice. Ms. Garcia left.");
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId, ($"person.{report.People[1]}.name", ReleaseReasons.TexasLawEnforcementInterference));

        ActAs(UserB, AgencyA);
        await IssueAsync(copyId);

        var issued = await IssuedTextAsync(copyId);
        Assert.Contains("John [Withheld: Gov't Code 552.101] struck [A.B.] twice.", issued);
        Assert.DoesNotContain("Garcia", issued);
    }

    /// <summary>
    /// Basic information names the person arrested and no other suspect. Somebody on the record only by a citation is named on no copy, and what is
    /// deleted or held for a court order is not on one.
    /// </summary>
    [Theory]
    [InlineData("suspect", ReleaseCopies.BasicInformation, "John [?] struck [A.B.] twice. Ms. [?] left.")]
    [InlineData("arrest", ReleaseCopies.BasicInformation, "John Garcia struck [A.B.] twice. Ms. [?] left.")]
    [InlineData("arrest", ReleaseCopies.Report, "John Garcia struck [A.B.] twice. Ms. [?] left.")]
    [InlineData("arrest, deleted", ReleaseCopies.Report, "John [?] struck [A.B.] twice. Ms. [?] left.")]
    [InlineData("arrest, held", ReleaseCopies.Report, "[?] struck [?] twice. Ms. [?] left.")]
    [InlineData("citation", ReleaseCopies.Report, "John [?] struck [A.B.] twice. Ms. [?] left.")]
    public async Task Somebody_else_is_named_in_a_text_only_where_their_record_is_on_the_copy(string on, string kind, string printed)
    {
        var report = await ReportAsync(("Garcia", "Maria", Adult, "Victim"), on == "suspect" ? ("Garcia", "John", Adult, "Suspect") : ("Reyes", "Ana", Adult, "Witness"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        if (on.StartsWith("arrest", StringComparison.Ordinal))
        {
            var arrestId = await ArrestAsync(report, Adult, "AR-26-REL40", "Garcia", "John");
            if (on.EndsWith("held", StringComparison.Ordinal))
                await HoldForCourtOrderAsync(AuditSubjects.Arrest, arrestId);
            if (on.EndsWith("deleted", StringComparison.Ordinal))
            {
                await using var db = CreateDb();
                await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true));
            }
        }
        await using (var db = CreateDb())
        {
            if (on == "citation")
                await Send(new CreateCitationCommand("Speeding", DateTime.UtcNow.Date.AddDays(-3),
                    [await db.Incidents.Where(i => i.Id == report.IncidentId).Select(i => i.RecordNumber).SingleAsync()], "CT-26-REL40",
                    DefendantNameId: await CreateNameAsync("Garcia", "John", Adult)));
            await db.Incidents.Where(i => i.Id == report.IncidentId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, "John Garcia struck Maria Garcia twice. Ms. Garcia left."));
        }
        await Send(new RebuildReadModelsCommand());
        var copyId = await CopyAsync(report, kind);
        await DecideAllAsync(copyId);

        Assert.Equal(printed, Printed(Element(await WorkbenchAsync(copyId), "incident.description")));
    }

    /// <summary>The officer who wrote the report is named at its head and over each text: "Officer [A.B.]" would tell who A.B. is.</summary>
    [Fact]
    public async Task The_officer_of_the_report_with_a_victims_surname_is_named_where_the_copy_names_them()
    {
        UserNames[UserA] = "John Garcia";
        var report = await SharedAsync(("Garcia", "Maria"), ("Reyes", "Ana"), "Officer John Garcia met Maria Garcia there. Officer Garcia left.");
        var copyId = await CopyAsync(report);
        Assert.Equal("Officer John [?] met [A.B.] there. Officer [?] left.", await PrintedNarrativeAsync(copyId));

        await DecideNameAsync(copyId, "incident.officer", include: true);

        var narrative = Assert.Single(Of(await WorkbenchAsync(copyId), "narrative."));
        Assert.Equal("Officer John Garcia met [A.B.] there. Officer [?] left.", Printed(narrative));
        Assert.DoesNotContain(narrative.MandatorySpans, s => s.Start < narrative.Value!.IndexOf("Officer John", StringComparison.Ordinal));
    }

    /// <summary>A child has no pseudonym: what is withheld is the same with and without somebody else of the name, but in that person's whole name.</summary>
    [Fact]
    public async Task A_childs_surname_stays_in_a_parents_whole_name_only()
    {
        var report = await ReportAsync(("Garcia", "Ada", YearsAgo(9), "Victim"), ("Garcia", "John", Adult, "Suspect"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", "John Garcia struck Ada Garcia, or little Ada. The Garcia home was dark."));
        var copyId = await CopyAsync(report);

        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: true);

        Assert.Equal("John Garcia struck [?], or little [?] The [?] home was dark.", await PrintedNarrativeAsync(copyId));
    }

    /// <summary>"Elena Garcia" is a witness and can be the victim Maria Elena Garcia; "M. Garcia" can be Maria. Neither is told apart from her.</summary>
    [Theory]
    [InlineData("Garcia, Elena", "Elena Garcia ran.", "[A.B.] ran.")]
    [InlineData("Garcia, M", "M. Garcia ran.", "M. [?] ran.")]
    [InlineData("Garcia, Elena Marie", "Elena Marie Garcia ran.", "Elena Marie Garcia ran.")]
    public async Task A_name_the_victim_could_be_written_by_is_never_somebody_elses(string other, string text, string printed)
    {
        var report = await SharedAsync(("Garcia", "Maria"), (other.Split(", ")[0], other.Split(", ")[1]), text, middle: "Elena");
        var copyId = await CopyAsync(report);

        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: true);

        Assert.Equal(printed, await PrintedNarrativeAsync(copyId));
    }

    /// <summary>
    /// What reads as somebody else's whole name can be the end or the beginning of the victim's, with a middle name or a second surname that is not on
    /// file: a son with his father's name, a mother with her daughter's.
    /// </summary>
    [Theory]
    [InlineData("Garcia, Luis", "Garcia, John", "John Garcia struck his son, Luis John Garcia, twice.", "John Garcia struck his son, [A.B.] John [?], twice.")]
    [InlineData("Garcia, Maria", "Garcia, Elena", "Elena Garcia called her mother, Maria Elena Garcia, twice.", "Elena Garcia called her mother, [A.B.] Elena [?], twice.")]
    [InlineData("Lopez, Maria", "Garcia, Maria", "Maria Garcia met Maria Garcia Lopez there.", "Maria Garcia met [?] Garcia [A.B.] there.")]
    [InlineData("Lopez, Maria", "Garcia, Maria", "Maria Garcia met Maria Garcia y Lopez there.", "Maria Garcia met [?] Garcia y [A.B.] there.")]
    [InlineData("Garcia, Luis", "Garcia, John", "John Garcia struck Luis\u2011John Garcia twice.", "John Garcia struck [A.B.]\u2011John [?] twice.")]
    public async Task A_name_that_is_part_of_the_victims_longer_one_does_not_stay(string victim, string other, string text, string printed)
    {
        static (string, string) Name(string name) => (name.Split(", ")[0], name.Split(", ")[1]);
        var report = await SharedAsync(Name(victim), Name(other), text);
        var copyId = await CopyAsync(report);

        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: true);

        Assert.Equal(printed, await PrintedNarrativeAsync(copyId));
    }

    /// <summary>A preparer who marks the "John" that was left of "John [Withheld]", or a nickname in front of it, must not leave the surname alone on the copy.</summary>
    [Theory]
    [InlineData("John", "Little [?] [?] struck [A.B.] twice. John Garcia ran.")]
    [InlineData("Little", "[?] John [?] struck [A.B.] twice. John Garcia ran.")]
    [InlineData("struck", "Little John [?] [?] [A.B.] twice. John Garcia ran.")]
    [InlineData("twice", "Little John Garcia struck [A.B.] [?]. John Garcia ran.")]
    [InlineData("Little", "[?]2 John [?] struck [A.B.] twice. John Garcia ran.", "Little2 John")]
    public async Task A_name_the_preparer_withholds_a_part_of_does_not_stay(string marked, string printed, string written = "Little John")
    {
        var report = await SharedAsync(("Garcia", "Maria"), ("Garcia", "John"), $"{written} Garcia struck Maria Garcia twice. John Garcia ran.");
        var copyId = await CopyAsync(report);
        var narrative = Assert.Single(Of(await WorkbenchAsync(copyId), "narrative."));
        var span = new ReleaseSpanInput(narrative.Value!.IndexOf(marked, StringComparison.Ordinal), marked.Length, ReleaseReasons.Privacy);

        await DecideAsync(copyId, [Include(narrative.Key, reviewed: true) with { Spans = [span] }, Include($"person.{report.People[1]}.name")]);

        narrative = Element(await WorkbenchAsync(copyId), narrative.Key);
        Assert.Equal(printed, Printed(narrative with
        {
            MandatorySpans = [.. narrative.MandatorySpans, .. narrative.ClerkSpans.Select(s => new ReleaseMandatorySpanDto(s.Start, s.Length, s.ReasonCode, null))],
        }));
    }

    /// <summary>Somebody who can be the person of a held record is not named in a text, though the report lists them and the copy gives that entry.</summary>
    [Fact]
    public async Task Somebody_who_can_be_the_person_of_a_held_arrest_is_not_named()
    {
        var report = await SharedAsync(("Garcia", "Maria"), ("Garcia", "John"), "John Garcia struck Maria Garcia twice.");
        await HoldForCourtOrderAsync(AuditSubjects.Arrest, await ArrestAsync(report, Adult, "AR-26-REL41", "Garcia", "John"));
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);

        Assert.DoesNotContain("Garcia", await PrintedNarrativeAsync(copyId));
    }

    /// <summary>
    /// The screens show a preparer without <c>records.pseudonym</c> John Garcia's whole name and mask the surname by itself, as the copy does: they
    /// may include the text.
    /// </summary>
    [Fact]
    public async Task A_preparer_who_may_not_see_the_victims_name_can_include_a_text_with_somebody_elses()
    {
        var report = await SharedAsync(("Garcia", "Maria"), ("Garcia", "John"), "John Garcia struck Maria Garcia twice. Ms. Garcia left.");
        var copyId = await CopyAsync(report);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym])));
        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: true);

        var narrative = Assert.Single(Of(await WorkbenchAsync(copyId), "narrative."));
        Assert.Contains("John Garcia struck", narrative.Value);
        await DecideAsync(copyId, [Include(narrative.Key, reviewed: true)]);

        narrative = Element(await WorkbenchAsync(copyId), narrative.Key);
        Assert.Equal(ReleaseCopies.Included, narrative.Decision);
        Assert.DoesNotContain(narrative.MandatorySpans, s => narrative.Value!.Substring(s.Start, s.Length) == "Garcia" && s.Start < 60);
        Assert.Contains("John Garcia struck [A.B.] twice.", Printed(narrative));
    }

    /// <summary>
    /// The screens mask the surname in "John E. Garcia" of John Edward Garcia, which the copy can keep once somebody who reads arrests includes the
    /// name of the person arrested: a preparer who does not read them may not include the text.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_masked_name_that_the_copy_could_still_give_is_not_included_by_a_preparer_who_may_not_see_it(bool readsArrests)
    {
        var report = await SharedAsync(("Garcia", "Maria"), ("Reyes", "Ana"), "John E. Garcia ran.");
        var arrestId = await ArrestAsync(report, Adult, "AR-26-REL42", "Garcia", "John");
        await using (var db = CreateDb())
            await db.Names.Where(n => n.FirstName == "John").ExecuteUpdateAsync(s => s.SetProperty(n => n.MiddleName, "Edward"));
        var copyId = await CopyAsync(report);
        var narrative = Assert.Single(Of(await WorkbenchAsync(copyId), "narrative.")).Key;
        Assert.Contains((await WorkbenchAsync(copyId)).Sections.SelectMany(s => s.Elements), e => e.Key == $"arrest.{arrestId}.person");
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym, .. readsArrests ? Array.Empty<string>() : [Permissions.ArrestRead]])));

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => DecideAsync(copyId, [Include(narrative, reviewed: true)]));
    }
}

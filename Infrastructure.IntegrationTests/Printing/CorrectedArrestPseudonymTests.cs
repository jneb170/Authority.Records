using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Nicknames.Commands.AddNickname;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// An arrest or a citation made of somebody else on the report and then corrected to a victim who has a pseudonym (roadmap 1.19, "Follow-up: an
/// arrest corrected to the victim"): its copy of the person is the other's, who is shown by their own name and never as the victim. Wherever the
/// two could be one person the copy counts as the victim's, as it did: a former name or a duplicate record of the victim's stays withheld.
/// </summary>
public sealed class CorrectedArrestPseudonymTests : MasterIndexHarness
{
    private static readonly DateTime VictimBorn = new(1980, 6, 1);
    private static readonly DateTime OtherBorn = new(1973, 11, 24);

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public CorrectedArrestPseudonymTests() => ActWith(Holder);

    private sealed record Report(Guid IncidentId, long RecordNumber, Guid VictimId);

    /// <summary>An incident with a victim, "A.B.", and a narrative.</summary>
    private async Task<Report> ReportAsync(string narrative, Guid? victim = null)
    {
        var victimId = victim ?? await CreateNameAsync("Pseudovictim", "Alma", VictimBorn);
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-CAP"));
        var involvement = await OnReportAsync(incidentId, victimId, "Victim");
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Report", narrative));
        await using var db = CreateDb();
        return new Report(incidentId, await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync(), victimId);
    }

    private async Task<Guid> OnReportAsync(Guid incidentId, Guid nameId, string role) =>
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, role)));

    /// <summary>An arrest or a citation made of <paramref name="mistaken"/> and then corrected to <paramref name="person"/>, the victim when null.</summary>
    private async Task<Guid> CorrectedAsync(Report report, Guid mistaken, string recordType = NameLinkRecordTypes.Arrest, Guid? person = null)
    {
        var on = DateTime.UtcNow.Date.AddDays(-1).AddHours(9);
        Guid id;
        await using var db = CreateDb();
        if (recordType == NameLinkRecordTypes.Arrest)
        {
            await Send(new CreateArrestCommand(mistaken, on, [report.RecordNumber], $"AR-{report.RecordNumber}"));
            id = await db.Arrests.Where(a => a.NameId == mistaken).Select(a => a.Id).SingleAsync();
        }
        else
        {
            var number = await Send(new CreateCitationCommand("Disorderly conduct", on, [report.RecordNumber], $"CT-{report.RecordNumber}", DefendantNameId: mistaken));
            id = await db.Citations.Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
        }
        await Send(new RelinkNameRecordCommand(recordType, id, mistaken, person ?? report.VictimId, "Entered on the wrong person."));
        return id;
    }

    private async Task<string> NarrativeAsync(Guid incidentId) =>
        Assert.IsType<ReportText>(Assert.Single((await Send(new PrintIncidentReportCommand(incidentId)))
            .Sections.Single(s => s.Code == PrintSections.Narratives).Blocks)).Body;

    private static string Printed(RecordReport report) => string.Join("\n", RecordPrintFlowTests.AllText(report));

    private static string Text(CsvExport export) => Encoding.UTF8.GetString(export.Content, 3, export.Content.Length - 3);

    /// <summary>The likeliest mistake: the arrest was entered on somebody else on the same report.</summary>
    [Theory]
    [InlineData(NameLinkRecordTypes.Arrest)]
    [InlineData(NameLinkRecordTypes.Citation)]
    public async Task Whoever_was_arrested_or_cited_by_mistake_keeps_their_own_name_phone_and_date_of_birth_in_the_text(string recordType)
    {
        const string text = "Walt Elsewhere, born 11/24/1973, 512-555-0199, was taken for her. Elsewhere, Walt left; Elsewhere is no relation.";
        var report = await ReportAsync($"{text} Alma Pseudovictim, born 06/01/1980, called.");
        var suspect = await CreateNameAsync("Elsewhere", "Walt", OtherBorn, phone: "512-555-0199");
        await OnReportAsync(report.IncidentId, suspect, "Suspect");
        await CorrectedAsync(report, suspect, recordType);

        Assert.Equal($"{text} [A.B.], born {PseudonymText.Withheld}, called.", await NarrativeAsync(report.IncidentId));
    }

    /// <summary>The victim is on the report as a witness too, and was given another pseudonym there. Every output has the one recorded first, or one person would be printed as two.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_victim_with_two_pseudonyms_on_a_report_is_printed_under_the_one_recorded_first(bool isTheOther)
    {
        var report = await ReportAsync("Alma Pseudovictim called.");
        var involvement = await OnReportAsync(report.IncidentId, report.VictimId, "Witness");
        await Send(new RecordVictimPseudonymCommand(involvement, "C.D.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await using (var db = CreateDb())
            await db.VictimPseudonyms.Where(p => p.Pseudonym == "C.D.")
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.RecordedAtUtc, p => isTheOther ? new DateTime(2026, 11, 1) : new DateTime(2099, 1, 1)));

        Assert.Equal(isTheOther ? "[C.D.] called." : "[A.B.] called.", await NarrativeAsync(report.IncidentId));
    }

    [Fact]
    public async Task A_suspect_whose_arrest_was_really_the_victims_is_shown_as_themselves_and_the_arrest_as_the_victims()
    {
        var report = await ReportAsync("Walt Elsewhere struck Alma Pseudovictim.");
        var suspect = await CreateNameAsync("Elsewhere", "Walt", OtherBorn);
        await OnReportAsync(report.IncidentId, suspect, "Suspect");
        var arrestId = await CorrectedAsync(report, suspect);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Arrest", "Alma Pseudovictim was arrested, not Walt Elsewhere."));

        var incident = await Send(new PrintIncidentReportCommand(report.IncidentId));
        var arrest = await Send(new PrintArrestReportCommand(arrestId));

        Assert.Equal("Walt Elsewhere struck [A.B.].", await NarrativeAsync(report.IncidentId));
        var row = Assert.IsType<ReportTable>(incident.Sections.Single(s => s.Code == PrintSections.Persons).Blocks[0]).Rows
            .Single(r => r[0]!.StartsWith("Suspect", StringComparison.Ordinal));
        Assert.StartsWith("Elsewhere, Walt", row[1]);
        Assert.Equal("11/24/1973", row[2]);
        var person = arrest.Sections[0].Blocks.OfType<ReportFields>().SelectMany(f => f.Fields).ToDictionary(f => f.Label, f => f.Value);
        Assert.Equal(("A.B. (pseudonym)", PseudonymSubstitution.WithheldCell), (person["Person"], person["Date of birth"]));
        Assert.Contains("[A.B.] was arrested, not Walt Elsewhere.", Printed(arrest));
        Assert.DoesNotContain("Pseudovictim", Printed(incident) + Printed(arrest), StringComparison.OrdinalIgnoreCase);

        // On the screens of a reader who may not see the victim's name, too.
        await Send(new RebuildReadModelsCommand());
        ActWith(NonHolder);
        var people = await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId));
        Assert.Equal(["A.B. (pseudonym)", "Elsewhere, Walt"], people.People.Select(p => p.Snapshot!.DisplayName).Order());
        Assert.Equal("Walt Elsewhere struck [A.B.].", Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, report.IncidentId))).Content);
        Assert.Equal("A.B. (pseudonym)", Assert.Single(await Send(new GetArrestsByIncidentQuery(report.IncidentId))).SuspectName);
    }

    /// <summary>Her husband was entered for her: the surname by itself could be hers, so it is withheld without the pseudonym and stays only in his whole name.</summary>
    [Fact]
    public async Task A_surname_they_share_is_withheld_by_itself_and_stays_in_the_others_whole_name()
    {
        var report = await ReportAsync("Walt Pseudovictim struck Alma Pseudovictim. Ms. Pseudovictim left; Walt stayed.");
        var husband = await CreateNameAsync("Pseudovictim", "Walt", OtherBorn);
        await OnReportAsync(report.IncidentId, husband, "Suspect");
        await CorrectedAsync(report, husband);

        Assert.Equal($"Walt Pseudovictim struck [A.B.]. Ms. {PseudonymText.Withheld} left; Walt stayed.", await NarrativeAsync(report.IncidentId));
    }

    /// <summary>The other person is a victim with a pseudonym of their own: the copy is theirs, and what only it holds of them is withheld as before.</summary>
    [Fact]
    public async Task A_copy_of_another_victim_with_a_pseudonym_is_theirs()
    {
        var report = await ReportAsync("Walt Elsewhere, born 11/24/1973, 512-555-0199, and Alma Pseudovictim were struck.");
        var other = await CreateNameAsync("Elsewhere", "Walt", OtherBorn, phone: "512-555-0199");
        await Send(new RecordVictimPseudonymCommand(await OnReportAsync(report.IncidentId, other, "Victim"), "C.D.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await CorrectedAsync(report, other);
        // Their record and the report say something else by now.
        await using (var db = CreateDb())
        {
            await db.Names.Where(n => n.Id == other).ExecuteUpdateAsync(n => n.SetProperty(x => x.DateOfBirth, new DateTime(1962, 8, 9)).SetProperty(x => x.PrimaryPhone, (string?)null));
            await db.NameInvolvements.Where(i => i.NameId == other).ExecuteUpdateAsync(i => i.SetProperty(x => x.Snapshot!.DateOfBirth, (DateTime?)null).SetProperty(x => x.Snapshot!.Phone, (string?)null));
        }

        Assert.Equal($"[C.D.], born {PseudonymText.Withheld}, {PseudonymText.Withheld}, and [A.B.] were struck.", await NarrativeAsync(report.IncidentId));
    }

    /// <summary>
    /// The record that the arrest was made of can be the victim's own, a second one that nobody has merged: whatever leaves that open keeps its name
    /// withheld as the victim's, though the report lists it as another person.
    /// </summary>
    [Theory]
    [InlineData("not on the report")]
    [InlineData("the same first name, another surname and date of birth")]
    [InlineData("her first name is the other's middle name")]
    [InlineData("an initial")]
    [InlineData("a nickname")]
    [InlineData("a first name that sounds the same")]
    [InlineData("a first name that sounds the same but for its first letter")]
    [InlineData("her first name is part of the other's")]
    [InlineData("a first name with a letter that A to Z do not have")]
    [InlineData("a first name nobody knew")]
    [InlineData("a surname for somebody nobody knew")]
    [InlineData("her first name is the other's surname")]
    [InlineData("the other's date of birth is unknown")]
    [InlineData("the victim's date of birth is unknown")]
    [InlineData("a slip of the keys in the date of birth")]
    [InlineData("the same social security number")]
    [InlineData("the same FBI number")]
    [InlineData("the victim's FBI number, typed on the arrest")]
    [InlineData("the FBI number of a record merged into the victim's")]
    [InlineData("the same local number")]
    [InlineData("the victim's state ID number on another arrest of the other's")]
    [InlineData("another arrest of the other's was made of a record like the victim's")]
    [InlineData("a middle name typed on the arrest")]
    [InlineData("the victim's date of birth on the other's entry")]
    [InlineData("the other's first name on another report's entry of the victim")]
    [InlineData("a field contact has the victim by the other's name")]
    [InlineData("merged since")]
    [InlineData("renamed since")]
    [InlineData("deleted since")]
    [InlineData("an unidentified person")]
    [InlineData("the victim is an unidentified person")]
    [InlineData("an alias of the victim's")]
    [InlineData("a second record of the same name, not told apart")]
    [InlineData("a third person like both of them")]
    [InlineData("a former name of another victim's")]
    [InlineData("another victim whom nobody has identified")]
    public async Task A_name_that_could_be_the_victims_own_stays_withheld_as_hers(string because)
    {
        string first = "Walt", last = "Elsewhere";
        string? middle = null, ssn = null, fbi = null;
        DateTime? born = OtherBorn;
        switch (because)
        {
            case "the same first name, another surname and date of birth": first = "Alma"; break;
            case "her first name is the other's middle name": middle = "Alma"; break;
            case "an initial": middle = "A."; break;
            case "a nickname": first = "Peg"; break;
            case "a first name that sounds the same": first = "Alima"; break;
            case "a first name that sounds the same but for its first letter": first = "Elma"; break;
            case "her first name is part of the other's": first = "Palma"; break;
            case "a first name with a letter that A to Z do not have": first = "\u0141ucja"; break;
            case "a first name nobody knew": first = "Fnu"; break;
            case "a surname for somebody nobody knew": last = "Doe"; break;
            case "her first name is the other's surname": last = "Alma"; break;
            case "the other's date of birth is unknown": born = null; break;
            case "a slip of the keys in the date of birth": born = new DateTime(1980, 1, 6); break;
            case "the same social security number": ssn = "123-45-6789"; break;
            case "the same FBI number" or "the victim's FBI number, typed on the arrest" or "the FBI number of a record merged into the victim's": fbi = "123456AB7"; break;
        }
        await Send(new AddNicknameCommand("Alma", "Peg"));
        var isOnMerged = because == "the FBI number of a record merged into the victim's";
        var victim = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn, fbi: isOnMerged ? null : fbi, ssn: ssn?.Replace("-", "", StringComparison.Ordinal));
        if (because == "an alias of the victim's")
            await Send(new SaveNameAliasCommand(victim, null, null, "Elsewhere", "Walt", null));
        if (isOnMerged)
            await Send(new MergeNamesCommand(victim, await CreateNameAsync("Formerly", "Alma", VictimBorn, fbi: fbi), [], "Same person: fingerprints match"));
        var report = await ReportAsync($"{first} {last}, 512-555-0199, is Alma Pseudovictim.", victim);
        var other = await NewNameAsync(last, first, middle, born, ssn, isOnMerged || because == "the same FBI number" ? fbi : null, isUnidentified: because == "an unidentified person");
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == other).ExecuteUpdateAsync(n => n.SetProperty(x => x.PrimaryPhone, "512-555-0199"));
        if (because != "not on the report")
            await OnReportAsync(report.IncidentId, other, "Suspect");
        var arrestId = await CorrectedAsync(report, other);
        await using (var db = CreateDb())
            switch (because)
            {
                case "merged since": await Send(new MergeNamesCommand(victim, other, [], "Same person: fingerprints match")); break;
                case "renamed since": await db.Names.Where(n => n.Id == other).ExecuteUpdateAsync(n => n.SetProperty(x => x.FirstName, "Someone")); break;
                case "the victim's date of birth is unknown":
                    await db.Names.Where(n => n.Id == victim).ExecuteUpdateAsync(n => n.SetProperty(x => x.DateOfBirth, (DateTime?)null));
                    await db.NameInvolvements.Where(i => i.NameId == victim).ExecuteUpdateAsync(i => i.SetProperty(x => x.Snapshot!.DateOfBirth, (DateTime?)null));
                    break;
                case "the victim's FBI number, typed on the arrest":
                    await db.ArrestNameSnapshots.Where(s => s.ArrestId == arrestId).ExecuteUpdateAsync(s => s.SetProperty(x => x.FbiNumber, "123456-AB7"));
                    break;
                case "deleted since": await db.Names.Where(n => n.Id == other).ExecuteUpdateAsync(n => n.SetProperty(x => x.IsDeleted, true)); break;
                case "the victim's state ID number on another arrest of the other's":
                    var earlier = await EarlierArrestAsync(other);
                    await Send(new SaveArrestTrackingCommand(arrestId, null, null, null, "05551234"));
                    await Send(new SaveArrestTrackingCommand(earlier, null, null, null, "TX05551234"));
                    break;
                case "another arrest of the other's was made of a record like the victim's":
                    var like = await CreateNameAsync("Maidenly", "Alma", VictimBorn);
                    await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, await EarlierArrestAsync(like), like, other, "Same person."));
                    break;
                case "a middle name typed on the arrest":
                    await db.ArrestNameSnapshots.Where(s => s.ArrestId == arrestId).ExecuteUpdateAsync(s => s.SetProperty(x => x.MiddleName, "Marisol"));
                    break;
                case "another victim whom nobody has identified":
                    var unknown = await NewNameAsync("Doe", "Jane", null, new DateTime(1951, 12, 30), null, null, isUnidentified: true);
                    await Send(new RecordVictimPseudonymCommand(await OnReportAsync(report.IncidentId, unknown, "Victim"), "C.D.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
                    break;
                case "the same local number":
                    await db.Names.Where(n => n.Id == victim).ExecuteUpdateAsync(n => n.SetProperty(x => x.LocalNumber, "L-7741"));
                    await db.Names.Where(n => n.Id == other).ExecuteUpdateAsync(n => n.SetProperty(x => x.LocalNumber, "L7741"));
                    break;
                case "the victim's date of birth on the other's entry":
                    await db.NameInvolvements.Where(i => i.NameId == other).ExecuteUpdateAsync(i => i.SetProperty(x => x.Snapshot!.DateOfBirth, VictimBorn));
                    break;
                case "the other's first name on another report's entry of the victim":
                    var elsewhere = await OnReportAsync(await CreateIncidentAsync(number: NextIncidentNumber("26-CAP")), victim, "Witness");
                    await db.NameInvolvements.Where(i => i.Id == elsewhere).ExecuteUpdateAsync(i => i.SetProperty(x => x.Snapshot!.FirstName, "Walt"));
                    break;
                case "a field contact has the victim by the other's name":
                    var named = TestFieldContacts.Named(await db.Names.AsNoTracking().SingleAsync(n => n.Id == other), UserA) with { NameId = victim };
                    db.FieldContacts.Add(TestFieldContacts.New(JurisdictionId, AgencyA, await CreateLocationAsync("Main St"), UserA, named));
                    await db.SaveChangesAsync();
                    break;
                case "the victim is an unidentified person":
                    await db.Names.Where(n => n.Id == victim).ExecuteUpdateAsync(n => n.SetProperty(x => x.IsUnidentified, true));
                    break;
                case "a third person like both of them":
                    var third = await NewNameAsync("Thirdly", "Waltraud", "Alma", new DateTime(1955, 12, 30), null, null, isUnidentified: false);
                    await OnReportAsync(report.IncidentId, third, "Witness");
                    await CorrectedAsync(report, third, NameLinkRecordTypes.Citation);
                    break;
                case "a former name of another victim's":
                    var second = await OnReportAsync(report.IncidentId, await CreateNameAsync("Secondly", "Rhea", born), "Victim");
                    await Send(new RecordVictimPseudonymCommand(second, "C.D.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
                    break;
                case "a second record of the same name, not told apart":
                    await CorrectedAsync(report, await CreateNameAsync("Elsewhere", "Walt"), NameLinkRecordTypes.Citation);
                    break;
            }

        // The phone is on the copy and the other's record only: withheld while the copy counts as hers, even where the name is hers by another record too.
        Assert.Equal($"[A.B.], {PseudonymText.Withheld}, is [A.B.].", await NarrativeAsync(report.IncidentId));
        Assert.Contains("A.B. (pseudonym)", Printed(await Send(new PrintArrestReportCommand(arrestId))));
    }

    /// <summary>An arrest a month ago, on no report.</summary>
    private async Task<Guid> EarlierArrestAsync(Guid person)
    {
        await Send(new CreateArrestCommand(person, DateTime.UtcNow.Date.AddDays(-30).AddHours(9), [], "AR-EARLIER"));
        await using var db = CreateDb();
        return await db.Arrests.Where(a => a.NameId == person).Select(a => a.Id).SingleAsync();
    }

    /// <summary>
    /// The arrest was made of the suspect's record, and what the arrestee said was typed on it before it was corrected: that is the victim's, whose own
    /// record does not have it, though the date of birth was put on the suspect's record from the arrest.
    /// </summary>
    [Fact]
    public async Task What_was_typed_on_the_arrest_before_the_correction_stays_withheld_as_the_victims()
    {
        var report = await ReportAsync("Walt Elsewhere, born 11/24/1973, 512-555-0199, struck her. She is at 512-555-0777, born 03/04/1981.");
        var suspect = await CreateNameAsync("Elsewhere", "Walt", OtherBorn, phone: "512-555-0199");
        await OnReportAsync(report.IncidentId, suspect, "Suspect");
        var arrestId = await CorrectedAsync(report, suspect);
        await using (var db = CreateDb())
            await db.ArrestNameSnapshots.Where(s => s.ArrestId == arrestId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.DateOfBirth, new DateTime(1981, 3, 4)).SetProperty(x => x.OtherPhone, "512-555-0777"));
        await Send(new SaveNameAdditionalDateOfBirthCommand(suspect, null, new DateTime(1981, 3, 4), InvolvementOwnerTypes.Arrest, arrestId));

        Assert.Equal($"Walt Elsewhere, born 11/24/1973, 512-555-0199, struck her. She is at {PseudonymText.Withheld}, born {PseudonymText.Withheld}.",
            await NarrativeAsync(report.IncidentId));
    }

    /// <summary>
    /// Nobody recorded when the victim was born, so nothing tells her from a witness who can be her second record; and not the date of birth of a stranger
    /// whose arrest was corrected to her either.
    /// </summary>
    [Fact]
    public async Task A_victim_with_no_date_of_birth_takes_none_from_a_corrected_copy()
    {
        var report = await ReportAsync("Rosa Maidenly is Alma Pseudovictim now; Walt Elsewhere left.", await CreateNameAsync("Pseudovictim", "Alma"));
        var second = await CreateNameAsync("Maidenly", "Rosa", new DateTime(1979, 3, 9));
        await OnReportAsync(report.IncidentId, second, "Witness");
        await CorrectedAsync(report, await CreateNameAsync("Elsewhere", "Walt", OtherBorn));
        await CorrectedAsync(report, second, NameLinkRecordTypes.Citation);

        Assert.Equal("[A.B.] is [A.B.] now; [A.B.] left.", await NarrativeAsync(report.IncidentId));
    }

    /// <summary>The same for a first name: where hers is not known ("FNU"), one from a copy made of somebody else tells nobody from her.</summary>
    [Fact]
    public async Task A_victim_with_no_first_name_takes_none_from_a_corrected_copy()
    {
        var report = await ReportAsync("Rosa Maidenly is Pseudovictim now; Walt Elsewhere left.", await CreateNameAsync("Pseudovictim", "FNU", VictimBorn));
        var second = await CreateNameAsync("Maidenly", "Rosa", new DateTime(1979, 3, 9));
        await OnReportAsync(report.IncidentId, second, "Witness");
        await CorrectedAsync(report, await CreateNameAsync("Elsewhere", "Walt", OtherBorn));
        await CorrectedAsync(report, second, NameLinkRecordTypes.Citation);

        Assert.Equal("[A.B.] is [A.B.] now; [A.B.] left.", await NarrativeAsync(report.IncidentId));
    }

    /// <summary>He was arrested in her place on two reports, and both arrests were corrected: what the one copied of him says nothing of her on the other.</summary>
    [Fact]
    public async Task Somebody_arrested_by_mistake_on_two_reports_is_shown_on_both()
    {
        var victim = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn);
        var suspect = await CreateNameAsync("Elsewhere", "Walt", OtherBorn);
        var reports = new List<Report>();
        for (var i = 0; i < 2; i++)
        {
            var report = await ReportAsync("Walt Elsewhere struck Alma Pseudovictim.", victim);
            await OnReportAsync(report.IncidentId, suspect, "Suspect");
            await CorrectedAsync(report, suspect);
            reports.Add(report);
        }

        foreach (var report in reports)
            Assert.Equal("Walt Elsewhere struck [A.B.].", await NarrativeAsync(report.IncidentId));
    }

    /// <summary>
    /// The report has the other person only by an arrest of their own; one that is held for a court order, sealed or taken off the report, though it is the
    /// arrest's first report still, does not say that it has them.
    /// </summary>
    [Theory]
    [InlineData("standing", "Walt Elsewhere struck [A.B.].")]
    [InlineData("held", "[A.B.] struck [A.B.].")]
    [InlineData("sealed", "[A.B.] struck [A.B.].")]
    [InlineData("taken off", "[A.B.] struck [A.B.].")]
    public async Task Somebody_the_report_has_by_their_own_arrest_alone_is_shown_while_it_stands(string arrest, string printed)
    {
        var report = await ReportAsync("Walt Elsewhere struck Alma Pseudovictim.");
        var suspect = await CreateNameAsync("Elsewhere", "Walt", OtherBorn);
        await CorrectedAsync(report, suspect);
        await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-1).AddHours(11), [report.RecordNumber], "AR-OWN", PrimaryIncidentId: report.IncidentId));
        await using (var db = CreateDb())
        {
            var own = await db.Arrests.Where(a => a.NameId == suspect).Select(a => a.Id).SingleAsync();
            if (arrest == "held")
                await HoldForCourtOrderAsync(CourtOrders.ArrestRecord, own);
            else if (arrest == "sealed")
                await SealAsync(CourtOrders.ArrestRecord, own);
            else if (arrest == "taken off")
                await Send(new UnlinkArrestFromIncidentCommand(own, report.IncidentId));
        }

        Assert.Equal(printed, await NarrativeAsync(report.IncidentId));
    }

    private async Task<Guid> NewNameAsync(string last, string first, string? middle, DateTime? born, string? ssn, string? fbi, bool isUnidentified)
    {
        var number = (await CreateNamePastDuplicateCheckAsync(new CreateNameCommand(NameTypes.Person, last, first, middle, null, null, born, null, null, null, null, null, null,
            null, null, fbi, null, ssn, false, null, IsUnidentified: isUnidentified))).RecordNumber;
        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
    }

    /// <summary>
    /// The victim by every name she has had, beside an arrest corrected to her: her alias, the name of a record merged into hers, and the surname
    /// that only an unmerged duplicate has, which the report lists too. Each stays withheld on every print, list and screen that the pseudonym reaches.
    /// </summary>
    [Fact]
    public async Task The_victims_former_names_and_the_names_of_her_other_records_stay_withheld_in_every_output()
    {
        const string all = "Alma Pseudovictim, once Alma Maidenly, was Alma Formerly when Alma Doublet was entered. Walt Elsewhere was taken for her.";
        const string shown = "[A.B.], once [A.B.], was [A.B.] when [A.B.] was entered. Walt Elsewhere was taken for her.";
        var victim = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn);
        await Send(new SaveNameAliasCommand(victim, null, null, "Maidenly", "Alma", null));
        var merged = await CreateNameAsync("Formerly", "Alma", VictimBorn);
        var duplicate = await CreateNameAsync("Doublet", "Alma", VictimBorn);
        var report = await ReportAsync(all, victim);
        var citationId = await CorrectedAsync(report, duplicate, NameLinkRecordTypes.Citation);
        await Send(new MergeNamesCommand(victim, merged, [], "Same person: fingerprints match"));
        var suspect = await CreateNameAsync("Elsewhere", "Walt", OtherBorn);
        await OnReportAsync(report.IncidentId, suspect, "Suspect");
        var arrestId = await CorrectedAsync(report, suspect);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Arrest", all));
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == report.IncidentId).ExecuteUpdateAsync(i => i.SetProperty(x => x.Description, all));
        await Send(new RebuildReadModelsCommand());
        var caseId = await Send(new OpenCaseCommand(report.IncidentId));

        void AssertWithheld(string output)
        {
            Assert.Contains(shown, output);
            foreach (var name in new[] { "Pseudovictim", "Maidenly", "Formerly", "Doublet" })
                Assert.DoesNotContain(name, output, StringComparison.OrdinalIgnoreCase);
        }

        AssertWithheld(Printed(await Send(new PrintIncidentReportCommand(report.IncidentId))));
        AssertWithheld(Printed(await Send(new PrintArrestReportCommand(arrestId))));
        AssertWithheld(Printed(await Send(new PrintCaseReportCommand(caseId))));
        AssertWithheld(Text(await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery()))));
        AssertWithheld(Text(await Send(new ExportCaseListCommand(new GetCasesQuery(CaseQueue.Open)))));
        var arrests = Text(await Send(new ExportArrestListCommand(new GetArrestsPageQuery())));
        Assert.Contains("A.B. (pseudonym)", arrests);
        Assert.DoesNotContain("Pseudovictim", arrests);

        await using (var db = CreateDb())
        {
            var day = new DateOnly(2026, 11, 2);
            var given = await DailyActivityPseudonyms.ApplyAsync(db, Provider.CreateScope().ServiceProvider.GetRequiredService<ICurrentUserContext>(), new DailyActivityDto(day, null, null, DateTime.UtcNow, false, [],
                [new DailyArrestRow(arrestId, 1, "AR-1", day, null, "Elsewhere, Walt", null, "Open", false)],
                [new DailyCitationRow(citationId, 1, "CT-1", day, null, all)], null, null, [], [], []), CancellationToken.None);
            Assert.Equal("A.B. (pseudonym)", Assert.Single(given.Arrests!).Arrestee);
            AssertWithheld(Assert.Single(given.Citations!).Description);
        }

        ActWith(NonHolder);
        AssertWithheld((await Send(new GetIncidentByIdQuery(report.IncidentId)))!.Details.Description!);
        AssertWithheld(Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, report.IncidentId))).Content);
        AssertWithheld(Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, arrestId))).Content);
        Assert.Equal("A.B. (pseudonym)", Assert.Single(await Send(new GetArrestsByIncidentQuery(report.IncidentId))).SuspectName);
        var people = await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId));
        Assert.Equal(["A.B. (pseudonym)", "Elsewhere, Walt"], people.People.Select(p => p.Snapshot!.DisplayName).Order());
    }
}

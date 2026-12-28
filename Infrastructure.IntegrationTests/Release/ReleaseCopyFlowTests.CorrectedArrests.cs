using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// An arrest or a citation made of somebody else on the report and corrected to a victim who has a pseudonym (roadmap 1.19, "Follow-up: an arrest corrected to
/// the victim"): a release copy does not write the other person as the victim. Whatever could be a name of the victim's own is withheld as it was.
/// </summary>
public sealed partial class ReleaseCopyFlowTests
{
    private static readonly DateTime OtherBorn = new(1973, 11, 24);

    /// <summary>A report with a victim (Alma Pseudovictim, "A.B.") and whoever else, and a narrative.</summary>
    private async Task<Report> VictimReportAsync(string text, params (string Last, string First, DateTime? Dob, string Role)[] others)
    {
        var report = await ReportAsync([("Pseudovictim", "Alma", Adult, "Victim"), .. others]);
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", text));
        return report;
    }

    /// <summary>An arrest or a citation on the report, made of <paramref name="mistaken"/> and then corrected to the victim.</summary>
    private async Task CorrectToVictimAsync(Report report, Guid mistaken, string recordType = NameLinkRecordTypes.Arrest)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.Where(i => i.Id == report.IncidentId).Select(i => i.RecordNumber).SingleAsync();
        var on = DateTime.UtcNow.Date.AddDays(-2).AddHours(10);
        Guid id;
        if (recordType == NameLinkRecordTypes.Arrest)
        {
            await Send(new CreateArrestCommand(mistaken, on, [incident], $"AR-{incident}"));
            id = await db.Arrests.Where(a => a.NameId == mistaken).Select(a => a.Id).SingleAsync();
        }
        else
        {
            var number = await Send(new CreateCitationCommand("Disorderly conduct", on, [incident], $"CT-{incident}", DefendantNameId: mistaken));
            id = await db.Citations.Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
        }
        await Send(new RelinkNameRecordCommand(recordType, id, mistaken, await NameOfAsync(report.People[0]), "Entered on the wrong person."));
    }

    /// <summary>The suspect was taken for the victim on the arrest: where the copy gives his name, the text keeps it.</summary>
    [Theory]
    [InlineData(NameLinkRecordTypes.Arrest)]
    [InlineData(NameLinkRecordTypes.Citation)]
    public async Task A_suspect_first_arrested_or_cited_in_the_victims_place_is_not_written_as_the_victim(string recordType)
    {
        var report = await VictimReportAsync("Walt Elsewhere struck Alma Pseudovictim twice. Elsewhere left; Alma called.", ("Elsewhere", "Walt", OtherBorn, "Suspect"));
        await CorrectToVictimAsync(report, await NameOfAsync(report.People[1]), recordType);
        var copyId = await CopyAsync(report);

        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: true);

        Assert.Equal("Walt Elsewhere struck [A.B.] twice. Elsewhere left; [A.B.] called.", await PrintedNarrativeAsync(copyId));
    }

    /// <summary>The two share a surname: by itself it could be hers, so it is withheld without the pseudonym.</summary>
    [Fact]
    public async Task A_surname_shared_with_the_person_first_arrested_is_withheld_without_the_pseudonym()
    {
        var report = await VictimReportAsync("Walt Pseudovictim, born 11/24/1973, struck Alma Pseudovictim twice. Ms. Pseudovictim called.", ("Pseudovictim", "Walt", OtherBorn, "Suspect"));
        await CorrectToVictimAsync(report, await NameOfAsync(report.People[1]));
        var copyId = await CopyAsync(report);
        Assert.StartsWith("Walt [?], born 11/24/1973, struck [A.B.] twice.", await PrintedNarrativeAsync(copyId));

        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: true);

        Assert.Equal("Walt Pseudovictim, born 11/24/1973, struck [A.B.] twice. Ms. [?] called.", await PrintedNarrativeAsync(copyId));
    }

    /// <summary>He is a child, or a victim with a pseudonym of his own: the copy is his, and stays withheld as his.</summary>
    [Theory]
    [InlineData(false, "[?] and [A.B.] fell twice.")]
    [InlineData(true, "[C.D.] and [A.B.] fell twice.")]
    public async Task A_copy_of_somebody_else_who_is_protected_is_withheld_as_theirs(bool hasPseudonym, string printed)
    {
        var report = await VictimReportAsync("Walt Elsewhere and Alma Pseudovictim fell twice.", ("Elsewhere", "Walt", hasPseudonym ? OtherBorn : YearsAgo(9), "Victim"));
        if (hasPseudonym)
            await Send(new RecordVictimPseudonymCommand(report.People[1], "C.D.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await CorrectToVictimAsync(report, await NameOfAsync(report.People[1]), NameLinkRecordTypes.Citation);
        if (!hasPseudonym)
            await using (var db = CreateDb())
                await db.CitationNameSnapshots.Where(s => s.LastOrBusinessName == "Elsewhere").ExecuteUpdateAsync(s => s.SetProperty(x => x.DateOfBirth, OtherBorn));

        Assert.Equal(printed, await PrintedNarrativeAsync(await CopyAsync(report)));
    }

    /// <summary>
    /// What was typed on the arrest before the correction can be the victim's, whose own record does not have it: the phone, the date of birth and the
    /// address stay withheld, and what the suspect's own record has does not.
    /// </summary>
    [Fact]
    public async Task What_was_typed_on_the_arrest_before_the_correction_stays_withheld()
    {
        var report = await VictimReportAsync("Walt Elsewhere, born 11/24/1973, struck her. She is at 4418 Larkspur Ln, 512-555-0777, born 03/04/1981.",
            ("Elsewhere", "Walt", OtherBorn, "Suspect"));
        await CorrectToVictimAsync(report, await NameOfAsync(report.People[1]));
        await using (var db = CreateDb())
            await db.ArrestNameSnapshots.Where(s => s.LastOrBusinessName == "Elsewhere").ExecuteUpdateAsync(s => s.SetProperty(x => x.DateOfBirth, new DateTime(1981, 3, 4))
                .SetProperty(x => x.OtherPhone, "512-555-0777").SetProperty(x => x.PrimaryLocationAddress, "4418 Larkspur Ln, Austin, TX"));
        var copyId = await CopyAsync(report);
        await DecideNameAsync(copyId, $"person.{report.People[1]}.name", include: true);

        Assert.Equal("Walt Elsewhere, born 11/24/1973, struck her. She is at [?], [?], born [?].", await PrintedNarrativeAsync(copyId));
    }

    /// <summary>Another arrest of the suspect is held for a court order, so nobody may be told of him: the copy is not taken for his, and everything in it stays withheld.</summary>
    [Fact]
    public async Task A_copy_of_somebody_whose_own_arrest_is_held_for_a_court_order_stays_withheld()
    {
        var report = await VictimReportAsync("Walt Elsewhere, born 11/24/1973, 512-555-0199, struck her.", ("Elsewhere", "Walt", OtherBorn, "Suspect"));
        var suspect = await NameOfAsync(report.People[1]);
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == suspect).ExecuteUpdateAsync(n => n.SetProperty(x => x.PrimaryPhone, "512-555-0199"));
        await CorrectToVictimAsync(report, suspect);
        var incident = await db.Incidents.Where(i => i.Id == report.IncidentId).Select(i => i.RecordNumber).SingleAsync();
        await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-2).AddHours(11), [incident], "AR-26-OWN"));
        await HoldForCourtOrderAsync(CourtOrders.ArrestRecord, await db.Arrests.Where(a => a.NameId == suspect).Select(a => a.Id).SingleAsync());

        var printed = await PrintedNarrativeAsync(await CopyAsync(report));

        Assert.EndsWith(", born [?], [?], struck her.", printed);
        Assert.DoesNotContain("Elsewhere", printed);
    }

    /// <summary>The second record is on the arrest as another person, and not on the report: the report does not have anybody of that name.</summary>
    [Fact]
    public async Task Somebody_only_listed_on_the_arrest_is_not_somebody_the_report_has()
    {
        var report = await VictimReportAsync("Walta Maidenly is Alma Pseudovictim now. Ms. Maidenly called.");
        var second = await CreateNameAsync("Maidenly", "Walta", OtherBorn);
        await CorrectToVictimAsync(report, second);
        await using var db = CreateDb();
        var arrestId = await db.Arrests.Select(a => a.Id).SingleAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, arrestId, second, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));

        Assert.Equal("[A.B.] is [A.B.] now. Ms. [A.B.] called.", await PrintedNarrativeAsync(await CopyAsync(report)));
    }

    /// <summary>Her entry on the report was first made of the other person too, and has been taken off: the report itself says she went by that name.</summary>
    [Fact]
    public async Task A_name_an_entry_of_hers_had_before_it_was_taken_off_stays_withheld_as_hers()
    {
        var report = await VictimReportAsync("Walta Maidenly is Alma Pseudovictim now. Ms. Maidenly called.", ("Maidenly", "Walta", OtherBorn, "Suspect"));
        await CorrectToVictimAsync(report, await NameOfAsync(report.People[1]));
        await using var db = CreateDb();
        var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, await NameOfAsync(report.People[0]),
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await db.NameInvolvements.Where(i => i.Id == entry).ExecuteUpdateAsync(i => i.SetProperty(x => x.Snapshot!.FirstName, "Walta")
            .SetProperty(x => x.Snapshot!.LastOrBusinessName, "Maidenly").SetProperty(x => x.UnlinkedAtUtc, DateTime.UtcNow));

        Assert.Equal("[A.B.] is [A.B.] now. Ms. [A.B.] called.", await PrintedNarrativeAsync(await CopyAsync(report)));
    }

    /// <summary>
    /// The arrest was made of a second record of hers, which nobody has merged: under a former surname, on the report as another person or not, or
    /// under a name of which nobody can say whose it is.
    /// </summary>
    [Theory]
    [InlineData("Alma", "1980-06-01", true)]
    [InlineData("Alma", "1973-11-24", true)]
    [InlineData("Alma", "1973-11-24", false)]
    [InlineData("Walta", null, false)]
    [InlineData("Walta", "1973-11-24", false)]
    public async Task A_name_that_could_be_the_victims_own_stays_withheld_as_hers(string first, string? born, bool isOnReport)
    {
        DateTime? on = born is null ? null : DateTime.ParseExact(born, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var report = await VictimReportAsync($"{first} Maidenly is Alma Pseudovictim now. Ms. Maidenly called.",
            isOnReport ? [("Maidenly", first, on, "Suspect")] : []);
        await CorrectToVictimAsync(report, isOnReport ? await NameOfAsync(report.People[1]) : await CreateNameAsync("Maidenly", first, on));

        Assert.Equal("[A.B.] is [A.B.] now. Ms. [A.B.] called.", await PrintedNarrativeAsync(await CopyAsync(report)));
    }
}

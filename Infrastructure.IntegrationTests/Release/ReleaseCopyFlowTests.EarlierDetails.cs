using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// What the records of somebody whom a copy protects said of them before (roadmap 1.29, D17): an old narrative has the name, the phone, the address and the
/// date of birth as they were when it was typed.
/// </summary>
public sealed partial class ReleaseCopyFlowTests
{
    /// <summary>A report whose first person was on file as <paramref name="before"/> and reads Alma Pseudovictim now, with whoever else, and a narrative.</summary>
    private async Task<Report> FormerlyAsync(
        (string Last, string First, DateTime? Dob) before, string text, string? pseudonym = "A.B.", DateTime? born = null, bool isBornKnown = true,
        params (string Last, string First, DateTime? Dob, string Role)[] others)
    {
        var victim = await CreateNameAsync(before.Last, before.First, before.Dob);
        await EditNameAsync(victim, c => c with { LastOrBusinessName = "Pseudovictim", FirstName = "Alma", DateOfBirth = isBornKnown ? born ?? Adult : null });
        var report = await ReportAsync(others);
        var entry = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, report.IncidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        if (pseudonym is not null)
            await Send(new RecordVictimPseudonymCommand(entry, pseudonym, VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", text));
        return report with { People = [entry, .. report.People] };
    }

    /// <summary>The narrative as a copy prints it that gives the names of everybody else.</summary>
    private async Task<string> PrintedWithOthersAsync(Report report)
    {
        var copyId = await CopyAsync(report);
        foreach (var other in report.People.Skip(1))
            await DecideNameAsync(copyId, $"person.{other}.name", include: true);
        return await PrintedNarrativeAsync(copyId);
    }

    /// <summary>A victim under a pseudonym, and a child, who has none.</summary>
    [Theory]
    [InlineData("A.B.", "[A.B.]")]
    [InlineData(null, "[?]")]
    public async Task A_former_name_phone_birth_date_and_address_are_withheld(string? pseudonym, string shown)
    {
        var (first, second) = (await CreateLocationAsync("Marigold St"), await CreateLocationAsync("Juniper Ave"));
        var report = await FormerlyAsync(("Formerlast", "Berta", new DateTime(1979, 3, 2)),
            "Berta Formerlast, born 3/2/1979, called 512-555-0147 from 100 Marigold St; Ms. Formerlast left 100 Marygold St for 100 Juniper Ave; FORMERLAST, BERTA signed, and Pseudovictim, Alma too.",
            pseudonym, born: pseudonym is null ? YearsAgo(12) : null);
        var victim = await NameOfAsync(report.People[0]);
        await EditNameAsync(victim, c => c with { PrimaryPhone = "512-555-0147", PrimaryLocationId = first });
        await EditNameAsync(victim, c => c with { PrimaryPhone = "512-555-0199", PrimaryLocationId = second });
        // The record of the place is corrected since: the words of the day still say where they lived.
        await using (var db = CreateDb())
            await db.Locations.Where(l => l.Id == first).ExecuteUpdateAsync(s => s.SetProperty(l => l.StreetAddress, "Marygold St"));

        Assert.Equal($"{shown}, born [?], called [?] from [?]; Ms. {shown} left [?] for [?]; {shown}, {shown} signed, and {shown}, {shown} too.",
            await PrintedNarrativeAsync(await CopyAsync(report)));
    }

    [Fact]
    public async Task A_report_at_a_former_home_does_not_say_where_it_was()
    {
        var (first, second) = (await CreateLocationAsync("Marigold St"), await CreateLocationAsync("Juniper Ave"));
        var report = await FormerlyAsync(("Formerlast", "Berta", Adult), "Nothing.");
        var victim = await NameOfAsync(report.People[0]);
        await EditNameAsync(victim, c => c with { PrimaryLocationId = first });
        await EditNameAsync(victim, c => c with { PrimaryLocationId = second });
        await SetIncidentLocationAsync(report.IncidentId, first);

        var location = Element(await WorkbenchAsync(await CopyAsync(report)), "incident.location");

        Assert.Equal((null, "The incident location is a protected person's recorded address."), (location.Value, location.ProtectionNote));
    }

    /// <summary>After a divorce: the former surname is the suspect's too. By itself it can be either's, and his name stays where the copy gives it.</summary>
    [Theory]
    [InlineData("John Garcia struck Maria Garcia twice. Ms. Garcia left.", "John Garcia struck [A.B.] twice. Ms. [?] left.")]
    [InlineData("Garcia, Maria ran from John Garcia. Maria called.", "[A.B.] ran from John Garcia. [A.B.] called.")]
    public async Task A_former_surname_that_the_suspect_has_is_withheld_without_the_pseudonym(string text, string printed)
    {
        var report = await FormerlyAsync(("Garcia", "Maria", Adult), text, others: ("Garcia", "John", OtherBorn, "Suspect"));

        Assert.Equal(printed, await PrintedWithOthersAsync(report));
    }

    /// <summary>
    /// The suspect was typed on the victim's record by mistake, his name alone or with his date of birth, and it was corrected, or the date taken off. The pseudonym in place
    /// of his name would say that the victim did it.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task The_suspect_once_typed_on_the_victims_record_is_not_written_as_the_victim(bool withBirth, bool isBornKnown)
    {
        var report = await FormerlyAsync(("Elsewhere", "Walt", withBirth ? OtherBorn : Adult), "Walt Elsewhere struck Alma Pseudovictim twice. Elsewhere, Walt left.",
            isBornKnown: isBornKnown, others: ("Elsewhere", "Walt", OtherBorn, "Suspect"));

        Assert.Equal("[?] struck [A.B.] twice. [?] left.", await PrintedWithOthersAsync(report));
    }

    /// <summary>The victim's record had another middle name, or the surname alone of two: a text by either spelling can be about the suspect.</summary>
    [Theory]
    [InlineData("Elsewhere", "Walt Allen", "Elsewhere", "Walt Allen Elsewhere struck Alma Pseudovictim twice. Allen left.", "[?] struck [A.B.] twice. [?] left.")]
    [InlineData("Elsewhere", "Walt", "Elsewhere Lopez", "Walt Elsewhere struck Alma Pseudovictim twice. Walt left.", "[?] struck [A.B.] twice. [?] left.")]
    [InlineData("Walt", "Elsewhere", "Elsewhere", "Elsewhere Walt struck Alma Pseudovictim twice. Walt left.", "[?] struck [A.B.] twice. [?] left.")]
    public async Task A_former_name_that_can_be_the_suspects_by_another_spelling_is_withheld_without_the_pseudonym(
        string formerLast, string formerFirst, string last, string text, string printed)
    {
        var report = await FormerlyAsync((formerLast, formerFirst, OtherBorn), text, others: (last, "Walt", OtherBorn, "Suspect"));

        Assert.Equal(printed, await PrintedNarrativeAsync(await CopyAsync(report)));
    }

    /// <summary>
    /// A second record nobody merged, under the name they had: it can be them, or somebody else who was typed on their record by mistake. Either way the name is withheld, and the
    /// pseudonym does not stand for it.
    /// </summary>
    [Theory]
    [InlineData(1980)]
    [InlineData(null)]
    [InlineData(1991)]
    public async Task A_name_that_a_second_record_has_too_is_withheld_without_the_pseudonym(int? bornIn)
    {
        var report = await FormerlyAsync(("Formerlast", "Berta", Adult), "Ms. Formerlast ran. Berta Formerlast fell.",
            others: ("Formerlast", "Berta", bornIn is { } year ? new DateTime(year, Adult.Month, Adult.Day) : null, "Witness"));

        Assert.Equal("Ms. [?] ran. [?] fell.", await PrintedNarrativeAsync(await CopyAsync(report)));
    }

    /// <summary>And where the copy gives the second record's name on a line of its own: a name that can be the victim's stays in no text.</summary>
    [Theory]
    [InlineData("Formerlast", "Berta", 1980)]
    [InlineData("Pseudovictim", "Alma", 1979)]
    public async Task A_name_that_can_be_the_victims_is_withheld_where_the_copy_names_the_second_record(string last, string first, int bornIn)
    {
        var victim = await CreateNameAsync("Formerlast", "Berta", new DateTime(1979, 3, 2));
        await EditNameAsync(victim, c => c with { LastOrBusinessName = "Pseudovictim", FirstName = "Alma", DateOfBirth = Adult });
        var report = await ReportAsync((last, first, bornIn == 1980 ? Adult : new DateTime(1979, 3, 2), "Witness"));
        var entry = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, report.IncidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(entry, "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", $"{first} {last} fell."));

        Assert.DoesNotContain(last, await PrintedWithOthersAsync(report with { People = [entry, .. report.People] }), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A word that says of nobody who they are stands in every text.</summary>
    [Fact]
    public async Task A_former_name_that_is_a_word_for_anybody_is_found_whole()
    {
        var report = await FormerlyAsync(("Child", "Lydia", Adult), "Lydia Child came. Child, Lydia sat down. A child cried.");

        Assert.Equal("[A.B.] came. [A.B.] sat down. A child cried.", await PrintedNarrativeAsync(await CopyAsync(report)));
    }

    /// <summary>
    /// The victim was arrested too, and was once entered with a date of birth that would make them a child. It is withheld in the text, and no age comes from it: the copy is
    /// not refused, nobody is asked, and a search for a court order does not take the arrest for a juvenile's.
    /// </summary>
    [Fact]
    public async Task A_birth_date_once_typed_as_a_childs_makes_no_adult_a_juvenile()
    {
        var typed = YearsAgo(11);
        var report = await FormerlyAsync(("Pseudovictim", "Alma", typed), $"Alma Pseudovictim, born {typed:M/d/yyyy}, was arrested.");
        var victim = await NameOfAsync(report.People[0]);
        long incident;
        await using (var db = CreateDb())
            incident = await db.Incidents.Where(i => i.Id == report.IncidentId).Select(i => i.RecordNumber).SingleAsync();
        await Send(new CreateArrestCommand(victim, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), [incident], "AR-26-TYPED"));

        var copy = await WorkbenchAsync(await CopyAsync(report));

        Assert.Equal((null, 0), (copy.Refusal, copy.RequiredConfirmations.Count));
        Assert.Equal("[A.B.], born [?], was arrested.", Printed(Assert.Single(Of(copy, "narrative."))));

        var order = await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, "County Court at Law No. 9", "CR-2025-00417-EXP", "Example", null, null, "Alma Pseudovictim", DateOnly.FromDateTime(Adult), null,
            ReceivedOn: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-4)), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail));
        var found = (await Send(new GetCourtOrderCandidatesQuery(order.Id)))!.Candidates.Where(c => c.RecordType == CourtOrders.ArrestRecord);
        Assert.False(Assert.Single(found).Juvenile);
    }
}

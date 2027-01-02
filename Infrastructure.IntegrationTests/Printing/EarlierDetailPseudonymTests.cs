using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// What a protected victim's records said of them before is protected as what they say now (roadmap 1.29, D17): an old narrative has the name, the phone
/// and the address as they were when it was typed, and nobody kept the former name as an alias.
/// </summary>
public sealed class EarlierDetailPseudonymTests : MasterIndexHarness
{
    private static readonly DateTime Born = new(1980, 6, 1);
    private static readonly DateTime SuspectBorn = new(1985, 1, 9);

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public EarlierDetailPseudonymTests() => ActWith(Holder);

    /// <summary>A report with the victim Alma Pseudovictim, who is protected as "A.B.", and the suspect Dale Suspectson, both as their records read now.</summary>
    private async Task<(Guid Incident, Guid Suspect)> ReportAsync(Guid victim, string text)
    {
        var incident = await CreateIncidentAsync(number: NextIncidentNumber("26-EAR"));
        var suspect = await CreateNameAsync("Suspectson", "Dale", SuspectBorn);
        await ProtectAsync(incident, victim, "A.B.");
        await LinkAsync(incident, suspect, "Suspect");
        await DescribeAsync(incident, text);
        return (incident, suspect);
    }

    private async Task<Guid> LinkAsync(Guid incident, Guid name, string role) => await Send(new LinkNameInvolvementCommand(
        InvolvementOwnerTypes.Incident, incident, name, await RoleAsync(PicklistTypes.NameInvolvementRole, role)));

    /// <summary>The victim put on the report with a pseudonym in force; gives their entry on it.</summary>
    private async Task<Guid> ProtectAsync(Guid incident, Guid victim, string pseudonym)
    {
        var entry = await LinkAsync(incident, victim, "Victim");
        await Send(new RecordVictimPseudonymCommand(entry, pseudonym, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        return entry;
    }

    private async Task DescribeAsync(Guid incident, string text)
    {
        await using var db = CreateDb();
        var record = await db.Incidents.SingleAsync(i => i.Id == incident);
        db.Entry(record).Property(nameof(Incident.Description)).CurrentValue = text;
        await db.SaveChangesAsync();
    }

    /// <summary>The report's own text for whoever may not see the victim's name.</summary>
    /// <summary>
    /// A former name with the first and last name of now is theirs: a middle name does not tell them apart, so the correction replaces the parts of now in it, as it does
    /// where the record never had that middle name.
    /// </summary>
    [Theory]
    [InlineData("Elena", null, "Alma Elena Pseudovictim was followed.", "[A.B.] Elena [A.B.] was followed.")]
    [InlineData("E", "Elena", "Alma E Pseudovictim was followed.", "[A.B.] E [A.B.] was followed.")]
    [InlineData("Elana", "Elena", "Pseudovictim, Alma Elana was followed.", "[A.B.] Elana was followed.")]
    public async Task The_correction_of_a_text_replaces_the_victims_name_with_a_middle_name_they_had_before(string before, string? now, string text, string corrected)
    {
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Born);
        await EditNameAsync(victim, c => c with { MiddleName = before });
        await EditNameAsync(victim, c => c with { MiddleName = now });
        var (incident, _) = await ReportAsync(victim, text);

        Assert.Equal(corrected, (await Send(new GetIncidentByIdQuery(incident)))!.DescriptionWithPseudonym);
    }

    /// <summary>A former name stays whole in a correction also where another record writes it with a middle name, and so can be the victim by it.</summary>
    [Fact]
    public async Task The_correction_of_a_text_leaves_a_former_name_that_another_record_writes_with_a_middle_name()
    {
        var victim = await RenamedAsync("Formerlast", "Alma");
        var (incident, _) = await ReportAsync(victim, "Alma Formerlast was followed; Alma Pseudovictim calls.");
        var second = await CreateNameAsync("Formerlast", "Alma");
        await EditNameAsync(second, c => c with { MiddleName = "Jane" });
        await Send(new UnlinkInvolvementCommand("Name", await LinkAsync(incident, second, "Witness")));

        Assert.Equal("Alma Formerlast was followed; [A.B.] calls.", (await Send(new GetIncidentByIdQuery(incident)))!.DescriptionWithPseudonym);
    }

    private async Task<string> ShownAsync(Guid incident)
    {
        ActWith(NonHolder);
        var shown = (await Send(new GetIncidentByIdQuery(incident)))!.Details.Description;
        ActWith(Holder);
        return shown;
    }

    private async Task AliasAsync(Guid name, Guid? row, string last, string first) => await Send(new SaveNameAliasCommand(name, row, null, last, first, null));

    private async Task<Guid> AliasOfAsync(Guid name)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == name).SelectMany(n => n.Aliases).Select(a => a.Id).SingleAsync();
    }

    /// <summary>The victim's record as it reads now, "Alma Pseudovictim", after it read <paramref name="last"/>, <paramref name="first"/>.</summary>
    private async Task<Guid> RenamedAsync(string last, string first, DateTime? born = null, bool isBornKnown = true)
    {
        var victim = await CreateNameAsync(last, first, born ?? Born);
        await EditNameAsync(victim, c => c with { LastOrBusinessName = "Pseudovictim", FirstName = "Alma", DateOfBirth = isBornKnown ? Born : null });
        return victim;
    }

    [Fact]
    public async Task A_name_that_was_changed_and_not_kept_as_an_alias_is_withheld_on_screens_and_prints()
    {
        var victim = await RenamedAsync("Formerlast", "Berta");
        var (incident, _) = await ReportAsync(victim, "Berta Formerlast was followed home. Ms. Formerlast knew Dale Suspectson. FORMERLAST, BERTA signed; Alma Pseudovictim calls.");
        const string expected = "[Withheld] was followed home. Ms. [Withheld] knew Dale Suspectson. [Withheld] signed; [A.B.] calls.";

        Assert.Equal(expected, await ShownAsync(incident));
        Assert.Contains(expected, RecordPrintFlowTests.AllText(await Send(new PrintIncidentReportCommand(incident))));
        await Send(new OpenCaseCommand(incident));
        Guid file;
        await using (var db = CreateDb())
            file = await db.Cases.Where(c => c.IncidentId == incident).Select(c => c.Id).SingleAsync();
        var packet = string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintCaseReportCommand(CaseId: file))));
        Assert.Contains("[Withheld] was followed home.", packet);
        Assert.DoesNotContain("Formerlast", packet, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("an alias since removed")]
    [InlineData("an alias since rewritten")]
    [InlineData("the record merged into theirs")]
    public async Task So_is_one_that_their_other_rows_and_records_had(string where)
    {
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Born);
        if (where == "the record merged into theirs")
        {
            // Its name was changed before the merge, so neither the survivor nor an alias has it.
            var second = await CreateNameAsync("Formerlast", "Berta", Born);
            await EditNameAsync(second, c => c with { LastOrBusinessName = "Thirdname", FirstName = "Alma" });
            await Send(new MergeNamesCommand(victim, second, [], "Same person: fingerprints match"));
        }
        else
        {
            await AliasAsync(victim, null, "Formerlast", "Berta");
            var alias = await AliasOfAsync(victim);
            await Send(new AcquireNameLockCommand(victim));
            if (where == "an alias since removed")
                await Send(Versioned(new RemoveNameProfileItemCommand(victim, NameProfileItemKinds.Alias, alias)));
            else
                await AliasAsync(victim, alias, "Thirdname", "Berta");
        }
        var (incident, _) = await ReportAsync(victim, "Ms. Formerlast called. Berta Formerlast was followed.");

        Assert.Equal("Ms. [Withheld] called. [Withheld] was followed.", await ShownAsync(incident));
    }

    [Fact]
    public async Task A_former_phone_birth_date_and_address_are_withheld()
    {
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1979, 3, 2), phone: "512-555-0147");
        var (first, second, third) = (await CreateLocationAsync("Marigold St"), await CreateLocationAsync("Juniper Ave"), await CreateLocationAsync("Larkspur Ln"));
        await EditNameAsync(victim, c => c with { PrimaryLocationId = first });
        await EditNameAsync(victim, c => c with { PrimaryPhone = "512-555-0199", DateOfBirth = Born, PrimaryLocationId = second });
        await Send(new AcquireNameLockCommand(victim));
        var row = await Send(Versioned(new SaveNameAddressCommand(victim, null, third, null, null, null)));
        await Send(Versioned(new RemoveNameProfileItemCommand(victim, NameProfileItemKinds.Address, row)));
        // The record of the place is corrected since: the words of the day still say where they lived.
        await using (var db = CreateDb())
            await db.Locations.Where(l => l.Id == first).ExecuteUpdateAsync(s => s.SetProperty(l => l.StreetAddress, "Marygold St"));

        var (incident, _) = await ReportAsync(victim, "Born 3/2/1979, call 512-555-0147. Lives at 100 Marigold St, 100 Marygold St, 100 Larkspur Ln or 100 Elm St.");

        Assert.Equal("Born [Withheld], call [Withheld]. Lives at [Withheld], [Withheld], [Withheld] or 100 Elm St.", await ShownAsync(incident));
    }

    /// <summary>The undoing takes the other person's name off the record again, and with it nothing of theirs is the victim's.</summary>
    [Fact]
    public async Task What_only_a_merge_since_undone_brought_is_somebody_elses()
    {
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Born);
        var other = await CreateNameAsync("Bystanderson", "Ines", new DateTime(1971, 4, 8), phone: "512-555-0163");
        var merge = await Send(new MergeNamesCommand(victim, other, [], "Same person: fingerprints match"));
        var (incident, _) = await ReportAsync(victim, "Ines Bystanderson, born 4/8/1971, called from 512-555-0163.");
        Assert.DoesNotContain("Bystanderson", await ShownAsync(incident));

        await Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"));

        Assert.Equal("Ines Bystanderson, born 4/8/1971, called from 512-555-0163.", await ShownAsync(incident));
    }

    /// <summary>What a record was called until somebody knew who it was is no name: it would take every "unknown" out of the texts for good.</summary>
    [Theory]
    [InlineData("Unknown", "Female")]
    [InlineData("Doe", "Jane")]
    public async Task A_name_that_stood_for_nobody_is_not_looked_for(string last, string first)
    {
        var victim = await RenamedAsync(last, first);
        const string text = "An unknown female, a doe and Jane were seen. Jane Doe or Unknown Female signed.";
        var (incident, _) = await ReportAsync(victim, text);

        Assert.Equal(text, await ShownAsync(incident));
    }

    [Fact]
    public async Task A_surname_that_is_such_a_word_is_found_in_the_whole_name()
    {
        var victim = await RenamedAsync("Child", "Lydia");
        var (incident, _) = await ReportAsync(victim, "Lydia Child came. Lydia sat down. A child cried.");

        Assert.Equal("[Withheld] came. [Withheld] sat down. A child cried.", await ShownAsync(incident));
    }

    /// <summary>In place of the suspect's name the pseudonym would say that the victim did it, where nobody knows when the victim was born too.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_suspect_who_was_typed_on_the_victims_record_by_mistake_stays_the_suspect(bool isBornKnown)
    {
        var victim = await RenamedAsync("Suspectson", "Dale", SuspectBorn, isBornKnown);
        var (incident, suspect) = await ReportAsync(victim, "Dale Suspectson followed Alma Pseudovictim.");
        await OwnsAsync(incident, suspect);

        ActWith(NonHolder);
        var people = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incident))).People;
        Assert.Equal([null, "A.B."], people.Select(p => p.Pseudonym).Order());
        Assert.Equal(suspect, people.Single(p => p.Pseudonym is null).NameId);
        Assert.Equal(suspect, Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!).OwnerNameId);
        ActWith(Holder);
        Assert.Equal("Dale Suspectson followed [A.B.].", await ShownAsync(incident));
    }

    /// <summary>
    /// And where no date of birth can tell the two apart. Somebody born on a day that was never on the victim's record is somebody else. One of whom nobody knows when they
    /// were born may be the victim, entered twice, or may not: the name is withheld, and nothing says whose it is.
    /// </summary>
    [Theory]
    [InlineData("1985-01-09", "Dale Suspectson followed [A.B.].")]
    [InlineData(null, "[Withheld] followed [A.B.].")]
    public async Task Whoever_has_a_name_that_the_victims_record_had_is_never_shown_as_the_victim(string? born, string text)
    {
        var victim = await CreateNameAsync("Suspectson", "Dale");
        await EditNameAsync(victim, c => c with { LastOrBusinessName = "Pseudovictim", FirstName = "Alma" });
        var incident = await CreateIncidentAsync(number: NextIncidentNumber("26-EAR"));
        await ProtectAsync(incident, victim, "A.B.");
        var suspect = await CreateNameAsync("Suspectson", "Dale", born is null ? null : DateTime.Parse(born, System.Globalization.CultureInfo.InvariantCulture));
        var entry = await LinkAsync(incident, suspect, "Suspect");
        await DescribeAsync(incident, "Dale Suspectson followed Alma Pseudovictim.");

        Assert.Equal(text, await ShownAsync(incident));
        ActWith(NonHolder);
        var shown = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incident))).People.Single(p => p.InvolvementId == entry);
        Assert.Equal((born is null ? Guid.Empty : suspect, (string?)null), (shown.NameId, shown.Pseudonym));
        // Whoever may see the victim's name is not told that it is this one.
        ActWith(Holder);
        shown = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incident))).People.Single(p => p.InvolvementId == entry);
        Assert.Equal((suspect, (string?)null), (shown.NameId, shown.Pseudonym));
    }

    /// <summary>The two records gave the same person with another middle name, surname or accent: a text by either spelling can be about the suspect.</summary>
    [Theory]
    [InlineData("Suspectson", "Dale Allen", "Suspectson", "Dale", "Dale Allen Suspectson followed Alma Pseudovictim. Allen ran. Dale Suspectson left.",
        "[Withheld] followed [A.B.]. [Withheld] ran. Dale Suspectson left.")]
    [InlineData("Suspectson", "Dale", "Suspectson Lopez", "Dale", "Dale Suspectson followed Alma Pseudovictim. Dale Suspectson Lopez left.",
        "[Withheld] followed [A.B.]. Dale Suspectson Lopez left.")]
    [InlineData("Suspectson", "Rene", "Suspectson", "Ren\u00e9", "Rene Suspectson followed Alma Pseudovictim. Ren\u00e9 Suspectson left.",
        "[Withheld] followed [A.B.]. Ren\u00e9 Suspectson left.")]
    [InlineData("Dale", "Suspectson", "Suspectson", "Dale", "Suspectson Dale followed Alma Pseudovictim. Dale Suspectson left.",
        "[Withheld] followed [A.B.]. Dale Suspectson left.")]
    public async Task A_former_name_that_can_be_the_suspects_by_another_spelling_is_withheld_without_the_pseudonym(
        string formerLast, string formerFirst, string last, string first, string text, string printed)
    {
        var victim = await RenamedAsync(formerLast, formerFirst, SuspectBorn);
        var incident = await CreateIncidentAsync(number: NextIncidentNumber("26-EAR"));
        await ProtectAsync(incident, victim, "A.B.");
        await LinkAsync(incident, await CreateNameAsync(last, first, SuspectBorn), "Suspect");
        await DescribeAsync(incident, text);

        Assert.Equal(printed, await ShownAsync(incident));
    }

    /// <summary>
    /// The report does not list the suspect, and knows him as a vehicle's driver alone, or nowhere but in the text: nothing tells that the name which the victim's record once
    /// had is his. So the pseudonym never stands for a former name.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_suspect_whom_the_report_does_not_list_is_never_written_as_the_victim(bool isDriver)
    {
        var victim = await RenamedAsync("Suspectson", "Dale", SuspectBorn);
        var incident = await CreateIncidentAsync(number: NextIncidentNumber("26-EAR"));
        await ProtectAsync(incident, victim, "A.B.");
        if (isDriver)
            await DrivesAsync(incident, await CreateNameAsync("Suspectson", "Dale", SuspectBorn));
        await DescribeAsync(incident, "Dale Suspectson struck Alma Pseudovictim. Mr. Suspectson left and SUSPECTSON, DALE signed.");
        const string expected = "[Withheld] struck [A.B.]. Mr. [Withheld] left and [Withheld] signed.";

        Assert.Equal(expected, await ShownAsync(incident));
        Assert.Contains(expected, RecordPrintFlowTests.AllText(await Send(new PrintIncidentReportCommand(incident))));
    }

    /// <summary>What the victim's name of now has too is still theirs: a first name that never changed, and the old surname inside the new one.</summary>
    [Theory]
    [InlineData("Formerlast", "Alma", "Pseudovictim", "Alma Formerlast called Ms. Formerlast. Alma Pseudovictim ran; Alma fell.",
        "[Withheld] called Ms. [Withheld]. [A.B.] ran; [A.B.] fell.")]
    [InlineData("Kim", "Alma", "Kim-Nguyen", "Alma Kim called Ms. Kim. Alma Kim-Nguyen ran; Ms. Nguyen fell.",
        "[Withheld] called Ms. [Withheld]. [A.B.] ran; Ms. [A.B.] fell.")]
    [InlineData("Garcia Lopez", "Alma", "Garcia-Lopez", "Alma Garcia Lopez ran; Ms. Garcia Lopez fell.", "[A.B.] ran; Ms. [A.B.] fell.")]
    public async Task A_part_of_a_former_name_that_they_still_have_gives_the_pseudonym(string formerLast, string first, string last, string text, string printed)
    {
        var victim = await CreateNameAsync(formerLast, first, Born);
        await EditNameAsync(victim, c => c with { LastOrBusinessName = last });
        var (incident, _) = await ReportAsync(victim, text);

        Assert.Equal(printed, await ShownAsync(incident));
    }

    /// <summary>The correction that a holder saves into the record replaces nothing that can be somebody else's name: it would be gone from the report for good.</summary>
    [Fact]
    public async Task The_correction_of_a_text_leaves_a_former_name_to_whoever_corrects_it()
    {
        var victim = await RenamedAsync("Formerlast", "Berta");
        var (incident, _) = await ReportAsync(victim, "Berta Formerlast was followed; Alma Pseudovictim calls.");

        Assert.Equal("Berta Formerlast was followed; [A.B.] calls.", (await Send(new GetIncidentByIdQuery(incident)))!.DescriptionWithPseudonym);
    }

    /// <summary>Nor the part of a former name that the victim has now too, where the whole of it stands: "[A.B.] Formerlast" would put the pseudonym beside a name of theirs.</summary>
    [Theory]
    [InlineData("Formerlast", "Alma", "Alma Formerlast was followed; Alma Pseudovictim calls. Alma ran.", "Alma Formerlast was followed; [A.B.] calls. [A.B.] ran.")]
    [InlineData("Formerlast", "Alma", "Seen: Formerlast, Alma. Ms. Pseudovictim calls.", "Seen: Formerlast, Alma. Ms. [A.B.] calls.")]
    [InlineData("Pseudovictim", "Dale", "Dale Pseudovictim struck Alma Pseudovictim.", "Dale Pseudovictim struck [A.B.].")]
    [InlineData("Pseudovictim-Former", "Alma", "Ms. Pseudovictim-Former, or Alma Pseudovictim-Former, is Alma Pseudovictim.", "Ms. Pseudovictim-Former, or Alma Pseudovictim-Former, is [A.B.].")]
    public async Task The_correction_of_a_text_leaves_a_former_name_that_shares_a_part_with_the_one_of_now(string last, string first, string text, string corrected)
    {
        var (incident, _) = await ReportAsync(await RenamedAsync(last, first), text);

        Assert.Equal(corrected, (await Send(new GetIncidentByIdQuery(incident)))!.DescriptionWithPseudonym);
    }

    /// <summary>Nor a former phone, date of birth or address: they can be of whoever was typed on the victim's record, or say where it happened.</summary>
    [Fact]
    public async Task The_correction_of_a_text_leaves_a_former_phone_birth_date_and_address()
    {
        var victim = await CreateNameAsync("Suspectson", "Dale", SuspectBorn, phone: "512-555-0147");
        var home = await CreateLocationAsync("Marigold St");
        await EditNameAsync(victim, c => c with { PrimaryLocationId = home });
        await EditNameAsync(victim, c => c with { LastOrBusinessName = "Pseudovictim", FirstName = "Alma", DateOfBirth = Born, PrimaryPhone = "512-555-0199", PrimaryLocationId = null });
        var (incident, _) = await ReportAsync(victim, "Born 1/9/1985, of 100 Marigold St, 512-555-0147, followed Alma Pseudovictim, born 6/1/1980, 512-555-0199.");

        Assert.Equal("Born 1/9/1985, of 100 Marigold St, 512-555-0147, followed [A.B.], born [Withheld], [Withheld].",
            (await Send(new GetIncidentByIdQuery(incident)))!.DescriptionWithPseudonym);
        Assert.Equal("Born [Withheld], of [Withheld], [Withheld], followed [A.B.], born [Withheld], [Withheld].", await ShownAsync(incident));
    }

    /// <summary>
    /// A second record nobody merged, under the name the victim had: it can be them, and is withheld, but where it was born another day. It can be somebody else who was typed
    /// on their record by mistake too, so the pseudonym does not stand for it.
    /// </summary>
    [Theory]
    [InlineData("1980-06-01", true)]
    [InlineData(null, true)]
    [InlineData("1991-02-03", false)]
    public async Task A_second_record_under_the_former_name_is_withheld_without_the_pseudonym(string? born, bool isWithheld)
    {
        var victim = await RenamedAsync("Formerlast", "Berta");
        var (incident, _) = await ReportAsync(victim, "Nothing.");
        var second = await CreateNameAsync("Formerlast", "Berta", born is null ? null : DateTime.Parse(born, System.Globalization.CultureInfo.InvariantCulture));
        await OwnsAsync(incident, second);

        ActWith(NonHolder);
        var row = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!);
        Assert.Equal((isWithheld, null, isWithheld ? null : (Guid?)second), (row.OwnerWithheld, row.OwnerPseudonym, row.OwnerNameId));
    }

    /// <summary>And under the name they have now, with the date of birth their record had before: a parent of the same name can have been typed on it.</summary>
    [Fact]
    public async Task So_is_a_second_record_with_the_name_of_now_and_the_former_birth_date()
    {
        var before = new DateTime(1979, 3, 2);
        var victim = await CreateNameAsync("Pseudovictim", "Alma", before);
        await EditNameAsync(victim, c => c with { DateOfBirth = Born });
        var (incident, _) = await ReportAsync(victim, "Nothing.");
        await OwnsAsync(incident, await CreateNameAsync("Pseudovictim", "Alma", before));

        ActWith(NonHolder);
        var row = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!);
        Assert.Equal((true, (string?)null, (Guid?)null), (row.OwnerWithheld, row.OwnerPseudonym, row.OwnerNameId));
    }

    /// <summary>A surname somebody else on the report has is withheld without the pseudonym, as a present one is, and stays in their whole name.</summary>
    [Fact]
    public async Task A_former_surname_that_somebody_else_has_is_withheld_without_the_pseudonym()
    {
        var victim = await RenamedAsync("Suspectson", "Berta");
        var (incident, _) = await ReportAsync(victim, "Berta Suspectson left Dale Suspectson. Suspectson shouted.");

        Assert.Equal("[Withheld] left Dale Suspectson. [Withheld] shouted.", await ShownAsync(incident));
    }

    /// <summary>On a row; a text can mean either, and there it is withheld without a pseudonym, as a surname that two victims share is.</summary>
    [Fact]
    public async Task A_name_that_another_victim_has_now_is_theirs_and_not_the_one_who_had_it_before()
    {
        var victim = await RenamedAsync("Secondvictim", "Clara");
        var (incident, _) = await ReportAsync(victim, "Clara Secondvictim and Alma Pseudovictim were followed.");
        var other = await CreateNameAsync("Secondvictim", "Clara", new DateTime(1990, 9, 9));
        var second = await ProtectAsync(incident, other, "C.D.");

        Assert.Equal("[Withheld] and [A.B.] were followed.", await ShownAsync(incident));
        ActWith(NonHolder);
        var people = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incident))).People;
        Assert.Equal([null, "A.B.", "C.D."], people.Select(p => p.Pseudonym).Order());
        Assert.Equal("C.D.", people.Single(p => p.InvolvementId == second).Pseudonym);
    }

    private async Task DrivesAsync(Guid incident, Guid driver)
    {
        var car = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Unknown, ModelYear = 2003, MakeCode = "HOND", Model = "Accord", PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
        }, null))).Id;
        await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, incident, car, await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null,
            new ReportVehicleFactsInput { DriverNameId = driver }));
    }

    private async Task OwnsAsync(Guid incident, Guid owner)
    {
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None, Description = "Watch",
        }))).Id;
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null, new ReportPropertyFactsInput { Value = 900, OwnerNameId = owner }));
    }
}

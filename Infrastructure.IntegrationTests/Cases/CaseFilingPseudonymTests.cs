using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.Printing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Cases.Commands.DiscardCaseFiling;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Commands.RecordFilingDecision;
using Modules.Records.Application.Cases.Commands.SetFilingCaseNumber;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Commands.UpdateCaseFiling;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// A case's filings under the pseudonyms of its incident (roadmap 1.27 follow-up): a victim with one who was arrested too
/// (a dual arrest) is shown by it on the filings, on the arrests linked to the incident and among the people a filing can
/// name, to whoever may not see their name; the packet the prosecutor is sent keeps the true name (the ruling of 6 December 2026).
/// </summary>
public sealed class CaseFilingPseudonymTests : MasterIndexHarness
{
    private static readonly DateTime VictimBorn = new(1983, 2, 17);

    private readonly CapturingAuditWriter _audit = new();

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public CaseFilingPseudonymTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private sealed record Setup(
        Guid IncidentId, Guid CaseId, Guid VictimNameId, Guid SuspectNameId, Guid VictimArrestId, Guid SuspectArrestId, Guid OfficeId, Guid ChargeId, Guid PseudonymId);

    /// <summary>
    /// A case on an incident with a victim (Alma Pseudovictim, "A.B.") and a suspect (Dale Suspectson), both arrested on it.
    /// </summary>
    private async Task<Setup> DualArrestAsync()
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-CFP"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn, phone: "512-555-0147");
        var suspect = await CreateNameAsync("Suspectson", "Dale", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        foreach (var type in new[] { PicklistTypes.ProsecutorOffice, PicklistTypes.FilingChecklistItem, PicklistTypes.CaseActivityType })
            await Send(new SeedDefaultPicklistItemsCommand(type));

        await using var db = CreateDb();
        var recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        await Send(new CreateArrestCommand(victim, DateTime.UtcNow.Date.AddDays(-3).AddHours(9), [recordNumber], "AR-26-CFP1"));
        await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-3).AddHours(10), [recordNumber], "AR-26-CFP2"));
        var caseId = await Send(new OpenCaseCommand(incidentId));
        (await db.Cases.SingleAsync(c => c.Id == caseId)).Assign(UserA, null, null, UserA, DateTime.UtcNow);
        var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
            OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990004");
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return new Setup(incidentId, caseId, victim, suspect,
            await db.Arrests.Where(a => a.NameId == victim).Select(a => a.Id).SingleAsync(),
            await db.Arrests.Where(a => a.NameId == suspect).Select(a => a.Id).SingleAsync(),
            await db.PicklistItems.Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.ProsecutorOffice && p.Value == "DistrictAttorney").Select(p => p.Id).SingleAsync(),
            charge.Id, pseudonymId);
    }

    private Task<Guid> StartAsync(Setup s, Guid defendantId, Guid? arrestId, Guid? refiles = null) =>
        Send(new StartCaseFilingCommand(s.CaseId, defendantId, arrestId, s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(s.ChargeId, 1)], refiles));

    private Task UpdateAsync(
        Setup s, Guid filingId, Guid defendantId, Guid? arrestId, string custody, IReadOnlyList<FilingChecklistInput>? checklist = null) =>
        Send(new UpdateCaseFilingCommand(filingId, defendantId, arrestId, s.OfficeId, custody, [new FilingChargeInput(s.ChargeId, 1)], checklist));

    private async Task<Guid> DefendantOfAsync(Guid filingId)
    {
        await using var db = CreateDb();
        return await db.CaseFilings.Where(f => f.Id == filingId).Select(f => f.DefendantNameId).SingleAsync();
    }

    private async Task<CaseFilingsDto> FilingsAsync(Setup s) => (await Send(new GetCaseFilingsQuery(s.CaseId)))!;

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private IReadOnlyList<AuditAccessEntry> Rows(string requestName) => _audit.Entries.Where(e => e.RequestName == requestName).ToList();

    private static bool NamesPseudonym(AuditAccessEntry row, Guid pseudonymId) =>
        row.Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId));

    [Fact]
    public async Task A_filing_against_an_arrested_victim_and_the_arrests_and_choices_beside_it_show_the_pseudonym()
    {
        var s = await DualArrestAsync();
        await StartAsync(s, s.VictimNameId, s.VictimArrestId);
        await StartAsync(s, s.SuspectNameId, s.SuspectArrestId);
        _audit.Clear();
        ActWith(NonHolder);

        var shown = await FilingsAsync(s);

        Assert.DoesNotContain("Pseudovictim", Json(shown), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("02/17/1983", Json(shown));
        Assert.DoesNotContain(s.VictimNameId.ToString(), Json(shown));
        var filing = shown.Filings.Single(f => f.Number == 1);
        Assert.Equal((Guid.Empty, "A.B. (pseudonym)", "A.B.", true, s.VictimArrestId),
            (filing.DefendantNameId, filing.DefendantName, filing.Pseudonym, filing.NameWithheld, filing.ArrestId));
        var arrest = shown.Arrests!.Single(a => a.ArrestId == s.VictimArrestId);
        Assert.Equal((null, "A.B. (pseudonym)", "A.B.", true), (arrest.NameId, arrest.Name, arrest.Pseudonym, arrest.NameWithheld));
        // Everyone else as before, and only they are offered as the defendant.
        var other = shown.Filings.Single(f => f.Number == 2);
        Assert.Equal((s.SuspectNameId, "Suspectson, Dale", null, false), (other.DefendantNameId, other.DefendantName, other.Pseudonym, other.NameWithheld));
        Assert.False(shown.Arrests!.Single(a => a.ArrestId == s.SuspectArrestId).NameWithheld);
        Assert.Equal(s.SuspectNameId, Assert.Single(shown.Defendants!).NameId);
        Assert.DoesNotContain(Rows(nameof(GetCaseFilingsQuery)), r => NamesPseudonym(r, s.PseudonymId));
    }

    [Fact]
    public async Task A_holder_sees_the_true_name_beside_the_pseudonym_and_the_view_is_audited_unless_they_cannot_read_names()
    {
        var s = await DualArrestAsync();
        await StartAsync(s, s.VictimNameId, s.VictimArrestId);
        _audit.Clear();

        var shown = await FilingsAsync(s);

        var filing = Assert.Single(shown.Filings);
        Assert.Equal((s.VictimNameId, "Pseudovictim, Alma", "A.B.", false), (filing.DefendantNameId, filing.DefendantName, filing.Pseudonym, filing.NameWithheld));
        var arrest = shown.Arrests!.Single(a => a.ArrestId == s.VictimArrestId);
        Assert.Equal((s.VictimNameId, "Pseudovictim, Alma", "A.B.", false), (arrest.NameId, arrest.Name, arrest.Pseudonym, arrest.NameWithheld));
        var choice = shown.Defendants!.Single(d => d.NameId == s.VictimNameId);
        Assert.Equal(("Pseudovictim, Alma", "02/17/1983", "A.B."), (choice.Name, choice.DateOfBirth, choice.Pseudonym));
        Assert.Contains(Rows(nameof(GetCaseFilingsQuery)), r => NamesPseudonym(r, s.PseudonymId));

        // Without name.read no name is shown, so nothing is recorded as shown; the pseudonym is.
        _audit.Clear();
        ActWith(Holder.Where(p => p != Permissions.NameRead).ToHashSet());
        var nameless = await FilingsAsync(s);
        Assert.Equal((null, "A.B.", false), (nameless.Filings[0].DefendantName, nameless.Filings[0].Pseudonym, nameless.Filings[0].NameWithheld));
        Assert.Null(nameless.Defendants);
        Assert.DoesNotContain("Pseudovictim", Json(nameless), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Rows(nameof(GetCaseFilingsQuery)), r => NamesPseudonym(r, s.PseudonymId));
    }

    /// <summary>The arrest as if it had been made of this name record, its own copy of the person included.</summary>
    private async Task ArrestedAsync(Guid arrestId, Guid nameId)
    {
        await using var db = CreateDb();
        await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(a => a.SetProperty(x => x.NameId, nameId));
        await db.ArrestNameSnapshots.Where(x => x.ArrestId == arrestId).ExecuteUpdateAsync(a => a.SetProperty(x => x.SourceNameId, nameId));
    }

    /// <summary>
    /// An arrest first made of the victim and corrected to the person who was arrested keeps the copy of the victim: that person is
    /// not shown by the pseudonym for it, and the victim is not named.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whoever_the_victims_arrest_was_corrected_to_is_shown_by_name_and_the_victim_is_not(bool mergedBefore)
    {
        var s = await DualArrestAsync();
        var victim = s.VictimNameId;
        if (mergedBefore)
        {
            victim = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn);
            await Send(new MergeNamesCommand(victim, s.VictimNameId, [], "Same person: fingerprints match"));
        }
        await StartAsync(s, victim, null);
        var arrested = await CreateNameAsync("Elsewhere", "Walt", new DateTime(1979, 4, 3));
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, s.VictimArrestId, victim, arrested, "Wrong person."));
        await Send(new RebuildReadModelsCommand());
        ActWith(NonHolder);

        var filingId = await StartAsync(s, arrested, s.VictimArrestId);
        var shown = await FilingsAsync(s);

        Assert.Equal((arrested, "Elsewhere, Walt", null, false),
            shown.Arrests!.Where(a => a.ArrestId == s.VictimArrestId).Select(a => (a.NameId, a.Name, a.Pseudonym, a.NameWithheld)).Single());
        Assert.Equal((arrested, "Elsewhere, Walt", null, false),
            shown.Filings.Where(f => f.Id == filingId).Select(f => (f.DefendantNameId, f.DefendantName, f.Pseudonym, f.NameWithheld)).Single());
        Assert.Contains(shown.Defendants!, d => d.NameId == arrested && d.Pseudonym is null);
        Assert.Contains(await Send(new GetNameLinksQuery(arrested)), l => l.RecordType == NameLinkRecordTypes.CaseFiling);
        Assert.Equal(("A.B. (pseudonym)", true), shown.Filings.Where(f => f.Id != filingId).Select(f => (f.DefendantName, f.NameWithheld)).Single());
        Assert.DoesNotContain("Pseudovictim", Json(shown), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(victim.ToString(), Json(shown));
    }

    /// <summary>
    /// A second arrest of the victim was entered on the suspect and corrected: its copy is of the suspect, who is offered by name and filed against by a
    /// user who may not see the victim's name.
    /// </summary>
    [Fact]
    public async Task A_suspect_first_arrested_in_the_victims_place_is_shown_by_name_and_can_be_filed_against()
    {
        var s = await DualArrestAsync();
        await using var db = CreateDb();
        var recordNumber = await db.Incidents.Where(i => i.Id == s.IncidentId).Select(i => i.RecordNumber).SingleAsync();
        await Send(new CreateArrestCommand(s.SuspectNameId, DateTime.UtcNow.Date.AddDays(-2).AddHours(9), [recordNumber], "AR-26-CFP3"));
        var corrected = await db.Arrests.Where(a => a.NameId == s.SuspectNameId && a.Id != s.SuspectArrestId).Select(a => a.Id).SingleAsync();
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, corrected, s.SuspectNameId, s.VictimNameId, "Wrong person."));
        await Send(new RebuildReadModelsCommand());
        ActWith(NonHolder);

        var filingId = await StartAsync(s, s.SuspectNameId, s.SuspectArrestId);
        var shown = await FilingsAsync(s);

        Assert.Equal((s.SuspectNameId, "Suspectson, Dale", null, false),
            shown.Filings.Where(f => f.Id == filingId).Select(f => (f.DefendantNameId, f.DefendantName, f.Pseudonym, f.NameWithheld)).Single());
        Assert.Equal((s.SuspectNameId, null), shown.Defendants!.Select(d => (d.NameId, d.Pseudonym)).Single());
        Assert.Equal((s.SuspectNameId, "Suspectson, Dale", null, false),
            shown.Arrests!.Where(a => a.ArrestId == s.SuspectArrestId).Select(a => (a.NameId, a.Name, a.Pseudonym, a.NameWithheld)).Single());
        Assert.All(shown.Arrests!.Where(a => a.ArrestId != s.SuspectArrestId), a => Assert.Equal((null, "A.B. (pseudonym)", true), (a.NameId, a.Name, a.NameWithheld)));
        Assert.DoesNotContain("Pseudovictim", Json(shown), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The arrest was made of a duplicate of the victim's record and then corrected: to another record of theirs, born on the same day,
    /// who stays hidden, or to somebody else, when a draft against the duplicate still hides it though it was renamed since.
    /// </summary>
    [Theory]
    [InlineData(17, false)]
    [InlineData(18, true)]
    public async Task An_arrest_moved_off_a_duplicate_of_the_victims_record_names_no_record_of_theirs(int bornOn, bool isSomebodyElse)
    {
        var s = await DualArrestAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn);
        await ArrestedAsync(s.VictimArrestId, duplicate);
        var draftId = await StartAsync(s, duplicate, s.VictimArrestId);
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == duplicate).ExecuteUpdateAsync(n => n.SetProperty(x => x.LastOrBusinessName, "Marriedname"));
        var other = await CreateNameAsync("Latername", "Alma", new DateTime(1983, 2, bornOn));
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, s.VictimArrestId, duplicate, other, "Wrong person."));
        await Send(new RebuildReadModelsCommand());
        ActWith(NonHolder);

        var shown = await FilingsAsync(s);

        Assert.Equal(("A.B. (pseudonym)", true), shown.Filings.Where(f => f.Id == draftId).Select(f => (f.DefendantName, f.NameWithheld)).Single());
        Assert.DoesNotContain("Marriedname", Json(shown), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(duplicate.ToString(), Json(shown));
        Assert.Equal(isSomebodyElse ? "Latername, Alma" : "A.B. (pseudonym)", shown.Arrests!.Single(a => a.ArrestId == s.VictimArrestId).Name);
        Assert.Equal(isSomebodyElse, shown.Defendants!.Any(d => d.NameId == other));
        Assert.Equal(isSomebodyElse, Json(shown).Contains(other.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_corrected_duplicate_of_the_victims_record_stays_hidden_by_the_arrests_copy_once_it_is_merged_into_another()
    {
        var s = await DualArrestAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn);
        await ArrestedAsync(s.VictimArrestId, duplicate);
        var kept = await CreateNameAsync("Marriedname", "Alma", VictimBorn);
        await Send(new MergeNamesCommand(kept, duplicate, [], "Same person: fingerprints match"));
        await using var db = CreateDb();
        Assert.Equal(kept, await db.Arrests.Where(a => a.Id == s.VictimArrestId).Select(a => a.NameId).SingleAsync());
        ActWith(NonHolder);

        var shown = await FilingsAsync(s);

        Assert.True(shown.Arrests!.Single(a => a.ArrestId == s.VictimArrestId).NameWithheld);
        Assert.DoesNotContain("Marriedname", Json(shown), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(kept.ToString(), Json(shown));
    }

    /// <summary>
    /// A duplicate of the victim's record that was corrected after the arrest: the arrest's own copy says who it is, as it does to the
    /// incident's people, who show the pseudonym for that arrest.
    /// </summary>
    [Theory]
    [InlineData("Pseudovictim", "Rae", 17)]
    [InlineData("Pseudovictim", null, 18)]
    [InlineData("Marriedname", null, 17)]
    public async Task A_duplicate_of_the_victims_record_corrected_since_the_arrest_is_hidden_by_the_arrests_copy(string last, string? middle, int bornOn)
    {
        var s = await DualArrestAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn);
        await using var db = CreateDb();
        await ArrestedAsync(s.VictimArrestId, duplicate);
        var filingId = await StartAsync(s, duplicate, s.VictimArrestId);
        var born = new DateTime(1983, 2, bornOn);
        await db.Names.Where(n => n.Id == duplicate).ExecuteUpdateAsync(n => n
            .SetProperty(x => x.LastOrBusinessName, last).SetProperty(x => x.MiddleName, middle).SetProperty(x => x.DateOfBirth, born));
        await Send(new RebuildReadModelsCommand());
        var incidentNumber = await db.Incidents.Where(i => i.Id == s.IncidentId).Select(i => i.IncidentNum).SingleAsync();
        ActWith(NonHolder);

        var shown = await FilingsAsync(s);
        Assert.Equal(("A.B. (pseudonym)", true), (shown.Filings[0].DefendantName, shown.Filings[0].NameWithheld));
        Assert.Equal(("A.B. (pseudonym)", true), shown.Arrests!.Where(a => a.ArrestId == s.VictimArrestId).Select(a => (a.Name, a.NameWithheld)).Single());
        Assert.DoesNotContain(duplicate.ToString(), Json(shown));
        Assert.DoesNotContain(last, Json(shown), StringComparison.OrdinalIgnoreCase);

        // The saves and the name's own list of records decide as the screen does.
        Assert.Equal("That arrest is of someone else. Choose the defendant's arrest, or none.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(s, duplicate, s.VictimArrestId))).Message);
        await UpdateAsync(s, filingId, Guid.Empty, s.VictimArrestId, CaseFilings.OnBond);
        Assert.Equal(duplicate, await DefendantOfAsync(filingId));
        Assert.DoesNotContain(await Send(new GetNameLinksQuery(duplicate)), l => l.Description.Contains(incidentNumber, StringComparison.Ordinal));
        var target = await CreateNameAsync("Elsewhere", "Pat", VictimBorn);
        async Task<string> RefusedAsync(Guid from) => (await Assert.ThrowsAsync<DomainException>(
            () => Send(new RelinkNameRecordCommand(NameLinkRecordTypes.CaseFiling, filingId, from, target, "Wrong person.")))).Message;
        Assert.Equal(await RefusedAsync(s.SuspectNameId), await RefusedAsync(duplicate));

        // On paper too, whoever prints it.
        var number = await db.Incidents.Where(i => i.Id == s.IncidentId).Select(i => i.RecordNumber).SingleAsync();
        foreach (var permissions in new[] { NonHolder, Holder })
        {
            ActWith(permissions);
            var text = string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintCaseReportCommand(IncidentRecordNumber: number))));
            Assert.Contains("A.B. (pseudonym)", text);
            Assert.DoesNotContain(last, text, StringComparison.OrdinalIgnoreCase);
        }

        // One who may see the name still does, as the record has it now, with the pseudonym beside it.
        ActWith(Holder);
        var seen = (await FilingsAsync(s)).Filings[0];
        Assert.Equal((duplicate, "A.B.", false), (seen.DefendantNameId, seen.Pseudonym, seen.NameWithheld));
        Assert.StartsWith(last, seen.DefendantName, StringComparison.Ordinal);
    }

    /// <summary>
    /// A filing keeps no copy of its defendant, and one can be moved to a duplicate of the victim's record that is on neither the report nor an arrest, with a
    /// middle name the victim's record lacks. The case page, its saves, the name's own list of records and the prints all know them.
    /// </summary>
    [Fact]
    public async Task A_defendant_whom_only_their_record_shows_to_be_the_victim_is_hidden_on_screen_as_on_paper()
    {
        var s = await DualArrestAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn);
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == duplicate).ExecuteUpdateAsync(n => n.SetProperty(x => x.MiddleName, "Jane"));
        var filingId = await StartAsync(s, s.SuspectNameId, null);
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.CaseFiling, filingId, s.SuspectNameId, duplicate, "Wrong person."));
        var incident = await db.Incidents.Where(i => i.Id == s.IncidentId).Select(i => new { i.RecordNumber, i.IncidentNum }).SingleAsync();
        _audit.Clear();

        ActWith(NonHolder);
        var shown = await FilingsAsync(s);
        Assert.Equal((Guid.Empty, "A.B. (pseudonym)", true), shown.Filings.Where(f => f.Id == filingId).Select(f => (f.DefendantNameId, f.DefendantName, f.NameWithheld)).Single());
        Assert.DoesNotContain("Pseudovictim", Json(shown), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(await Send(new GetNameLinksQuery(duplicate)), l => l.Description.Contains(incident.IncidentNum, StringComparison.Ordinal));
        Assert.DoesNotContain("Pseudovictim", string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintCaseReportCommand(IncidentRecordNumber: incident.RecordNumber)))),
            StringComparison.OrdinalIgnoreCase);

        // A guess at who the draft is against is refused whether it is right or wrong.
        foreach (var guess in new[] { duplicate, s.SuspectNameId })
            Assert.Equal(PseudonymScreens.LinkWithheldMessage, Assert.Single((await Assert.ThrowsAsync<ValidationException>(
                () => UpdateAsync(s, filingId, guess, null, CaseFilings.OnBond))).Errors).ErrorMessage);
        // Nor does a new filing tell somebody by that name from anybody else who is not on the case.
        var stranger = await CreateNameAsync("Elsewhere", "Pat", VictimBorn);
        Assert.Equal((await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(s, stranger, null))).Message,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(s, duplicate, null))).Message);

        ActWith(Holder);
        Assert.Equal((duplicate, "A.B.", false), (await FilingsAsync(s)).Filings.Where(f => f.Id == filingId).Select(f => (f.DefendantNameId, f.Pseudonym, f.NameWithheld)).Single());
        Assert.True(NamesPseudonym(Rows(nameof(GetCaseFilingsQuery))[^1], s.PseudonymId));
    }

    [Fact]
    public async Task A_duplicate_record_of_the_victim_on_the_arrest_is_hidden_too_and_where_screens_show_true_names_nobody_is()
    {
        var s = await DualArrestAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn);
        await ArrestedAsync(s.VictimArrestId, duplicate);
        ActWith(NonHolder);

        var shown = await FilingsAsync(s);
        Assert.True(shown.Arrests!.Single(a => a.ArrestId == s.VictimArrestId).NameWithheld);
        Assert.DoesNotContain(duplicate.ToString(), Json(shown));
        Assert.DoesNotContain("Pseudovictim", Json(shown), StringComparison.OrdinalIgnoreCase);
        // A save decides as the screen does.
        Assert.Equal("That arrest is of someone else. Choose the defendant's arrest, or none.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(s, duplicate, s.VictimArrestId))).Message);

        ActWith(Holder);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        ActWith(NonHolder);
        var off = (await FilingsAsync(s)).Arrests!.Single(a => a.ArrestId == s.VictimArrestId);
        Assert.Equal((duplicate, "Pseudovictim, Alma", null, false), (off.NameId, off.Name, off.Pseudonym, off.NameWithheld));
    }

    [Fact]
    public async Task Whoever_may_not_see_the_name_starts_edits_and_refiles_a_filing_with_no_defendant_sent()
    {
        var s = await DualArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, s.IncidentId, "Original report", "Text."));
        ActWith(NonHolder);

        // Started from the arrest.
        var filingId = await StartAsync(s, Guid.Empty, s.VictimArrestId);
        Assert.Equal(s.VictimNameId, await DefendantOfAsync(filingId));

        // Edited: none sent keeps them, with the arrest or without; any id is refused alike, the right one included.
        await UpdateAsync(s, filingId, Guid.Empty, s.VictimArrestId, CaseFilings.OnBond);
        await UpdateAsync(s, filingId, Guid.Empty, null, CaseFilings.OnBond);
        Assert.Equal(s.VictimNameId, await DefendantOfAsync(filingId));
        foreach (var sent in new[] { s.VictimNameId, s.SuspectNameId, Guid.NewGuid() })
        {
            var refused = Assert.Single((await Assert.ThrowsAsync<FluentValidation.ValidationException>(
                () => UpdateAsync(s, filingId, sent, null, CaseFilings.OnBond))).Errors);
            Assert.Equal((nameof(UpdateCaseFilingCommand.DefendantNameId), PseudonymScreens.LinkWithheldMessage), (refused.PropertyName, refused.ErrorMessage));
        }

        // A draft against somebody else is moved to them by their arrest.
        var other = await StartAsync(s, s.SuspectNameId, s.SuspectArrestId);
        await UpdateAsync(s, other, Guid.Empty, s.VictimArrestId, CaseFilings.InCustody);
        Assert.Equal(s.VictimNameId, await DefendantOfAsync(other));
        await Send(new DiscardCaseFilingCommand(other));

        // Returned by the prosecutor and sent again.
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));
        await Send(new RecordFilingDecisionCommand(filingId, CaseFilings.Returned, Note: "Send the video of Alma Pseudovictim."));
        Assert.Equal("Send the video of [A.B.].", (await FilingsAsync(s)).Filings.Single(f => f.Id == filingId).DecisionNote);
        var refiled = await StartAsync(s, Guid.Empty, arrestId: null, refiles: filingId);
        Assert.Equal(s.VictimNameId, await DefendantOfAsync(refiled));

        // The packet the prosecutor was sent names them (the ruling of 6 December 2026).
        await using var db = CreateDb();
        Assert.Contains("Pseudovictim", await db.CaseFilingPackets.Where(p => p.FilingId == filingId).Select(p => p.Content).SingleAsync());
    }

    [Fact]
    public async Task A_guess_at_the_hidden_defendant_is_answered_as_any_other_person_and_none_sent_for_anyone_else_asks_for_one()
    {
        var s = await DualArrestAsync();
        ActWith(NonHolder);
        var stranger = Guid.NewGuid();

        async Task<string> RefusedAsync(Guid defendant, Guid? arrest) =>
            (await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(s, defendant, arrest))).Message;

        foreach (var arrest in new Guid?[] { null, s.VictimArrestId, s.SuspectArrestId })
            Assert.Equal(await RefusedAsync(stranger, arrest), await RefusedAsync(s.VictimNameId, arrest));

        foreach (var arrest in new Guid?[] { null, s.SuspectArrestId })
        {
            var none = Assert.Single((await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => StartAsync(s, Guid.Empty, arrest))).Errors);
            Assert.Equal((nameof(StartCaseFilingCommand.DefendantNameId), "Choose the defendant."), (none.PropertyName, none.ErrorMessage));
        }

        // Without name.read nobody is named, from an arrest either (roadmap 1.3).
        ActWith(NonHolder.Where(p => p != Permissions.NameRead).ToHashSet());
        Assert.Equal(await RefusedAsync(stranger, null), await RefusedAsync(Guid.Empty, s.VictimArrestId));

        // A holder names them as before.
        ActWith(Holder);
        Assert.Equal(s.VictimNameId, await DefendantOfAsync(await StartAsync(s, s.VictimNameId, s.VictimArrestId)));
    }

    [Fact]
    public async Task A_checklist_note_shown_with_the_victims_details_replaced_is_kept_as_stored_when_it_comes_back()
    {
        var s = await DualArrestAsync();
        var filingId = await StartAsync(s, s.SuspectNameId, s.SuspectArrestId);
        var item = Assert.Single((await FilingsAsync(s)).Filings).Checklist[0].ItemCode;
        const string stored = "Statement of Alma Pseudovictim to follow.";
        Task SaveAsync(string? note, string answer) => UpdateAsync(s, filingId, s.SuspectNameId, s.SuspectArrestId, CaseFilings.InCustody,
            [new FilingChecklistInput(item, answer, note)]);
        await SaveAsync(stored, CaseFilings.ChecklistPending);
        ActWith(NonHolder);

        var shown = Assert.Single((await FilingsAsync(s)).Filings).Checklist.Single(c => c.ItemCode == item).Note;
        Assert.Equal("Statement of [A.B.] to follow.", shown);
        await SaveAsync(shown, CaseFilings.ChecklistIncluded);
        var refused = Assert.Single((await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SaveAsync(shown + " Soon.", CaseFilings.ChecklistIncluded))).Errors);

        Assert.Equal(("Checklist[0].Note", PseudonymScreens.TextWithheldMessage), (refused.PropertyName, refused.ErrorMessage));
        ActWith(Holder);
        var saved = Assert.Single((await FilingsAsync(s)).Filings).Checklist.Single(c => c.ItemCode == item);
        Assert.Equal((stored, CaseFilings.ChecklistIncluded), (saved.Note, saved.Answer));
    }

    /// <summary>A filing against the suspect, gone to the prosecutor under this number.</summary>
    private async Task<Guid> FiledAsync(Setup s, string? number)
    {
        var filingId = await StartAsync(s, s.SuspectNameId, s.SuspectArrestId);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, s.IncidentId, "Original report", "Text."));
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, number));
        return filingId;
    }

    private async Task<string?> StoredNumberAsync(Guid filingId)
    {
        await using var db = CreateDb();
        return await db.CaseFilings.Where(f => f.Id == filingId).Select(f => f.ProsecutorCaseNumber).SingleAsync();
    }

    [Theory]
    [InlineData("State v. Pseudovictim", "State v. [A.B.]")]
    [InlineData("CR-26-PSEUDOVICTIM-0412", "[Withheld]")]
    public async Task The_prosecutors_case_number_is_shown_with_the_victims_name_replaced_and_kept_when_it_comes_back(string stored, string replaced)
    {
        var s = await DualArrestAsync();
        var filingId = await FiledAsync(s, stored);
        _audit.Clear();
        Assert.Equal(stored, Assert.Single((await FilingsAsync(s)).Filings).ProsecutorCaseNumber);
        Assert.Contains(Rows(nameof(GetCaseFilingsQuery)), r => NamesPseudonym(r, s.PseudonymId));

        ActWith(NonHolder);
        var shown = Assert.Single((await FilingsAsync(s)).Filings).ProsecutorCaseNumber;
        Assert.Equal(replaced, shown);

        // The form sends back what it was shown: the number stays as recorded. Changed or cleared, it is refused on its field.
        await Send(new SetFilingCaseNumberCommand(filingId, shown));
        Assert.Equal(stored, await StoredNumberAsync(filingId));
        foreach (var sent in new[] { shown + "1", stored, null, "CR-26-0412" })
            foreach (var save in new IRequest[] { new SetFilingCaseNumberCommand(filingId, sent), new RecordFilingDecisionCommand(filingId, CaseFilings.Accepted, ProsecutorCaseNumber: sent) })
            {
                if (sent is null && save is RecordFilingDecisionCommand)
                    continue; // none sent with a decision leaves the number as it is
                var refused = Assert.Single((await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(save))).Errors);
                Assert.Equal(("ProsecutorCaseNumber", PseudonymScreens.TextWithheldMessage), (refused.PropertyName, refused.ErrorMessage));
            }
        await Send(new RecordFilingDecisionCommand(filingId, CaseFilings.Accepted, ProsecutorCaseNumber: shown));
        Assert.Equal(stored, await StoredNumberAsync(filingId));

        ActWith(Holder);
        await Send(new SetFilingCaseNumberCommand(filingId, "CR-26-0412"));
        Assert.Equal("CR-26-0412", await StoredNumberAsync(filingId));
    }

    /// <summary>
    /// A case is called after its defendant, whom the filing names beside it. Where the victim has the same surname, a mark there would say so. What is the
    /// victim's alone is still replaced.
    /// </summary>
    /// <param name="middle">The defendant's middle name.</param>
    [Theory]
    [InlineData("Suspectson", null, "State v. Suspectson", null)]
    [InlineData("Suspectson", null, "State v. Dale Suspectson", null)]
    [InlineData("Suspectson", null, "SUSPECTSON-26-0412", null)]
    [InlineData("McSuspect", null, "State v. Dale McSuspect", null)]
    [InlineData("Suspectson", null, "State v. Suspectson (Alma)", "State v. Suspectson ([A.B.])")]
    [InlineData("Suspectson", null, "In re Alma Suspectson", "In re [A.B.]")]
    [InlineData("Suspectson", null, "SUSPECTSON-ALMA-26", "[Withheld]")]
    // The victim is called by the defendant's middle name, and has a surname with both their first name and their surname in it.
    [InlineData("Suspectson", "Alma", "In re Alma Suspectson", "In re [A.B.]")]
    [InlineData("Suspectson", "Alma", "In re Suspectson, Alma", "In re [A.B.]")]
    [InlineData("Alma Suspectson", null, "In re Alma Alma Suspectson", "In re [A.B.]")]
    public async Task A_case_number_called_after_the_defendant_does_not_tell_that_the_victim_has_their_surname(
        string surname, string? middle, string number, string? replaced)
    {
        var s = await DualArrestAsync();
        await using (var db = CreateDb())
        {
            await db.Names.Where(n => n.Id == s.VictimNameId || n.Id == s.SuspectNameId).ExecuteUpdateAsync(x => x.SetProperty(n => n.LastOrBusinessName, surname));
            await db.Names.Where(n => n.Id == s.SuspectNameId).ExecuteUpdateAsync(x => x.SetProperty(n => n.MiddleName, middle));
        }
        var filingId = await FiledAsync(s, number);
        _audit.Clear();
        Assert.Equal(number, Assert.Single((await FilingsAsync(s)).Filings).ProsecutorCaseNumber);
        ActWith(NonHolder);

        var filing = Assert.Single((await FilingsAsync(s)).Filings);
        Assert.Equal((false, $"{surname}, Dale{(middle is null ? "" : $" {middle}")}", replaced ?? number), (filing.NameWithheld, filing.DefendantName, filing.ProsecutorCaseNumber));

        // The save goes by what was shown: one shown whole is corrected as any other is.
        if (replaced is null)
        {
            await Send(new SetFilingCaseNumberCommand(filingId, "CR-26-0413"));
            Assert.Equal("CR-26-0413", await StoredNumberAsync(filingId));
            return;
        }
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SetFilingCaseNumberCommand(filingId, "CR-26-0413")));
        await Send(new SetFilingCaseNumberCommand(filingId, filing.ProsecutorCaseNumber));
        Assert.Equal(number, await StoredNumberAsync(filingId));
    }

    /// <summary>The victim is the defendant of this one, and the filing shows them by the pseudonym: the number does not name them either.</summary>
    [Fact]
    public async Task A_case_number_called_after_a_defendant_who_is_the_victim_is_replaced()
    {
        var s = await DualArrestAsync();
        var filingId = await StartAsync(s, s.VictimNameId, s.VictimArrestId);
        await using (var db = CreateDb())
            await db.CaseFilings.Where(f => f.Id == filingId).ExecuteUpdateAsync(x => x.SetProperty(f => f.ProsecutorCaseNumber, "State v. Pseudovictim"));
        ActWith(NonHolder);

        var filing = Assert.Single((await FilingsAsync(s)).Filings);

        Assert.Equal((true, "State v. [A.B.]"), (filing.NameWithheld, filing.ProsecutorCaseNumber));
    }

    [Fact]
    public async Task A_prosecutors_case_number_that_names_nobody_is_shown_and_corrected_as_before()
    {
        var s = await DualArrestAsync();
        var filingId = await FiledAsync(s, "CR-26-0412");
        ActWith(NonHolder);
        Assert.Equal("CR-26-0412", Assert.Single((await FilingsAsync(s)).Filings).ProsecutorCaseNumber);
        await Send(new SetFilingCaseNumberCommand(filingId, "CR-26-0413"));
        Assert.Equal("CR-26-0413", await StoredNumberAsync(filingId));
        await Send(new SetFilingCaseNumberCommand(filingId, null));
        Assert.Null(await StoredNumberAsync(filingId));
        await Send(new RecordFilingDecisionCommand(filingId, CaseFilings.Accepted, ProsecutorCaseNumber: "M-26-1182"));
        Assert.Equal("M-26-1182", await StoredNumberAsync(filingId));
    }

    /// <summary>
    /// A filing has no version, so a form opened while the victim had a pseudonym is not stale once it is withdrawn, and nothing is replaced any
    /// more: what the form was shown in place of the victim's details would be saved over them.
    /// </summary>
    [Theory]
    [InlineData("Statement of Alma Pseudovictim to follow.", "Statement of [A.B.] to follow.")]
    [InlineData("Call 512-555-0147 for the statement.", "Call [Withheld] for the statement.")]
    public async Task A_filing_form_opened_before_the_pseudonym_was_withdrawn_does_not_save_what_stood_for_the_victim(string stored, string replaced)
    {
        var s = await DualArrestAsync();
        var draftId = await StartAsync(s, s.SuspectNameId, s.SuspectArrestId);
        var item = Assert.Single((await FilingsAsync(s)).Filings).Checklist[0].ItemCode;
        Task SaveAsync(string? note) => UpdateAsync(s, draftId, s.SuspectNameId, s.SuspectArrestId, CaseFilings.InCustody,
            [new FilingChecklistInput(item, CaseFilings.ChecklistPending, note)]);
        async Task<string?> NoteAsync() => (await FilingsAsync(s)).Filings.Single(f => f.Id == draftId).Checklist.Single(c => c.ItemCode == item).Note;
        await SaveAsync(stored);
        var filedId = await FiledAsync(s, stored);
        ActWith(NonHolder);
        Assert.Equal(replaced, await NoteAsync());
        Assert.Equal(replaced, (await FilingsAsync(s)).Filings.Single(f => f.Id == filedId).ProsecutorCaseNumber);

        ActWith(Holder);
        await Send(new WithdrawVictimPseudonymCommand(s.PseudonymId, null, "Recorded in error."));

        // Whoever sends it: a form of a holder's shows the text whole, so what stands for it can only be somebody else's copy, or typed.
        foreach (var permissions in new[] { NonHolder, Holder })
        {
            ActWith(permissions);
            foreach (var sent in new[] { replaced, replaced + " Soon." })
            {
                async Task<(string, string)> RefusedAsync(Func<Task> save)
                {
                    var refused = Assert.Single((await Assert.ThrowsAsync<FluentValidation.ValidationException>(save)).Errors);
                    return (refused.PropertyName, refused.ErrorMessage);
                }
                var message = replaced.Contains(PseudonymText.Withheld) ? PseudonymScreens.TextOutdatedMessage : PseudonymScreens.PseudonymOutdatedMessage;
                Assert.Equal(("Checklist[0].Note", message), await RefusedAsync(() => SaveAsync(sent)));
                Assert.Equal(("ProsecutorCaseNumber", message), await RefusedAsync(() => Send(new SetFilingCaseNumberCommand(filedId, sent))));
                Assert.Equal(("ProsecutorCaseNumber", message), await RefusedAsync(
                    () => Send(new RecordFilingDecisionCommand(filedId, CaseFilings.Accepted, ProsecutorCaseNumber: sent))));
            }
            Assert.Equal(stored, await NoteAsync());
            Assert.Equal(stored, await StoredNumberAsync(filedId));
        }

        // Read again, the text is whole, and is changed as any other is.
        ActWith(NonHolder);
        await SaveAsync(await NoteAsync() + " Soon.");
        Assert.Equal(stored + " Soon.", await NoteAsync());
    }

    /// <summary>A pseudonym typed where nothing was recorded, or that the note already held, is no copy of anything.</summary>
    [Fact]
    public async Task After_a_withdrawal_a_note_that_held_no_details_or_the_pseudonym_itself_saves_as_before()
    {
        var s = await DualArrestAsync();
        var draftId = await StartAsync(s, s.SuspectNameId, s.SuspectArrestId);
        var items = Assert.Single((await FilingsAsync(s)).Filings).Checklist.Select(c => c.ItemCode).ToList();
        Task SaveAsync(string? first, string? second) => UpdateAsync(s, draftId, s.SuspectNameId, s.SuspectArrestId, CaseFilings.InCustody,
            [new FilingChecklistInput(items[0], CaseFilings.ChecklistPending, first), new FilingChecklistInput(items[1], CaseFilings.ChecklistPending, second)]);
        await SaveAsync("Interview of [A.B.] on Friday.", null);
        await Send(new WithdrawVictimPseudonymCommand(s.PseudonymId, null, "Recorded in error."));
        ActWith(NonHolder);

        await SaveAsync("Interview of [A.B.] on Monday.", "Ask [A.B.] about it.");

        var checklist = Assert.Single((await FilingsAsync(s)).Filings).Checklist;
        Assert.Equal(("Interview of [A.B.] on Monday.", "Ask [A.B.] about it."),
            (checklist.Single(c => c.ItemCode == items[0]).Note, checklist.Single(c => c.ItemCode == items[1]).Note));
    }

    /// <summary>A pseudonym withdrawn and recorded again is one that anybody may type; the victim's name beside it is still kept as recorded.</summary>
    [Fact]
    public async Task A_pseudonym_that_was_withdrawn_and_recorded_again_can_be_typed_in_a_note()
    {
        var s = await DualArrestAsync();
        var draftId = await StartAsync(s, s.SuspectNameId, s.SuspectArrestId);
        var item = Assert.Single((await FilingsAsync(s)).Filings).Checklist[0].ItemCode;
        Task SaveAsync(string? note) => UpdateAsync(s, draftId, s.SuspectNameId, s.SuspectArrestId, CaseFilings.InCustody,
            [new FilingChecklistInput(item, CaseFilings.ChecklistPending, note)]);
        await SaveAsync("Statement to follow.");
        await Send(new WithdrawVictimPseudonymCommand(s.PseudonymId, null, "Recorded in error."));
        Guid involvement;
        await using (var db = CreateDb())
            involvement = await db.VictimPseudonyms.Where(p => p.Id == s.PseudonymId).Select(p => p.InvolvementId).SingleAsync();
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 21)));
        ActWith(NonHolder);

        await SaveAsync("Ask [A.B.] about it.");

        Assert.Equal("Ask [A.B.] about it.", Assert.Single((await FilingsAsync(s)).Filings).Checklist.Single(c => c.ItemCode == item).Note);
    }

    [Fact]
    public async Task The_names_own_list_of_records_withholds_a_filing_that_says_which_incident_the_victim_is_on()
    {
        var s = await DualArrestAsync();
        await StartAsync(s, s.VictimNameId, s.VictimArrestId);
        await StartAsync(s, s.SuspectNameId, s.SuspectArrestId);
        await Send(new RebuildReadModelsCommand());
        string incidentNumber;
        await using (var db = CreateDb())
            incidentNumber = await db.Incidents.Where(i => i.Id == s.IncidentId).Select(i => i.IncidentNum).SingleAsync();
        ActWith(NonHolder);

        var links = await Send(new GetNameLinksQuery(s.VictimNameId));

        Assert.DoesNotContain(links, l => l.Description.Contains(incidentNumber, StringComparison.Ordinal) || l.RecordType == NameLinkRecordTypes.CaseFiling);
        // Their place on the report and the filing, each withheld and neither left out.
        Assert.Equal(2, links.Count(l => l.Description == GetNameLinksHandler.WithheldLink));
        Assert.Contains(await Send(new GetNameLinksQuery(s.SuspectNameId)), l => l.Description == $"Filing 2 on incident {incidentNumber}");

        // Nor may they move it to another name: a right guess at who it is against is answered as a wrong one.
        var filingId = (await FilingsAsync(s)).Filings.Single(f => f.Number == 1).Id;
        var target = await CreateNameAsync("Elsewhere", "Pat", VictimBorn);
        async Task<string> RefusedAsync(Guid from) => (await Assert.ThrowsAsync<DomainException>(
            () => Send(new RelinkNameRecordCommand(NameLinkRecordTypes.CaseFiling, filingId, from, target, "Wrong person.")))).Message;
        Assert.Equal(await RefusedAsync(s.SuspectNameId), await RefusedAsync(s.VictimNameId));
        Assert.Equal(s.VictimNameId, await DefendantOfAsync(filingId));

        // Nor somebody else's filing meanwhile: moved to the victim, it would be shown by the pseudonym, which says whose record that is.
        var otherId = (await FilingsAsync(s)).Filings.Single(f => f.Number == 2).Id;
        foreach (var (from, to) in new[] { (s.SuspectNameId, s.VictimNameId), (s.SuspectNameId, target), (target, s.VictimNameId) })
            Assert.Equal(RelinkNameRecordHandler.HeldCode, (await Assert.ThrowsAsync<DomainException>(
                () => Send(new RelinkNameRecordCommand(NameLinkRecordTypes.CaseFiling, otherId, from, to, "Wrong person.")))).Code);
        Assert.Equal(s.SuspectNameId, await DefendantOfAsync(otherId));

        ActWith(Holder);
        Assert.Contains(await Send(new GetNameLinksQuery(s.VictimNameId)), l => l.Description == $"Filing 1 on incident {incidentNumber}");
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.CaseFiling, filingId, s.VictimNameId, target, "Wrong person."));
        Assert.Equal(target, await DefendantOfAsync(filingId));
    }

    /// <summary>
    /// The change row of a filing moved to another name is the filing's, though typed as a case's, and says no incident: it named
    /// both name records to a reader of the log who may not see the victim's.
    /// </summary>
    [Fact]
    public async Task The_audit_log_withholds_a_filing_against_the_victim_moved_from_one_name_record_to_another()
    {
        var s = await DualArrestAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", VictimBorn);
        var filingId = await StartAsync(s, s.VictimNameId, s.VictimArrestId);
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.CaseFiling, filingId, s.VictimNameId, duplicate, "A second record."));
        async Task<AuditLogEntryDto> MovedAsync() => Assert.Single((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(
            FromUtc: DateTime.UtcNow.AddDays(-2), ToUtc: DateTime.UtcNow.AddDays(2), PageSize: 200)))).Items, r => r.AggregateId == filingId && r.ActionType == "NameLinkMoved");

        Assert.Contains(duplicate.ToString(), (await MovedAsync()).Payload, StringComparison.OrdinalIgnoreCase);
        ActWith(NonHolder);
        var withheld = await MovedAsync();
        Assert.Equal((true, string.Empty), (withheld.VictimPseudonymWithheld, withheld.Payload));

        // It is stamped with the incident now; one written before is withheld as well.
        await using var db = CreateDb();
        var row = db.AuditLogReadModels.Where(r => r.Id == withheld.Id);
        Assert.Equal(s.IncidentId, (await row.SingleAsync()).RestrictedRecordId);
        await row.ExecuteUpdateAsync(r => r.SetProperty(x => x.RestrictedRecordId, (Guid?)null));
        Assert.Equal((true, string.Empty), ((await MovedAsync()).VictimPseudonymWithheld, (await MovedAsync()).Payload));

        // On a report sealed since, no filter finds it (3.3 D25), nor does the list to filter by offer what it was.
        await SealAsync(RestrictableRecordTypes.Incident, s.IncidentId);
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Permissions.Agency.Where(p => p != Permissions.RestrictedSealed).ToHashSet());
        var sealedSince = await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(
            ActionType: "NameLinkMoved", FromUtc: DateTime.UtcNow.AddDays(-2), ToUtc: DateTime.UtcNow.AddDays(2), PageSize: 200)));
        Assert.Empty(sealedSince.Items);
        Assert.DoesNotContain("NameLinkMoved", sealedSince.AvailableActionTypes);
    }

    /// <param name="room">How many characters of <paramref name="ending"/> fit in the task's instructions.</param>
    [Theory]
    [InlineData(" Ms Pseudovictim must sign the statement.", 10, "a Ms…")]
    [InlineData(" Ms was born February 17, 1983, so correct the form.", 27, "a Ms was born…")]
    [InlineData(" Ms was born February 17,\r\n1983, so correct the form.", 28, "a Ms was born…")]
    [InlineData("\nPseudovictim must sign the statement.", 10, "a…")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaa", 10, "aaaaaaaaaa…")] // no space to cut at: not left out whole
    public async Task The_task_a_returned_filing_leaves_never_ends_inside_a_detail_of_the_victims(string ending, int room, string expected)
    {
        var s = await DualArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, s.IncidentId, "Original report", "Text."));
        var filingId = await StartAsync(s, s.VictimNameId, s.VictimArrestId);
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));
        const string lead = "Prosecutor returned filing 1: ";
        var note = new string('a', CaseTask.MaxInstructionsLength - lead.Length - room) + ending;

        await Send(new RecordFilingDecisionCommand(filingId, CaseFilings.Returned, Note: note, TaskTypeCode: "WitnessInterview",
            TaskDueOn: DateOnly.FromDateTime(TestAgencyTime.Now).AddDays(7)));

        await using var db = CreateDb();
        var instructions = await db.CaseTasks.Where(t => t.CaseId == s.CaseId).Select(t => t.Instructions).SingleAsync();
        Assert.EndsWith(expected, instructions);
        Assert.InRange(instructions.Length, CaseTask.MaxInstructionsLength - room, CaseTask.MaxInstructionsLength);
    }

    [Fact]
    public async Task The_prints_show_the_pseudonym_themselves_and_name_no_reveal()
    {
        var s = await DualArrestAsync();
        await StartAsync(s, s.VictimNameId, s.VictimArrestId);
        await Send(new RebuildReadModelsCommand());
        long number;
        await using (var db = CreateDb())
            number = await db.Incidents.Where(i => i.Id == s.IncidentId).Select(i => i.RecordNumber).SingleAsync();
        _audit.Clear();

        var text = string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintCaseReportCommand(IncidentRecordNumber: number))));

        Assert.Contains("A.B. (pseudonym)", text);
        Assert.DoesNotContain("Pseudovictim", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_audit.Entries, r => NamesPseudonym(r, s.PseudonymId));
    }

    [Fact]
    public async Task What_a_prosecutor_has_not_received_is_listed_with_the_victims_details_replaced()
    {
        var s = await DualArrestAsync();
        var filingId = await StartAsync(s, s.SuspectNameId, s.SuspectArrestId);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, s.IncidentId, "Original report", "Text."));
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, s.IncidentId, "Statement of Pseudovictim", "Text."));
        // The label is cut at 80 characters, here inside the name.
        await Send(new LogCaseActivityCommand(s.CaseId, "WitnessInterview", TestAgencyTime.Now.AddHours(-1),
            "Spoke at length by telephone about the events of that evening with Ms Pseudovictim at 512-555-0147.", null));
        ActWith(NonHolder);

        var undisclosed = Assert.Single((await FilingsAsync(s)).Filings).Undisclosed;

        Assert.Equal(2, undisclosed.Count);
        Assert.DoesNotContain("Pseudo", Json(undisclosed), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(undisclosed, u => u.Label.EndsWith(": Statement of [A.B.]", StringComparison.Ordinal));
    }
}

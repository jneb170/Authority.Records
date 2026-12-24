using FluentValidation;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Arrests;

/// <summary>
/// Post-MVP item 6, PR 2: a juvenile's parent who is also a protected victim of the report the arrest is linked to. A reader without
/// <c>records.pseudonym</c> sees them in the custody section as in a narrative of the arrest, and a save of what they were shown changes nothing.
/// </summary>
public sealed class JuvenileCustodyPseudonymTests : ArrestCustodyHarness
{
    private const string Mother = "Alma Pseudovictim";
    private const string Note = "Reached Alma Pseudovictim at work.";
    private static readonly IReadOnlySet<string> Holder = Permissions.All.ToHashSet();
    private static readonly IReadOnlySet<string> NonHolder = Permissions.All.Except([Permissions.RecordsPseudonym]).ToHashSet();

    private readonly CapturingAuditWriter _audit = new();

    public JuvenileCustodyPseudonymTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
    }

    /// <summary>A juvenile's arrest linked to the report on which their mother is a victim with the pseudonym "A.B.", released to her.</summary>
    private async Task<(Guid ArrestId, Guid PseudonymId)> ReleasedToTheVictimAsync()
    {
        var arrestId = await ArrestAsync(born: new DateTime(2012, 3, 1));
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-JCP"));
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrestId, UserA));
            await db.SaveChangesAsync();
        }
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 6, 10)));
        Now = ArrestedAt.AddHours(5);
        await SaveAsync(arrestId, Home(Mother, Note, Mother));
        return (arrestId, pseudonymId);
    }

    private static SaveArrestCustodyCommand Home(string? parent, string? note, string? releasedTo, bool? promised = null) =>
        new(Guid.Empty, null, ArrestCustodyAnswers.ReleasedToAdult, ReleasedAt: At(ArrestedAt.AddHours(3)), Juvenile: new(
            ParentName: parent, ParentRelation: JuvenileAdults.Parent, ParentNote: note, ReleasedToName: releasedTo, ReleasedToRelation: JuvenileAdults.Parent,
            ReturnPromised: promised));

    private async Task<(string? Parent, string? Note, string? ReleasedTo)> StoredAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        var c = await db.ArrestCustodies.AsNoTracking().SingleAsync(x => x.ArrestId == arrestId);
        return (c.ParentName, c.ParentNote, c.ReleasedToName);
    }

    private bool TrueNameRecorded(string request, Guid pseudonymId) =>
        _audit.Entries.Any(e => e.RequestName == request && e.Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId)));

    [Fact]
    public async Task A_parent_who_is_a_protected_victim_is_shown_by_the_pseudonym_and_their_true_name_to_a_holder_is_audited()
    {
        var (arrestId, pseudonymId) = await ReleasedToTheVictimAsync();

        var held = (await ReadAsync(arrestId)).Juvenile!;
        Assert.Equal((Mother, Note, Mother), (held.ParentName, held.ParentNote, held.ReleasedToName));
        Assert.Empty(held.VictimWithheldIn);
        // Not cleared before: this read repeats the one the save ended with, so one row stands for both.
        Assert.True(TrueNameRecorded(nameof(GetArrestCustodyQuery), pseudonymId));

        _audit.Clear();
        ActWith(NonHolder);
        var shown = (await ReadAsync(arrestId)).Juvenile!;
        Assert.Equal(("[A.B.]", "Reached [A.B.] at work.", "[A.B.]"), (shown.ParentName, shown.ParentNote, shown.ReleasedToName));
        Assert.Equal([ArrestCustodyFields.ParentName, ArrestCustodyFields.ParentNote, ArrestCustodyFields.ReleasedToName], shown.VictimWithheldIn);
        Assert.False(shown.NamesWithheld);
        Assert.False(TrueNameRecorded(nameof(GetArrestCustodyQuery), pseudonymId));
    }

    [Fact]
    public async Task What_was_shown_is_sent_back_and_stays_as_recorded_and_any_other_text_is_refused_alike()
    {
        var (arrestId, _) = await ReleasedToTheVictimAsync();
        ActWith(NonHolder);

        // Another part of the record is changed, with the texts as they were shown.
        var saved = await SaveAsync(arrestId, Home("[A.B.]", "Reached [A.B.] at work.", "[A.B.]", promised: true));
        Assert.True(saved.Juvenile!.ReturnPromised);
        Assert.Equal((Mother, Note, Mother), await StoredAsync(arrestId));

        foreach (var guess in (string?[])[Mother, "Somebody Else", null])
        {
            async Task<string> RefusedAsync(SaveArrestCustodyCommand what)
            {
                var failure = Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(arrestId, what))).Errors);
                // By the code its row is left out of what the audit log shows a reader who may not see the name.
                Assert.Equal((PseudonymScreens.TextWithheldMessage, PseudonymScreens.TextWithheldCode), (failure.ErrorMessage, failure.ErrorCode));
                return failure.PropertyName;
            }
            Assert.Equal("Juvenile.ParentName", await RefusedAsync(Home(guess, "Reached [A.B.] at work.", "[A.B.]")));
            Assert.Equal("Juvenile.ParentNote", await RefusedAsync(Home("[A.B.]", guess, "[A.B.]")));
            Assert.Equal("Juvenile.ReleasedToName", await RefusedAsync(Home("[A.B.]", "Reached [A.B.] at work.", guess)));
        }
        Assert.Equal((Mother, Note, Mother), await StoredAsync(arrestId));

        // The record is not taken back with the victim in it (by the exception's type its row is left out of the audit log, as by the code above); a save that says nothing of a juvenile's parts leaves them.
        Assert.Equal("arrest.custody.answer", (await Assert.ThrowsAsync<HiddenCustodyNameException>(() => SaveAsync(arrestId, new(arrestId, null, null)))).Code);
        await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.ReleasedToAdult, ReleasedAt: At(ArrestedAt.AddHours(4))));
        Assert.Equal((Mother, Note, Mother), await StoredAsync(arrestId));

        // Whom the juvenile was released to goes with the answer that asks it, so another answer waits for one who may see the name.
        foreach (var parts in (JuvenileCustodyInput?[])[new(ParentName: "[A.B.]", ParentNote: "Reached [A.B.] at work."), null])
            Assert.Equal("arrest.custody.answer", (await Assert.ThrowsAsync<HiddenCustodyNameException>(() =>
                SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.ProcessingOffice, Juvenile: parts)))).Code);
        Assert.Equal((Mother, Note, Mother), await StoredAsync(arrestId));
        ActWith(Holder);
        await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.ProcessingOffice, Juvenile: new(ParentName: Mother, ParentNote: Note)));
        Assert.Equal((Mother, Note, null), await StoredAsync(arrestId));
    }

    [Fact]
    public async Task A_name_that_is_no_victims_is_changed_as_before()
    {
        var (arrestId, _) = await ReleasedToTheVictimAsync();
        await SaveAsync(arrestId, Home("Cole Grandfather", "Left a message.", Mother));
        ActWith(NonHolder);
        Assert.Equal([ArrestCustodyFields.ReleasedToName], (await ReadAsync(arrestId)).Juvenile!.VictimWithheldIn);
        await SaveAsync(arrestId, Home("Cole Grandfather Sr", null, "[A.B.]"));
        Assert.Equal(("Cole Grandfather Sr", null, Mother), await StoredAsync(arrestId));
    }

    /// <summary>Loaded while the pseudonym was in force, a form holds "[A.B.]", which would be saved as the name once nothing is replaced.</summary>
    [Fact]
    public async Task A_form_loaded_before_the_pseudonym_was_withdrawn_is_refused_as_stale()
    {
        var (arrestId, pseudonymId) = await ReleasedToTheVictimAsync();
        ActWith(NonHolder);
        var loaded = (await ReadAsync(arrestId)).Version;
        ActWith(Holder);
        await Send(new WithdrawVictimPseudonymCommand(pseudonymId, null, "Recorded in error."));
        ActWith(NonHolder);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(Home("[A.B.]", "Reached [A.B.] at work.", "[A.B.]") with { ArrestId = arrestId, ExpectedVersion = loaded }));
        Assert.Equal(Mother, (await ReadAsync(arrestId)).Juvenile!.ParentName);
    }

    /// <summary>Taken off the incident, the arrest is shown under none of its pseudonyms, as after a withdrawal.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_form_loaded_before_the_arrest_was_unlinked_is_refused_as_stale(bool byThePage)
    {
        var (arrestId, _) = await ReleasedToTheVictimAsync();
        ActWith(NonHolder);
        var loaded = (await ReadAsync(arrestId)).Version;
        ActWith(Holder);
        await UnlinkAsync(arrestId, byThePage);
        ActWith(NonHolder);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(Home("[A.B.]", "Reached [A.B.] at work.", "[A.B.]") with { ArrestId = arrestId, ExpectedVersion = loaded }));
        Assert.Equal((Mother, Note, Mother), await StoredAsync(arrestId));
    }

    /// <summary>One who is shown the pseudonym would read the name once the arrest is off the incident, so they cannot take it off.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_one_who_may_see_the_name_takes_the_arrest_off_the_incident(bool byThePage)
    {
        var (arrestId, _) = await ReleasedToTheVictimAsync();
        ActWith(NonHolder);
        Assert.Equal(JuvenileCustody.LinkHeldCode, (await Assert.ThrowsAsync<DomainException>(() => UnlinkAsync(arrestId, byThePage))).Code);
        Assert.Equal("[A.B.]", (await ReadAsync(arrestId)).Juvenile!.ParentName);

        // With nothing of the victim's in the record, nothing is taken away.
        ActWith(Holder);
        await SaveAsync(arrestId, Home("Cole Grandfather", null, "Cole Grandfather"));
        ActWith(NonHolder);
        await UnlinkAsync(arrestId, byThePage);
        await using var db = CreateDb();
        Assert.False(await db.IncidentArrestLinks.AnyAsync(l => l.ArrestId == arrestId));
    }

    /// <summary>One save can take the arrest off several incidents, and the record may name the victim of any of them.</summary>
    [Theory]
    [InlineData(Mother)]
    [InlineData("Nora Othervictim")]
    public async Task A_victim_of_either_incident_left_in_one_save_keeps_the_arrest_there(string named)
    {
        var (arrestId, _) = await ReleasedToTheVictimAsync();
        await LinkedWithVictimAsync(arrestId, "Othervictim", "Nora", "C.D.");
        await SaveAsync(arrestId, Home(named, null, named));
        await using var db = CreateDb();
        var both = await db.IncidentArrestLinks.Where(l => l.ArrestId == arrestId).Select(l => l.IncidentId).ToArrayAsync();
        Assert.Equal(2, both.Length);

        ActWith(NonHolder);
        Assert.Equal(JuvenileCustody.LinkHeldCode, (await Assert.ThrowsAsync<DomainException>(() => SavePageAsync(arrestId, null, both))).Code);
        ActWith(Holder);
        await SavePageAsync(arrestId, null, both);
        Assert.False(await db.IncidentArrestLinks.AnyAsync(l => l.ArrestId == arrestId));
    }

    /// <summary>
    /// Unlinked, the primary incident stays the arrest's and its pseudonyms with it. A save that sets another or none is then what takes the arrest
    /// off the incident, with no link to remove.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_primary_incident_with_no_link_is_left_as_a_linked_one_is(bool forAnother)
    {
        var (arrestId, _) = await ReleasedToTheVictimAsync();
        Guid incidentId;
        await using (var db = CreateDb())
            incidentId = await db.IncidentArrestLinks.Where(l => l.ArrestId == arrestId).Select(l => l.IncidentId).SingleAsync();
        Guid? other = forAnother ? await CreateIncidentAsync(number: NextIncidentNumber("26-JCP")) : null;
        await SavePageAsync(arrestId, incidentId);

        ActWith(NonHolder);
        await Send(new UnlinkArrestFromIncidentCommand(arrestId, incidentId));
        var loaded = await ReadAsync(arrestId);
        Assert.Equal("[A.B.]", loaded.Juvenile!.ParentName);
        Assert.Equal(JuvenileCustody.LinkHeldCode, (await Assert.ThrowsAsync<DomainException>(() => SavePageAsync(arrestId, other))).Code);
        await SavePageAsync(arrestId, incidentId);
        Assert.Equal("[A.B.]", (await ReadAsync(arrestId)).Juvenile!.ParentName);

        ActWith(Holder);
        await SavePageAsync(arrestId, other);
        ActWith(NonHolder);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(Home("[A.B.]", "Reached [A.B.] at work.", "[A.B.]") with { ArrestId = arrestId, ExpectedVersion = loaded.Version }));
        Assert.Equal((Mother, Note, Mother), await StoredAsync(arrestId));
    }

    /// <summary>
    /// Once the arrest is no juvenile's, one who may see neither juveniles' records nor victims' names is shown no name at all (D4), and their
    /// answer still takes no victim's name with it.
    /// </summary>
    [Fact]
    public async Task One_from_whom_all_the_names_are_withheld_does_not_drop_the_victims_either()
    {
        var (arrestId, _) = await ReleasedToTheVictimAsync();
        await BornAsync(arrestId, new DateTime(1980, 1, 1));
        var jail = new SaveArrestCustodyCommand(arrestId, null, ArrestCustodyAnswers.Jail, Juvenile: new());
        ActWith(NonHolder.Except([Permissions.RestrictedJuvenile]).ToHashSet());
        var shown = (await ReadAsync(arrestId)).Juvenile!;
        Assert.Equal((true, null, 0), (shown.NamesWithheld, shown.ReleasedToName, shown.VictimWithheldIn.Count));
        var refused = await Assert.ThrowsAsync<HiddenCustodyNameException>(() => SaveAsync(arrestId, jail));
        Assert.Equal("arrest.custody.answer", refused.Code);
        Assert.DoesNotContain("pseudonym", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("victim", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((Mother, Note, Mother), await StoredAsync(arrestId));

        // Under the answer that keeps it, the rest is saved; a name that is no victim's goes with another answer (JuvenileCustodyFlowTests).
        await SaveAsync(arrestId, Home(null, null, null));
        Assert.Equal((Mother, Note, Mother), await StoredAsync(arrestId));
    }

    /// <summary>Refused for a victim's name alone, the unlink would tell them that a relative they are shown the relation of is the victim.</summary>
    [Theory]
    [InlineData(Mother)]
    [InlineData("Cole Grandfather")]
    public async Task One_from_whom_all_the_names_are_withheld_is_not_told_whether_one_is_a_victims(string named)
    {
        var (arrestId, _) = await ReleasedToTheVictimAsync();
        await SaveAsync(arrestId, Home(named, null, named));
        await BornAsync(arrestId, new DateTime(1980, 1, 1));
        ActWith(NonHolder.Except([Permissions.RestrictedJuvenile]).ToHashSet());
        Assert.True((await ReadAsync(arrestId)).Juvenile!.NamesWithheld);
        foreach (var byThePage in (bool[])[false, true])
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => UnlinkAsync(arrestId, byThePage));
            Assert.Equal((JuvenileCustody.LinkHeldCode, JuvenileCustody.NamesKeptLinkHeldMessage), (refused.Code, refused.Message));
        }

        ActWith(Holder.Except([Permissions.RestrictedJuvenile]).ToHashSet());
        await UnlinkAsync(arrestId, byThePage: true);
        await using var db = CreateDb();
        Assert.False(await db.IncidentArrestLinks.AnyAsync(l => l.ArrestId == arrestId));
    }

    /// <summary>Only what a form was shown replaced makes it stale: not a save that keeps the incident, nor one that leaves an ordinary one.</summary>
    [Fact]
    public async Task Leaving_an_incident_with_no_pseudonym_leaves_an_open_custody_form_good()
    {
        var (arrestId, _) = await ReleasedToTheVictimAsync();
        var ordinary = await CreateIncidentAsync(number: NextIncidentNumber("26-JCP"));
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, ordinary, arrestId, UserA));
            await db.SaveChangesAsync();
        }
        ActWith(NonHolder);
        var loaded = (await ReadAsync(arrestId)).Version;
        await SavePageAsync(arrestId, null);
        await SavePageAsync(arrestId, null, ordinary);
        Assert.Equal(loaded, (await ReadAsync(arrestId)).Version);
    }

    /// <summary>The print puts the pseudonym in itself, for everybody, so nobody is recorded as shown the true name by it.</summary>
    [Fact]
    public async Task The_arrest_report_prints_the_pseudonym_for_a_holder_and_records_no_view_of_the_name()
    {
        var (arrestId, pseudonymId) = await ReleasedToTheVictimAsync();
        _audit.Clear();
        async Task<List<string?>> PrintedAsync() => (await Send(new PrintArrestReportCommand(arrestId))).Sections[0].Blocks
            .OfType<ReportFields>().SelectMany(f => f.Fields).Select(f => f.Value).ToList();

        var held = await PrintedAsync();
        Assert.DoesNotContain(held, v => v?.Contains("Pseudovictim", StringComparison.Ordinal) == true);
        Assert.Contains("[A.B.]", held);
        Assert.False(TrueNameRecorded(nameof(PrintArrestReportCommand), pseudonymId));
        ActWith(NonHolder);
        Assert.Equal(held, await PrintedAsync());
    }

    [Fact]
    public async Task The_new_arrest_form_is_told_the_laws_age_and_not_the_one_the_agency_keeps_records_by()
    {
        Assert.Equal(17, (await Send(new GetClientSettingsQuery())).JuvenileCustodyUnderAge);
        await SettingAsync(ConfigurationKeys.AdultCriminalAge, "18");
        Assert.Equal(17, (await Send(new GetClientSettingsQuery())).JuvenileCustodyUnderAge);
    }
}

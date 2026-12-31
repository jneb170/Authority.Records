using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Arrests;

/// <summary>
/// Post-MVP item 6, PR 1: the custody record of a person taken into custody as a juvenile, whose arrest that is, the juvenile's own clocks,
/// and the list's filters, which never disagree with them.
/// </summary>
public sealed class JuvenileCustodyFlowTests : ArrestCustodyHarness
{
    // Fourteen on the day of the arrest.
    private static readonly DateTime Born = new(2012, 3, 1);
    private static readonly SaveArrestCustodyCommand AtOffice = new(Guid.Empty, null, ArrestCustodyAnswers.ProcessingOffice);
    private static readonly SaveArrestCustodyCommand Home = new(Guid.Empty, null, ArrestCustodyAnswers.ReleasedToAdult);
    private static readonly SaveArrestCustodyCommand Detained = new(Guid.Empty, null, ArrestCustodyAnswers.JuvenileFacility);

    private Task<Guid> JuvenileAsync(string? type = null, bool noInstant = false, bool timeUnknown = false, DateTime? arrestedAtUtc = null) =>
        ArrestAsync(type: type, noInstant: noInstant, timeUnknown: timeUnknown, arrestedAtUtc: arrestedAtUtc, born: Born);

    private static CustodyTime After(double hours) => At(ArrestedAt.AddHours(hours));

    private async Task<string?> StateAsync(Guid arrestId, string kind) => (await ReadAsync(arrestId)).Juvenile!.Clocks.SingleOrDefault(c => c.Kind == kind)?.State;

    private async Task<Guid> ItemAsync(string picklist, string label, Guid? agencyId = null)
    {
        var item = new PicklistItem(JurisdictionId, agencyId ?? AgencyA, picklist, label.Replace(" ", ""), label, 0, isSystemDefault: false);
        await using var db = CreateDb();
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task<string?> RefusedAsync(Guid arrestId, SaveArrestCustodyCommand what)
    {
        var version = (await ReadAsync(arrestId)).Version;
        return (await Assert.ThrowsAsync<DomainException>(() => Send(what with { ArrestId = arrestId, ExpectedVersion = version }))).Code;
    }

    // ---- The record ----

    [Fact]
    public async Task A_juveniles_record_is_asked_for_saved_and_read_back()
    {
        var arrestId = await JuvenileAsync();
        Guid office = await ItemAsync(PicklistTypes.JuvenileProcessingOffice, "Station 1 juvenile room"),
            facility = await ItemAsync(PicklistTypes.JuvenileFacility, "Example County Juvenile Detention");
        Now = ArrestedAt.AddHours(30);

        var empty = await ReadAsync(arrestId);
        Assert.Equal(ArrestCustodyAnswers.ForJuvenile.Select(a => a.Code), empty.Answers.Select(a => a.Code));
        Assert.Equal(ArrestCustodyFields.AlwaysFor(juvenile: true), empty.AlwaysAsked);
        Assert.Empty(empty.Clocks);
        Assert.Equal((true, "Family Code 52.02(b)", null), (empty.Juvenile!.Applies, empty.Juvenile.NoticeLaw, empty.Juvenile.ParentName));
        Assert.Equal(JuvenileAdults.MustBeTold, empty.Juvenile.ParentRelations.Select(r => r.Code));
        Assert.Equal(JuvenileAdults.All.Count, empty.Juvenile.ReleaseRelations.Count);
        Assert.Equal(JuvenileCaseHandlings.All.Select(h => h.Code), empty.Juvenile.CaseHandlings.Select(h => h.Code));

        var details = new JuvenileCustodyInput(
            office, After(1), After(4), "Alex Doe", JuvenileAdults.Parent, After(1.5), "By telephone.", After(2), After(3), "Hon. R. Ortiz",
            FacilityId: facility, CaseHandling: JuvenileCaseHandlings.Referred, CaseHandledAt: After(28));
        var saved = (await SaveAsync(arrestId, Detained with { ReleasedAt = After(5), Juvenile = details })).Juvenile!;

        Assert.Equal((office, facility, "Alex Doe", "Parent", "By telephone.", "Hon. R. Ortiz", "Referred"),
            (saved.ProcessingOfficeId, saved.FacilityId, saved.ParentName, saved.ParentRelation, saved.ParentNote, saved.StatementWarnedBy, saved.CaseHandling));
        Assert.Equal((new DateTime(2026, 6, 15, 0, 30, 0), "CDT", ArrestedAt.AddHours(1)), (saved.ProcessingInAt!.At, saved.ProcessingInAt.Zone, saved.ProcessingInAt.AtUtc));
        Assert.Equal(ArrestedAt.AddHours(28), saved.CaseHandledAt!.AtUtc);
        Assert.Equal([("processing", "met"), ("parent-told", "met"), ("referral", "met")], saved.Clocks.Select(c => (c.Kind, c.State)));

        // Saved again as it was read it is the same record; a save that says nothing of the juvenile's parts leaves them.
        var version = (await ReadAsync(arrestId)).Version;
        Assert.Equal(version, (await SaveAsync(arrestId, Detained with { ReleasedAt = After(5), Juvenile = details })).Version);
        Assert.Equal(version, (await SaveAsync(arrestId, Detained with { ReleasedAt = After(5) })).Version);
        // But what only the former answer asked goes with it, and no answer clears it all.
        var home = (await SaveAsync(arrestId, Home with { ReleasedAt = After(5) })).Juvenile!;
        Assert.Equal((null, "Alex Doe", "Referred"), (home.FacilityId, home.ParentName, home.CaseHandling));
        var cleared = await SaveAsync(arrestId, new SaveArrestCustodyCommand(arrestId, null, null));
        Assert.Equal((null, null), (cleared.Juvenile!.ParentName, cleared.Juvenile.CaseHandling));
    }

    [Fact]
    public async Task What_a_juveniles_record_may_not_say_is_refused()
    {
        var arrestId = await JuvenileAsync();
        Assert.Equal("arrest.custody.answer", await RefusedAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail)));
        Assert.Equal("arrest.custody.processing-office", await RefusedAsync(arrestId,
            AtOffice with { Juvenile = new(ProcessingOfficeId: await ItemAsync(PicklistTypes.JuvenileProcessingOffice, "Theirs", AgencyB)) }));
        Assert.Equal("arrest.custody.juvenile-facility", await RefusedAsync(arrestId,
            Detained with { Juvenile = new(FacilityId: await ItemAsync(PicklistTypes.BookingFacility, "Example County Jail")) }));
        Assert.Equal("arrest.custody.parent-told-at", await RefusedAsync(arrestId, AtOffice with { Juvenile = new(ParentToldAt: After(2)) }));

        var adult = await ArrestAsync();
        Assert.Null((await ReadAsync(adult)).Juvenile);
        Assert.Equal("arrest.custody.answer", await RefusedAsync(adult, AtOffice));
        Assert.Equal("arrest.custody.parent-name", await RefusedAsync(adult, new(adult, null, ArrestCustodyAnswers.Jail, Juvenile: new(ParentName: "Alex Doe"))));
    }

    [Fact]
    public async Task A_time_that_happens_twice_is_asked_about_on_its_own_field()
    {
        // 1:15 AM on 1 November 2026, before the clocks go back.
        var arrestId = await JuvenileAsync(arrestedAtUtc: new DateTime(2026, 11, 1, 5, 15, 0, DateTimeKind.Utc));
        Now = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        await SettingAsync(ConfigurationKeys.AmbiguousLocalTime, "Ask");
        var twice = new DateTime(2026, 11, 1, 1, 30, 0);
        var asked = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(AtOffice with { ArrestId = arrestId, Juvenile = new(ParentToldAt: new(twice)) }));
        Assert.Equal("Juvenile.ParentToldAt", Assert.Single(asked.Errors).PropertyName);
        Assert.Equal("CST", (await SaveAsync(arrestId, AtOffice with { Juvenile = new(ParentToldAt: new(twice, AmbiguousTimeChoice.Standard)) })).Juvenile!.ParentToldAt!.Zone);
    }

    // ---- Whose arrest it is ----

    [Fact]
    public async Task A_grown_person_arrested_for_what_they_did_as_a_child_is_held_as_an_adult_and_their_arrest_stays_a_juveniles()
    {
        // Nineteen at the arrest, fifteen when it happened: 54.02(o) leaves them to the juvenile court, and no rule on a child in custody is about them.
        var grown = await ArrestAsync(OffenseLevel.StateJailFelony, born: new DateTime(2007, 3, 1), offenseOn: new DateOnly(2022, 6, 1));
        // Seventeen at the arrest, sixteen when it happened: still a child.
        var child = await ArrestAsync(OffenseLevel.StateJailFelony, born: new DateTime(2009, 6, 1), offenseOn: new DateOnly(2026, 5, 1));
        // Seventeen for both: an adult in Texas.
        var adult = await ArrestAsync(OffenseLevel.StateJailFelony, born: new DateTime(2009, 6, 1), offenseOn: new DateOnly(2026, 6, 10));

        Assert.Equal((false, true, false), ((await ReadAsync(grown)).Juvenile is not null, (await ReadAsync(child)).Juvenile is not null, (await ReadAsync(adult)).Juvenile is not null));
        var jailed = await SaveAsync(grown, new(grown, null, ArrestCustodyAnswers.Jail));
        Assert.Equal((ArrestCustodyAnswers.Jail, 0, null), (jailed.Answer, jailed.Clocks.Count, jailed.Warning));
        await using var db = CreateDb();
        Assert.Equal(new[] { grown, child }.Order(), (await db.RestrictedRecords.Where(r => r.RecordType == RestrictableRecordTypes.Arrest).Select(r => r.RecordId).ToListAsync()).Order());
    }

    [Fact]
    public async Task An_incident_the_arrest_is_only_linked_to_can_say_that_they_were_a_child()
    {
        var arrestId = await ArrestAsync(born: new DateTime(2009, 6, 1));
        Assert.Null((await ReadAsync(arrestId)).Juvenile);
        var incidentId = await CreateIncidentAsync();
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.OccurredOn, new DateTime(2026, 4, 1, 17, 0, 0, DateTimeKind.Utc)).SetProperty(i => i.OccurredOnOffsetMinutes, (short?)-300));
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrestId, UserA));
            await db.SaveChangesAsync();
        }
        Assert.True((await ReadAsync(arrestId)).Juvenile!.Applies);

        // Neither the arrest's date nor its primary incident tells it, so the file and the print go by the restriction.
        Now = ArrestedAt.AddHours(9);
        Assert.Equal([arrestId], await JuvenileDueAsync());
        var file = await Send(new ExportArrestListCommand(new GetArrestsPageQuery(JuvenileDue: true)));
        Assert.DoesNotContain("A26-0001", Encoding.UTF8.GetString(file.Content));
        Assert.DoesNotContain("A26-0001", Encoding.UTF8.GetString((await Send(new ExportArrestListCommand(new GetArrestsPageQuery()))).Content));
        var printed = await Send(new PrintArrestReportCommand(arrestId));
        Assert.Contains(printed.Sections[0].Blocks.OfType<ReportFields>().SelectMany(f => f.Fields),
            f => f.Label == "Person" && f.Value!.EndsWith("(JUVENILE)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_agency_that_keeps_seventeen_year_olds_records_as_juveniles_does_not_make_them_children()
    {
        await SettingAsync(ConfigurationKeys.AdultCriminalAge, "18");
        var arrestId = await ArrestAsync(born: new DateTime(2009, 6, 1));
        await using (var db = CreateDb())
            Assert.True(await db.RestrictedRecords.AnyAsync(r => r.RecordId == arrestId));
        Assert.Null((await ReadAsync(arrestId)).Juvenile);
        // Fifteen when it happened and eighteen at the arrest: restricted by the law's age too, and the juvenile court decides their detention.
        var grown = await ArrestAsync(OffenseLevel.StateJailFelony, born: new DateTime(2008, 6, 1), offenseOn: new DateOnly(2023, 9, 1));

        // By the law the first is an adult, so the magistrate's and the release limits are theirs, unanswered and in jail: no setting takes them away.
        foreach (var answered in (bool[])[false, true])
        {
            if (answered)
                foreach (var id in (Guid[])[arrestId, grown])
                    Assert.Equal(ArrestCustodyAnswers.Jail, (await SaveAsync(id, new(id, null, ArrestCustodyAnswers.Jail))).Answer);
            foreach (var (hours, magistrate, due, past) in ((double, string, bool, bool)[])
                     // The magistrate's limit is 48 hours, pointed out 24 before it; a misdemeanor's release limit is 24.
                     [(1, "running", false, false), (25, "due", true, true), (60, "past", true, true)])
            {
                Now = ArrestedAt.AddHours(hours);
                var clocks = (await ReadAsync(arrestId)).Clocks;
                Assert.Equal((2, magistrate), (clocks.Count, clocks.Single(c => c.Kind == "magistrate").State));
                Assert.Equal((due, past, past), ((await DueAsync()).Contains(arrestId), (await PastAsync()).Contains(arrestId), clocks.Any(c => c.State == "past")));
                Assert.Empty((await ReadAsync(grown)).Clocks);
                Assert.DoesNotContain(grown, (await DueAsync()).Concat(await PastAsync()));
            }
        }
        Assert.Empty(await JuvenileDueAsync());
        // Released, no limit is left.
        await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail, ReleasedAt: After(40)));
        Assert.Empty((await DueAsync()).Concat(await PastAsync()));
    }

    [Fact]
    public async Task A_date_of_birth_corrected_later_keeps_what_was_recorded_and_says_what_to_put_right()
    {
        var arrestId = await ArrestAsync();
        await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail));
        await BornAsync(arrestId, Born);

        var read = await ReadAsync(arrestId);
        Assert.StartsWith("This is a juvenile's arrest, and \"Taken to jail\" is for an adult's.", read.Warning);
        Assert.Contains(ArrestCustodyAnswers.Jail, read.Answers.Select(a => a.Code));
        Assert.True((await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail, Juvenile: new(ParentToldAt: After(0.5))))).Juvenile!.ParentToldAt is not null);
        Assert.Null((await SaveAsync(arrestId, Detained)).Warning);

        // And back: the parts stay to be seen and cleared, and nothing more is asked.
        await BornAsync(arrestId, new DateTime(1980, 1, 1));
        var adult = await ReadAsync(arrestId);
        Assert.Equal((false, 0), (adult.Juvenile!.Applies, adult.Juvenile.Clocks.Count));
        Assert.NotNull(adult.Juvenile.ParentToldAt);
        Assert.NotNull((await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail))).Juvenile);
        Assert.Null((await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail, Juvenile: new()))).Juvenile);
    }

    /// <summary>A hospital is an answer for both, and an adult there is asked for a magistrate: what was recorded is shown and kept (D4).</summary>
    [Fact]
    public async Task What_a_magistrate_did_at_a_hospital_is_still_shown_and_kept_once_the_arrest_is_a_juveniles()
    {
        var arrestId = await ArrestAsync();
        Now = ArrestedAt.AddHours(9);
        var method = await ItemAsync(PicklistTypes.CustodyReleaseMethod, "Example bond");
        var atHospital = new SaveArrestCustodyCommand(arrestId, null, ArrestCustodyAnswers.Hospital, PlaceName: "Example Hospital", MagistrateAt: After(3),
            MagistrateName: "Hon. R. Ortiz", ProbableCauseAt: After(2), ReleasedAt: After(5), ReleaseMethodId: method);
        await SaveAsync(arrestId, atHospital);
        await BornAsync(arrestId, Born);

        var read = await ReadAsync(arrestId);
        IReadOnlyList<string> FieldsOf(ArrestCustodyDto custody, string code) => custody.Answers.Single(a => a.Code == code).Fields;
        Assert.Equal(
            [ArrestCustodyFields.Place, ArrestCustodyFields.MedicalReleaseAt, ArrestCustodyFields.ReleasedAt, ArrestCustodyFields.MagistrateAt,
                ArrestCustodyFields.MagistrateName, ArrestCustodyFields.ProbableCauseAt, ArrestCustodyFields.ReleaseMethod],
            FieldsOf(read, ArrestCustodyAnswers.Hospital));
        Assert.DoesNotContain(read.Answers.Where(a => a.Code != ArrestCustodyAnswers.Hospital), a => a.Fields.Contains(ArrestCustodyFields.MagistrateAt));

        // A page sends back what it was told to show: something else is saved, and these stand. They may be cleared, not changed.
        var kept = await SaveAsync(arrestId, atHospital with { AffidavitWritten = true, Juvenile = new(ParentToldAt: After(1)) });
        Assert.Equal(("Hon. R. Ortiz", method, true), (kept.MagistrateName, kept.ReleaseMethodId, kept.MagistrateAt is not null && kept.ProbableCauseAt is not null));
        Assert.Equal("arrest.custody.magistrate-at", await RefusedAsync(arrestId, atHospital with { MagistrateAt = After(4) }));
        var cleared = await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Hospital, PlaceName: "Example Hospital"));
        Assert.Equal(ArrestCustodyAnswers.FieldsOf(ArrestCustodyAnswers.Hospital, juvenile: true), FieldsOf(cleared, ArrestCustodyAnswers.Hospital));
    }

    /// <summary>
    /// Somebody who gave a child's date of birth proves to be grown. No answer of a juvenile's says that the agency holds an adult, but the
    /// processing office, so the page has to say that the answer cannot stand.
    /// </summary>
    [Theory]
    [InlineData(ArrestCustodyAnswers.JuvenileFacility)]
    [InlineData(ArrestCustodyAnswers.ReleasedToAdult)]
    [InlineData(ArrestCustodyAnswers.School)]
    [InlineData(ArrestCustodyAnswers.ProcessingOffice)]
    public async Task A_juveniles_answer_on_what_proves_an_adults_arrest_is_pointed_out(string answer)
    {
        var arrestId = await JuvenileAsync();
        Now = ArrestedAt.AddHours(60);
        Assert.Null((await SaveAsync(arrestId, new(arrestId, null, answer))).Warning);
        await BornAsync(arrestId, new DateTime(1980, 1, 1));

        var read = await ReadAsync(arrestId);
        Assert.Equal($"The person was not taken into custody as a juvenile, and \"{ArrestCustodyAnswers.Label(answer)}\" is for one who was. Correct where they went.", read.Warning);
        Assert.Contains(answer, read.Answers.Select(a => a.Code));

        // Put right, the adult's limits count from the arrest.
        var corrected = await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail));
        Assert.Null(corrected.Warning);
        Assert.Equal(["past", "past"], corrected.Clocks.Select(c => c.State));
        Assert.Equal([arrestId], await PastAsync());
    }

    /// <summary>The names stay with those who may see juveniles' records in the audit log's old and new values, too.</summary>
    [Fact]
    public async Task The_relatives_names_in_the_audit_logs_values_are_for_who_may_see_juveniles()
    {
        var arrestId = await JuvenileAsync();
        Now = ArrestedAt.AddHours(9);
        ActWith(Permissions.All.ToHashSet());
        var names = new JuvenileCustodyInput(ParentName: "Quillon Parentname", ParentRelation: JuvenileAdults.Parent, ParentToldAt: After(1));
        await SaveAsync(arrestId, Home with { ReleasedAt = After(3), Juvenile = names });
        await BornAsync(arrestId, new DateTime(1980, 1, 1));

        Assert.Contains("Quillon Parentname", await ValuesShownAsync());
        ActWith(Permissions.All.Except([Permissions.RestrictedJuvenile]).ToHashSet());
        var shown = await ValuesShownAsync();
        Assert.DoesNotContain("Quillon", shown);
        Assert.Contains("\"Field\":\"ParentName\",\"Withheld\":true", shown);
    }

    private async Task<string> ValuesShownAsync() =>
        string.Concat((await Send(new GetJurisdictionAuditLogsQuery(new() { PageSize = 200, FromUtc = DateTime.UtcNow.AddDays(-1), ToUtc = DateTime.UtcNow.AddDays(1) })))
            .Items.Select(r => r.Payload));

    /// <summary>
    /// The arrest opens to everybody who reads arrests once it is no juvenile's: a date was corrected, or another person put on it. The names of
    /// a child's relatives stay with those who may see juveniles' records, and one who was not shown them does not clear them unawares.
    /// </summary>
    [Fact]
    public async Task Once_the_arrest_is_no_juveniles_the_relatives_names_are_shown_to_those_who_may_see_juveniles_only()
    {
        var arrestId = await JuvenileAsync();
        Now = ArrestedAt.AddHours(9);
        ActWith(Permissions.All.ToHashSet());
        var names = new JuvenileCustodyInput(ParentName: "Quillon Parentname", ParentRelation: JuvenileAdults.Parent, ParentToldAt: After(1), ParentNote: "Quillon called back.",
            ReleasedToName: "Quillon Adultname", ReleasedToRelation: JuvenileAdults.Parent);
        Assert.False((await SaveAsync(arrestId, Home with { ReleasedAt = After(3), Juvenile = names })).Juvenile!.NamesWithheld);
        await BornAsync(arrestId, new DateTime(1980, 1, 1));
        Assert.Equal(("Quillon Parentname", false), ((await ReadAsync(arrestId)).Juvenile!.ParentName, (await ReadAsync(arrestId)).Juvenile!.NamesWithheld));

        ActWith(Permissions.All.Except([Permissions.RestrictedJuvenile]).ToHashSet());
        var read = (await ReadAsync(arrestId)).Juvenile!;
        Assert.Equal((false, true, null, null, null), (read.Applies, read.NamesWithheld, read.ParentName, read.ParentNote, read.ReleasedToName));
        Assert.Equal(JuvenileAdults.Parent, read.ParentRelation);
        var lines = (await Send(new PrintArrestReportCommand(arrestId))).Sections[0].Blocks.OfType<ReportFields>().SelectMany(f => f.Fields).ToList();
        Assert.Contains(lines, f => f is { Label: "Relatives' names", Value: PseudonymSubstitution.WithheldCell });
        Assert.DoesNotContain(lines, f => f.Value?.Contains("Quillon", StringComparison.Ordinal) == true);
        // Sent back as it was shown, with a part cleared; then under another answer, which does not take whom they were released to.
        await SaveAsync(arrestId, Home with { ReleasedAt = After(3), Juvenile = new(ParentRelation: JuvenileAdults.Parent, ReleasedToRelation: JuvenileAdults.Parent) });
        Assert.True((await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail, Juvenile: new()))).Juvenile!.NamesWithheld);

        // A name is refused whether it is the one recorded or not, so that nobody finds it by trying; and the record is not taken back with it.
        foreach (var guess in (string[])["Quillon Parentname", "Somebody Else"])
            Assert.Equal("arrest.custody.parent-name", await RefusedAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail, Juvenile: new(ParentName: guess))));
        foreach (var guess in (string[])["Quillon called back.", "Something else."])
            Assert.Equal("arrest.custody.parent-note", await RefusedAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail, Juvenile: new(ParentNote: guess))));
        Assert.Equal("arrest.custody.released-to-name", await RefusedAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail, Juvenile: new(ReleasedToName: "Quillon Adultname"))));
        Assert.Equal("arrest.custody.answer", await RefusedAsync(arrestId, new(arrestId, null, null)));

        ActWith(Permissions.All.ToHashSet());
        var kept = (await ReadAsync(arrestId)).Juvenile!;
        Assert.Equal(("Quillon Parentname", "Quillon called back.", null, null, null),
            (kept.ParentName, kept.ParentNote, kept.ReleasedToName, kept.ParentRelation, kept.ParentToldAt));
        Assert.Null((await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Jail, Juvenile: new()))).Juvenile);

        // With no name kept from them, one who may not see juveniles' records takes a record back as before.
        ActWith(Permissions.All.Except([Permissions.RestrictedJuvenile]).ToHashSet());
        Assert.Null((await SaveAsync(arrestId, new(arrestId, null, null))).Answer);
    }

    // ---- The clocks and the filters ----

    /// <summary>
    /// Every kind of juvenile's arrest the rules tell apart, read at each limit and just after it: the list's filters give exactly the
    /// arrests whose own page says that a clock is due or past.
    /// </summary>
    [Fact]
    public async Task The_filters_find_exactly_the_arrests_whose_clocks_say_so()
    {
        var arrests = new List<Guid>();
        async Task AddAsync(Guid arrestId, SaveArrestCustodyCommand? record)
        {
            arrests.Add(arrestId);
            if (record is not null)
                await SaveAsync(arrestId, record);
        }

        var handled = new JuvenileCustodyInput(ParentToldAt: After(1), CaseHandling: JuvenileCaseHandlings.Informal, CaseHandledAt: After(7));
        Now = ArrestedAt.AddHours(8);
        foreach (var noInstant in new[] { false, true })
            foreach (var type in new[] { null, "OnView", "Summons", "OtherAgency" })
            {
                await AddAsync(await JuvenileAsync(type, noInstant), null);
                await AddAsync(await JuvenileAsync(type, noInstant), AtOffice);
            }
        await AddAsync(await JuvenileAsync(timeUnknown: true), null);
        await AddAsync(await JuvenileAsync(timeUnknown: true), AtOffice);
        await AddAsync(await JuvenileAsync(), AtOffice with { Juvenile = new(ProcessingInAt: After(1)) });
        await AddAsync(await JuvenileAsync(), AtOffice with { Juvenile = handled with { ProcessingInAt = After(1) } });
        await AddAsync(await JuvenileAsync(), Detained with { Juvenile = new(ProcessingInAt: After(1)) });
        await AddAsync(await JuvenileAsync(), Detained with { Juvenile = new(ProcessingInAt: After(1), ProcessingOutAt: After(7.5)) });
        await AddAsync(await JuvenileAsync(), Detained with { Juvenile = handled });
        await AddAsync(await JuvenileAsync(), Home with { ReleasedAt = After(1), Juvenile = new(ReleasedToRelation: JuvenileAdults.Parent) });
        await AddAsync(await JuvenileAsync(), Home with { ReleasedAt = After(1), Juvenile = new(ReleasedToRelation: JuvenileAdults.OtherAdult) });
        await AddAsync(await JuvenileAsync(), Home with { ReleasedAt = After(1), Juvenile = handled with { ReleasedToRelation = JuvenileAdults.Parent } });
        await AddAsync(await JuvenileAsync(), new(Guid.Empty, null, ArrestCustodyAnswers.CitedAndReleased));
        await AddAsync(await JuvenileAsync(), new(Guid.Empty, null, ArrestCustodyAnswers.CitedAndReleased, ReleasedAt: After(3), Juvenile: new(ProcessingInAt: After(1))));
        await AddAsync(await JuvenileAsync(), new(Guid.Empty, null, ArrestCustodyAnswers.Hospital));
        await AddAsync(await JuvenileAsync(), new(Guid.Empty, null, ArrestCustodyAnswers.OtherAgency));
        await AddAsync(await ArrestAsync(), new(Guid.Empty, null, ArrestCustodyAnswers.Jail));

        // The seventh day, the tenth and the end of each, and when an arrest nobody answered for is no longer counted.
        DateTime Day(int day, int hour = 5) => new(2026, 6, day, hour, 0, 0, DateTimeKind.Utc);
        DateTime[] moments =
        [
            ArrestedAt.AddHours(1.9), ArrestedAt.AddHours(2.1), ArrestedAt.AddHours(3.9), ArrestedAt.AddHours(4.1), ArrestedAt.AddHours(5.1), ArrestedAt.AddHours(6.1),
            ArrestedAt.AddHours(7.1), Day(21).AddMinutes(-1), Day(21), ArrestedAt.AddDays(7).AddMinutes(1), Day(25).AddMinutes(-1), Day(25).AddMinutes(1),
            ArrestedAt.AddDays(17), ArrestedAt.AddDays(17).AddMinutes(1), ArrestedAt.AddDays(90),
        ];
        foreach (var now in moments)
        {
            Now = now;
            HashSet<Guid> due = await JuvenileDueAsync(), past = await PastAsync();
            for (var i = 0; i < arrests.Count; i++)
            {
                var read = await ReadAsync(arrests[i]);
                var clocks = read.Juvenile?.Clocks ?? [];
                Assert.True(clocks.Any(c => c.State is "due" or "past") == due.Contains(arrests[i]), $"due, arrest {i + 1} at {now:u}");
                Assert.True((clocks.Any(c => c is { Kind: "processing", State: "past" }) || read.Clocks.Any(c => c.State == "past")) == past.Contains(arrests[i]),
                    $"past, arrest {i + 1} at {now:u}");
            }
        }
        // The first, whom nobody answered for: counted for the referral's ten days and a week, and then no more.
        Assert.DoesNotContain(arrests[0], await JuvenileDueAsync());
        Assert.Contains(arrests[1], await JuvenileDueAsync());
    }

    [Fact]
    public async Task In_Texas_the_clocks_cite_the_law_and_the_agency_may_be_stricter_but_not_looser()
    {
        var arrestId = await JuvenileAsync();
        await SaveAsync(arrestId, AtOffice with { Juvenile = new(ProcessingInAt: After(0.5)) });

        var clocks = (await ReadAsync(arrestId)).Juvenile!.Clocks;
        Assert.Equal(
            [
                ("processing", 6, null, "Family Code 52.025(d): 6 hours"), ("parent-told", 2, null, "Family Code 52.02(b): promptly"),
                ("referral", null, 10, "Family Code 58.001(c): 10 days"),
            ],
            clocks.Select(c => (c.Kind, c.LimitHours, c.LimitDays, c.Law)));
        Assert.Equal((new DateTime(2026, 6, 24), 23, "CDT"), (clocks[2].DueAt!.At.Date, clocks[2].DueAt!.At.Hour, clocks[2].DueAt!.Zone));

        await SettingAsync(ConfigurationKeys.JuvenileProcessingHours, "4");
        await SettingAsync(ConfigurationKeys.JuvenileReferralDays, "5");
        await SettingAsync(ConfigurationKeys.JuvenileParentNoticeHours, "1");
        Assert.Equal([4, 1, null], (await ReadAsync(arrestId)).Juvenile!.Clocks.Select(c => c.LimitHours));
        foreach (var (key, looser) in new[] { (ConfigurationKeys.JuvenileProcessingHours, "7"), (ConfigurationKeys.JuvenileReferralDays, "11") })
            await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SettingAsync(key, looser));
    }

    [Fact]
    public async Task An_agency_of_another_state_sees_no_texas_law_and_no_referral_day_until_it_sets_one()
    {
        await StateIsAsync("OK");
        var arrestId = await JuvenileAsync();
        await SaveAsync(arrestId, AtOffice);
        Now = ArrestedAt.AddHours(9);

        var juvenile = (await ReadAsync(arrestId)).Juvenile!;
        Assert.Null(juvenile.NoticeLaw);
        Assert.Equal([("processing", "running", null), ("parent-told", "past", null)], juvenile.Clocks.Select(c => (c.Kind, c.State, c.Law)));
        Assert.Empty(await PastAsync());
        Assert.False((await Send(new GetClientSettingsQuery())).ArrestLimitsSet);

        await SettingAsync(ConfigurationKeys.JuvenileProcessingHours, "8");
        Assert.True((await Send(new GetClientSettingsQuery())).ArrestLimitsSet);
        Assert.Equal([arrestId], await PastAsync());
    }

    [Fact]
    public async Task An_archived_arrest_shows_only_what_was_done_and_is_in_no_filter()
    {
        var arrestId = await JuvenileAsync();
        await SaveAsync(arrestId, AtOffice with { Juvenile = new(ParentToldAt: After(0.5)) });
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Archived));
        Now = ArrestedAt.AddDays(20);
        Assert.Equal(["parent-told"], (await ReadAsync(arrestId)).Juvenile!.Clocks.Select(c => c.Kind));
        Assert.Empty(await JuvenileDueAsync());
        Assert.Empty(await PastAsync());
    }

    [Fact]
    public async Task What_does_not_agree_or_is_left_out_is_warned_about_and_saved()
    {
        var arrestId = await JuvenileAsync("Summons");
        Now = ArrestedAt.AddHours(8);
        Assert.StartsWith("The arrest type", (await SaveAsync(arrestId, AtOffice)).Warning);

        var other = await JuvenileAsync();
        Assert.Equal("The juvenile was at the processing office. Say when they left it.",
            (await SaveAsync(other, Detained with { Juvenile = new(ProcessingInAt: After(1)) })).Warning);
        Assert.Null(await StateAsync(other, "processing"));

        await using (var db = CreateDb())
        {
            var arrest = await db.Arrests.SingleAsync(a => a.Id == other);
            arrest.UpdateNibrsArrestee(new NibrsArresteeDetails { Age = "14", JuvenileDisposition = NibrsCodes.JuvenileHandledWithin }, new UserModificationContext(UserA));
            await db.SaveChangesAsync();
        }
        async Task<bool> WarnedAsync(string handling) => (await SaveAsync(other,
            Detained with { Juvenile = new(CaseHandling: handling, CaseHandledAt: After(5)) })).Warning?.Contains("juvenile disposition", StringComparison.Ordinal) ?? false;
        Assert.True(await WarnedAsync(JuvenileCaseHandlings.Referred));
        Assert.True(await WarnedAsync(JuvenileCaseHandlings.LocalCourt));
        Assert.False(await WarnedAsync(JuvenileCaseHandlings.Informal));
        Assert.False(await WarnedAsync(JuvenileCaseHandlings.FirstOffender));
    }

    // ---- Who sees it ----

    [Fact]
    public async Task One_who_may_not_see_a_juveniles_records_finds_nothing_of_it_and_the_audit_log_shows_no_name()
    {
        var arrestId = await JuvenileAsync();
        Now = ArrestedAt.AddHours(9);
        ActWith(Permissions.All.ToHashSet());
        await SaveAsync(arrestId, Home with
        {
            ReleasedAt = After(8),
            Juvenile = new(ProcessingInAt: After(1), ParentName: "Quillon Parentname", ParentRelation: JuvenileAdults.Parent, ParentNote: "Quillon called back.",
                ReleasedToName: "Quillon Adultname", ReleasedToRelation: JuvenileAdults.OtherAdult),
        });
        Assert.Equal([arrestId], await JuvenileDueAsync());
        // An export leaves a juvenile's rows out whoever asks, with this filter as with any other.
        Assert.DoesNotContain("A26-0001", Encoding.UTF8.GetString((await Send(new ExportArrestListCommand(new GetArrestsPageQuery(JuvenileDue: true)))).Content));

        await using (var db = CreateDb())
        {
            var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.AggregateId == arrestId || r.RestrictedRecordId == arrestId).ToListAsync();
            Assert.Contains(rows, r => r.ActionType == "CustodyUpdated" && r.Message.Contains("Parent or guardian", StringComparison.Ordinal));
            // The names are among the old and new values alone, which take opening the arrest: below, one who may not is shown none of the entry.
            Assert.All(rows, r => Assert.DoesNotContain("Quillon", $"{r.Message} {AuditLogValues.WithoutValues(r.Payload)}"));
            Assert.Contains("Quillon Parentname", Assert.Single(rows, r => r.ActionType == "CustodyUpdated").Payload, StringComparison.Ordinal);
            Assert.All(await db.OutboxMessages.IgnoreQueryFilters().AsNoTracking().Select(m => m.Content).ToListAsync(), m => Assert.DoesNotContain("Quillon", m));
        }

        ActAs(UserB, AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedJuvenile]).ToHashSet());
        Assert.Null(await Send(new GetArrestCustodyQuery(arrestId)));
        Assert.Empty(await JuvenileDueAsync());
        Assert.Empty(await PastAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Home with { ArrestId = arrestId }));
        var seen = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(r => r.AggregateId == arrestId || r.ActionType == "CustodyUpdated").ToList();
        Assert.Contains(seen, r => r.ActionType == "CustodyUpdated");
        Assert.All(seen, r => Assert.Equal((true, AuditLogQueryExecutor.RestrictedMessage, ""), (r.RecordRestricted, r.Message, r.Payload)));
    }

    // ---- The print ----

    [Fact]
    public async Task The_arrest_report_prints_the_juveniles_parts_and_says_when_no_parent_is_recorded_as_told()
    {
        var arrestId = await JuvenileAsync();
        Now = ArrestedAt.AddHours(9);
        async Task<Dictionary<string, string?>> PrintedAsync() => (await Send(new PrintArrestReportCommand(arrestId))).Sections[0].Blocks
            .OfType<ReportFields>().SelectMany(f => f.Fields).ToDictionary(f => f.Label, f => f.Value);

        await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.School, PlaceName: "Example Middle School"));
        var school = await PrintedAsync();
        Assert.Equal(("Example Middle School", "Not recorded"), (school["School"], school["Parent or guardian told"]));

        // A parent who took them home was told then, as the clock has it; another adult is not one who must be told.
        await SaveAsync(arrestId, Home with { ReleasedAt = After(1.5), Juvenile = new(ReleasedToRelation: JuvenileAdults.Parent) });
        Assert.Equal(("met", "When the juvenile was released to them, 06/15/2026 01:00 CDT"), (await StateAsync(arrestId, "parent-told"), (await PrintedAsync())["Parent or guardian told"]));
        await SaveAsync(arrestId, Home with { ReleasedAt = After(1.5), Juvenile = new(ReleasedToRelation: JuvenileAdults.OtherAdult) });
        Assert.Equal("Not recorded", (await PrintedAsync())["Parent or guardian told"]);

        var office = await ItemAsync(PicklistTypes.JuvenileProcessingOffice, "Station 1 juvenile room");
        await SaveAsync(arrestId, Home with
        {
            ReleasedAt = After(4),
            Juvenile = new(office, After(1), ParentName: "Alex Doe", ParentRelation: JuvenileAdults.Guardian, ParentToldAt: After(1.5), ReleasedToName: "Alex Doe",
                ReleasedToRelation: JuvenileAdults.Guardian, ReturnPromised: true, CaseHandling: JuvenileCaseHandlings.Informal, CaseHandledAt: After(4)),
        });
        var home = await PrintedAsync();
        Assert.Equal(("Released to a parent or other adult", "Station 1 juvenile room", "06/15/2026 00:30 CDT", "Alex Doe", "Guardian", "06/15/2026 01:00 CDT", "Yes",
                "Handled by the agency, not referred"),
            (home["Where the person went"], home["Juvenile processing office"], home["Brought to the processing office"], home["Released to"], home["Relation to the juvenile"],
                home["Parent or guardian told"], home["Promised to bring the juvenile to court"], home["What became of the case"]));
        Assert.DoesNotContain("Left the processing office", home);

        var facility = await ItemAsync(PicklistTypes.JuvenileFacility, "Example County Juvenile Detention");
        await SaveAsync(arrestId, Detained with { ReleasedAt = After(5), Juvenile = new(FacilityId: facility) });
        var detained = await PrintedAsync();
        Assert.Equal(("Example County Juvenile Detention", "06/15/2026 04:30 CDT"), (detained["Juvenile facility"], detained["Handed over at"]));
    }

    /// <summary>Under a pseudonym a parent's name would say who the person is, as their country would.</summary>
    [Fact]
    public async Task Under_a_pseudonym_the_report_names_no_relative()
    {
        var arrestId = await JuvenileAsync();
        Now = ArrestedAt.AddHours(9);
        var record = await SaveAsync(arrestId, Home with
        {
            ReleasedAt = After(4),
            Juvenile = new(ParentName: "Quillon Doe", ParentNote: "Quillon met us.", ReleasedToName: "Quillon Doe", ReleasedToRelation: JuvenileAdults.Parent, StatementWarnedAt: After(2),
                StatementWarnedBy: "Hon. Ortiz, with Quillon"),
        });
        var lines = CustodyLines.Of(record, (at, zone) => $"{at} {zone}", _ => null, text => text?.Replace("Quillon", "[Q.D.]", StringComparison.Ordinal), pseudonym: true)
            .ToDictionary(l => l.Label, l => l.Value);
        Assert.All(["Parent or guardian", "How they were told, or what was tried", "Released to"],
            label => Assert.Equal(PseudonymSubstitution.WithheldCell, lines[label]));
        Assert.Equal(("Parent", "Hon. Ortiz, with [Q.D.]"), (lines["Who that is"], lines["Magistrate who gave the warnings"]));
    }
}

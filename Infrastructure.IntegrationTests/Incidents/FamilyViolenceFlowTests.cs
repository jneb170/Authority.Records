using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Incidents.Queries.GetIncidentReadiness;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Incidents;

/// <summary>
/// Post-MVP item 7, PR 1: an incident's family violence section saved and read back through the MediatR pipeline, what it is put to, what it
/// asks in each state, and the check before a report is submitted.
/// </summary>
public sealed class FamilyViolenceFlowTests : FamilyViolenceHarness
{
    private static IReadOnlyList<(string Property, string? Code)> Failures(ValidationException refused) =>
        [.. refused.Errors.Select(e => (e.PropertyName, (string?)e.ErrorCode))];

    private Task<ValidationException> RefusedAsync(Guid incidentId, FamilyViolenceInput section) =>
        Assert.ThrowsAsync<ValidationException>(() => SaveAsync(incidentId, section));

    [Fact]
    public async Task A_section_is_saved_whole_and_read_back_on_the_incidents_clock()
    {
        var incidentId = await ReportAsync();
        var victim = await OnReportAsync(incidentId, "Harlow", "Wren");
        var other = await OnReportAsync(incidentId, "Harlow", "Tansy");

        var empty = await ReadAsync(incidentId);
        Assert.Equal((null, false, null, "America/Chicago"), (empty.Answer, empty.Signaled, empty.Version, empty.TimeZoneId));
        Assert.Empty(empty.Points);
        Assert.Equal(["Yes", "Possible", "No"], empty.Choices.Answers.Select(a => a.Code));

        var saved = await SaveAsync(incidentId, new("Yes", true, true, "Yes", "Officer", true, At(Occurred.AddHours(2)), true, At(Occurred.AddHours(2.5)),
            [new(other, NoticeNotGiven: "Refused", Injury: "None"), new(victim, At(Occurred.AddHours(1)), BreathingImpeded: true, Injury: "Serious", InjuriesPhotographed: false)]));

        Assert.Equal(("Yes", true, true, "Yes", "Officer", true, true, true),
            (saved.Answer, saved.ChildrenPresent, saved.DeadlyWeapon, saved.EarlierViolence, saved.OrderRequestedBy, saved.OrderMandatory, saved.FosterHome, saved.SuspectMilitary));
        Assert.Equal((new DateTime(2026, 6, 15, 1, 30, 0), "CDT", Occurred.AddHours(2)),
            (saved.FosterHomeReportedAt!.At, saved.FosterHomeReportedAt.Zone, saved.FosterHomeReportedAt.AtUtc));
        // By their number on the report, however they were sent.
        Assert.Equal([(victim, "Victim", 1), (other, "Victim", 2)], saved.Victims.Select(v => (v.InvolvementId, v.RoleLabel!, v.SequenceNumber)));
        Assert.Equal((Occurred.AddHours(1), (bool?)true, "Serious", (bool?)false),
            (saved.Victims[0].NoticeGivenAt!.AtUtc, saved.Victims[0].BreathingImpeded, saved.Victims[0].Injury!, saved.Victims[0].InjuriesPhotographed));
        Assert.Equal(["breathing", "emergency-order", "photos"], CodesOf(saved));
        Assert.Equal("Code of Criminal Procedure art. 5.04(b)", saved.Law!.Notice);
        Assert.NotNull(saved.Version);

        // Sent back as it was shown, nothing changes: the version stands, and so does the time.
        Assert.Equal(saved.Version, (await SaveAsync(incidentId, Input(saved))).Version);

        // A part left out is cleared, and a victim left out is off the section.
        var fewer = await SaveAsync(incidentId, new("Possible", Victims: [new(victim, At(Occurred.AddHours(1)))]));
        Assert.Equal((null, null, false), (fewer.EarlierViolence, fewer.FosterHome, fewer.OrderMandatory));
        Assert.Equal(victim, Assert.Single(fewer.Victims).InvolvementId);
        Assert.Empty(fewer.Points);

        // No answer takes the section back.
        var none = await SaveAsync(incidentId, new());
        Assert.Null(none.Answer);
        Assert.Empty(none.Victims);
        await using var db = CreateDb();
        Assert.Empty((await db.IncidentFamilyViolences.SingleAsync(s => s.IncidentId == incidentId)).Entry(null).VictimList);
    }

    [Fact]
    public async Task Each_refusal_is_on_its_own_field()
    {
        var incidentId = await ReportAsync();
        var victim = await OnReportAsync(incidentId, "Harlow", "Wren");
        var elsewhere = await OnReportAsync(await ReportAsync(), "Marsh", "Lark");
        var business = await OnReportAsync(incidentId, "Harlow Bakery", "", nameType: NameTypes.Business);

        Assert.Equal(
            [("DeadlyWeapon", "incident.family-violence.deadly-weapon"), ("Victims[1].Injury", "incident.family-violence.injury")],
            Failures(await RefusedAsync(incidentId, new("No", DeadlyWeapon: true, Victims: [new(victim, NoticeNotGiven: "Other"), new(await OnReportAsync(incidentId, "Harlow", "Ash"), Injury: "None")]))));
        Assert.Equal([("Victims[0].NoticeGivenAt", "incident.family-violence.notice-given-at")],
            Failures(await RefusedAsync(incidentId, new("Yes", Victims: [new(victim, At(Occurred.AddDays(2)))]))));
        Assert.Equal([("Answer", (string?)"incident.family-violence.answer")], Failures(await RefusedAsync(incidentId, new(ChildrenPresent: true))));

        // Somebody of another report, nobody at all, an organization, and one who was taken off this report: one answer for all of them.
        var gone = await OnReportAsync(incidentId, "Harlow", "Reed");
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, gone));
        foreach (var not in (Guid[])[elsewhere, Guid.NewGuid(), business, gone])
        {
            var refused = Assert.Single((await RefusedAsync(incidentId, new("Yes", Victims: [new(victim), new(not)]))).Errors);
            Assert.Equal(("Victims[1].InvolvementId", "Choose a person who is on this report."), (refused.PropertyName, refused.ErrorMessage));
        }

        // The list left out is not read as "no victims".
        Assert.Equal("Victims", Assert.Single((await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SaveFamilyViolenceCommand(incidentId, null, new("Yes"))))).Errors).PropertyName);
        // A time that happens twice when the clocks change is asked about on its own field.
        Now = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc);
        await SettingAsync(ConfigurationKeys.AmbiguousLocalTime, "Ask");
        Assert.Equal("Victims[0].NoticeGivenAt", Assert.Single((await RefusedAsync(incidentId,
            new("Yes", Victims: [new(victim, new CustodyTime(new DateTime(2026, 11, 1, 1, 30, 0)))]))).Errors).PropertyName);
        Assert.Null((await ReadAsync(incidentId)).Version);
    }

    [Fact]
    public async Task A_save_over_another_users_is_a_conflict()
    {
        var incidentId = await ReportAsync();
        var first = await SaveAsync(incidentId, new("Possible"));
        await SaveAsync(incidentId, new("Yes"));

        foreach (var stale in (Guid?[])[first.Version, null])
            await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SaveFamilyViolenceCommand(incidentId, stale, new("No", Victims: []))));
        Assert.Equal("Yes", (await ReadAsync(incidentId)).Answer);
    }

    [Fact]
    public async Task A_victim_keeps_what_was_recorded_when_their_role_changes_and_is_gone_with_their_entry()
    {
        var incidentId = await ReportAsync();
        var victim = await OnReportAsync(incidentId, "Harlow", "Wren");
        await SaveAsync(incidentId, new("Yes", Victims: [new(victim, At(Occurred.AddHours(1)), Injury: "Visible", InjuriesPhotographed: true)]));

        var moved = await Send(new UpdateReportPersonCommand(victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "ReportingParty"), null, null, null, null));

        Assert.NotEqual(victim, moved);
        var kept = Assert.Single((await ReadAsync(incidentId)).Victims);
        Assert.Equal((moved, "Visible"), (kept.InvolvementId, kept.Injury));

        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, moved));
        var after = await ReadAsync(incidentId);
        Assert.Empty(after.Victims);
        Assert.Equal(["victims"], CodesOf(after));
        // The next save leaves them out for good.
        await SaveAsync(incidentId, Input(after) with { ChildrenPresent = false });
        await using var db = CreateDb();
        Assert.Empty((await db.IncidentFamilyViolences.SingleAsync(s => s.IncidentId == incidentId)).Entry(null).VictimList);
    }

    [Theory]
    [InlineData("Suspect")]
    [InlineData("Arrestee")]
    public async Task A_suspect_is_no_victim_of_the_section(string role)
    {
        await SettingAsync(ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.FamilyViolence);
        var incidentId = await ReportAsync();
        var entry = await OnReportAsync(incidentId, "Harlow", "Wren");
        var kept = new FamilyViolenceVictimInput(entry, At(Occurred.AddHours(1)), BreathingImpeded: true, Injury: "Visible");
        await SaveAsync(incidentId, new("Yes", Victims: [kept]));
        var roleId = await RoleAsync(PicklistTypes.NameInvolvementRole, role);

        // The officer finds out that the first one hurt began it.
        var moved = await Send(new UpdateReportPersonCommand(entry, roleId, null, null, null, null));

        var read = await ReadAsync(incidentId);
        Assert.Empty(read.Victims);
        Assert.Equal(["victims"], CodesOf(read)); // nothing of the breathing or the photographs, and a victim is owed again
        Assert.Contains(IncidentReportRequirements.FamilyViolence, (await Send(new GetIncidentReadinessQuery(incidentId))).Missing);
        // Nor can one be listed. Both hurt is two entries.
        var failure = Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(incidentId, new("Yes", Victims: [kept with { InvolvementId = moved }])))).Errors);
        Assert.Equal(("Victims[0].InvolvementId", "incident.family-violence.person"), (failure.PropertyName, failure.ErrorCode));
        Assert.StartsWith("A suspect is not listed as a victim.", failure.ErrorMessage, StringComparison.Ordinal);
        // A role chosen by mistake is put right with nothing lost.
        var back = await Send(new UpdateReportPersonCommand(moved, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim"), null, null, null, null));
        var again = Assert.Single((await ReadAsync(incidentId)).Victims);
        Assert.Equal((back, "Visible", (bool?)true, Occurred.AddHours(1)), (again.InvolvementId, again.Injury, again.BreathingImpeded, again.NoticeGivenAt!.AtUtc));
        // Once the section is saved without them it is gone, as for one taken off the report.
        moved = await Send(new UpdateInvolvementCommand(MasterIndexTypes.Name, back, roleId, null));
        await SaveAsync(incidentId, Input(await ReadAsync(incidentId)));
        await using (var db = CreateDb())
            Assert.Empty((await db.IncidentFamilyViolences.SingleAsync(s => s.IncidentId == incidentId)).Entry(null).VictimList);
        var asVictim = await OnReportAsync(incidentId, await NameOfAsync(moved));
        Assert.Equal([asVictim], (await SaveAsync(incidentId, new("Yes", Victims: [kept with { InvolvementId = asVictim }]))).Victims.Select(v => v.InvolvementId));
    }

    [Fact]
    public async Task The_report_is_put_the_section_by_a_relationship_and_the_states_indicator_follows_the_answer()
    {
        var incidentId = await ReportAsync();
        var victim = await OnReportAsync(incidentId, "Harlow", "Wren");
        await AssaultAsync(incidentId, "SE", await NameOfAsync(victim));

        var asked = await ReadAsync(incidentId);
        Assert.True(asked.Signaled);
        Assert.Equal(["answer"], CodesOf(asked));

        // The victim the relationship is of is not listed: said by number, and naming nobody.
        var unlisted = Assert.Single((await SaveAsync(incidentId, new("Yes"))).Points, p => p.Code == "unlisted");
        Assert.Null(unlisted.InvolvementId);
        Assert.DoesNotContain((await SaveAsync(incidentId, new("Yes", Victims: [new(victim, At(Occurred.AddHours(1)))]))).Points, p => p.Code == "unlisted");
        async Task<bool?> IndicatorAsync() => (await Send(new GetIncidentNibrsQuery(incidentId))).Texas!.FamilyViolence.Effective;
        Assert.True(await IndicatorAsync());

        Assert.Equal(["relationship"], CodesOf(await SaveAsync(incidentId, new("No"))));
        Assert.False(await IndicatorAsync());
        await Send(new SetTexasFamilyViolenceCommand(incidentId, true));
        Assert.True(await IndicatorAsync());
    }

    [Fact]
    public async Task An_agency_elsewhere_is_shown_no_texas_law_and_is_not_asked_what_only_that_law_asks()
    {
        await StateIsAsync("OK");
        var incidentId = await ReportAsync();
        var victim = await OnReportAsync(incidentId, "Harlow", "Wren");

        var saved = await SaveAsync(incidentId, new("Yes", DeadlyWeapon: true, Victims: [new(victim, BreathingImpeded: true, Injury: "Serious", InjuriesPhotographed: true)]));

        Assert.Null(saved.Law);
        Assert.False(saved.AsksByStateLaw);
        Assert.False(saved.OrderMandatory);
        Assert.Equal(["notice"], CodesOf(saved));
        Assert.All(saved.Points, p => Assert.Null(p.Law));
        Assert.Equal([("FosterHome", "incident.family-violence.foster-home"), ("SuspectMilitary", "incident.family-violence.suspect-military")],
            Failures(await RefusedAsync(incidentId, new("Yes", FosterHome: false, SuspectMilitary: false))));
    }

    [Fact]
    public async Task Elsewhere_a_yes_is_counted_only_beside_an_offense_against_a_person_or_a_robbery()
    {
        await StateIsAsync("OK");
        var incidentId = await CreateIncidentAsync();
        async Task<bool> CountedAsync()
        {
            await using var db = CreateDb();
            return (await db.IncidentFacts.SingleAsync(f => f.IncidentId == incidentId)).FamilyViolence;
        }

        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "290", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "20",
        }));
        await SaveAsync(incidentId, new("Yes"));
        Assert.False(await CountedAsync());

        await AssaultAsync(incidentId, "ST");
        Assert.True(await CountedAsync());
        await SaveAsync(incidentId, new("No"));
        Assert.False(await CountedAsync());
    }

    [Fact]
    public async Task What_was_answered_before_the_agencys_state_was_corrected_stays_until_it_is_cleared()
    {
        var incidentId = await ReportAsync();
        await SaveAsync(incidentId, new("Yes", FosterHome: true));
        await StateIsAsync("OK");

        var read = await ReadAsync(incidentId);
        Assert.True(read is { FosterHome: true, AsksByStateLaw: true, Law: null });
        var saved = await SaveAsync(incidentId, Input(read) with { ChildrenPresent = true });
        Assert.True(saved is { FosterHome: true, ChildrenPresent: true });
        Assert.False((await SaveAsync(incidentId, Input(saved) with { FosterHome = null })).AsksByStateLaw);
    }

    [Fact]
    public async Task A_lethality_assessment_is_asked_where_the_agency_makes_them()
    {
        var incidentId = await ReportAsync();
        var victim = await OnReportAsync(incidentId, "Harlow", "Wren");
        FamilyViolenceVictimInput Assessed(string? result) => new(victim, At(Occurred.AddHours(1)), Lethality: result);

        Assert.False((await ReadAsync(incidentId)).AsksLethality);
        Assert.Equal([("Victims[0].Lethality", "incident.family-violence.lethality")],
            Failures(await RefusedAsync(incidentId, new("Yes", Victims: [Assessed("HighDanger")]))));

        await SettingAsync(ConfigurationKeys.FamilyViolenceLethality, "On");
        Assert.Equal(["lethality"], CodesOf(await SaveAsync(incidentId, new("Yes", Victims: [Assessed(null)]))));
        Assert.Empty((await SaveAsync(incidentId, new("Yes", Victims: [Assessed("HighDanger")]))).Points);

        // Switched off again, one already recorded is shown and stays, or is cleared; no other is taken.
        await SettingAsync(ConfigurationKeys.FamilyViolenceLethality, "Off");
        var read = await ReadAsync(incidentId);
        Assert.False(read.AsksLethality);
        Assert.Equal("HighDanger", (await SaveAsync(incidentId, Input(read) with { ChildrenPresent = false })).Victims[0].Lethality);
        Assert.Equal([("Victims[0].Lethality", "incident.family-violence.lethality")],
            Failures(await RefusedAsync(incidentId, new("Yes", Victims: [Assessed("NotDone")]))));
        Assert.Null((await SaveAsync(incidentId, new("Yes", Victims: [Assessed(null)]))).Victims[0].Lethality);
    }

    [Theory]
    // 11 PM on 31 March 2027 in Texas, already April by UTC, and an hour later.
    [InlineData("2027-04-01T04:00:00Z", "Code of Criminal Procedure art. 5.04(b)")]
    [InlineData("2027-04-01T05:00:00Z", "Code of Criminal Procedure art. 5A.006")]
    public async Task The_law_is_cited_as_numbered_on_the_day_the_report_was_taken(string reported, string notice)
    {
        var incidentId = await ReportAsync();
        await using (var db = CreateDb())
        {
            db.Entry(await db.Incidents.SingleAsync(i => i.Id == incidentId)).Property(nameof(Incident.ReportedOnUtc)).CurrentValue =
                DateTimeOffset.Parse(reported, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;
            await db.SaveChangesAsync();
        }

        Assert.Equal(notice, (await ReadAsync(incidentId)).Law!.Notice);
    }

    [Fact]
    public async Task A_texas_report_owes_the_section_when_it_shows_signs_of_family_violence()
    {
        var plain = await ReportAsync();
        var incidentId = await ReportAsync();
        var victim = await OnReportAsync(incidentId, "Harlow", "Wren");
        await AssaultAsync(incidentId, "SE", await NameOfAsync(victim));
        async Task<bool> OwedAsync(Guid id)
        {
            await using var db = CreateDb();
            return (await IncidentReportReadiness.GetMissingAsync(db, await db.Incidents.SingleAsync(i => i.Id == id), default)).Contains(IncidentReportRequirements.FamilyViolence);
        }

        // By default, as the agency's state is Texas; an agency that wants it otherwise says so.
        Assert.True(await OwedAsync(incidentId));
        await SettingAsync(ConfigurationKeys.IncidentRequiredFields, "Narrative");
        Assert.False(await OwedAsync(incidentId));
        await SettingAsync(ConfigurationKeys.IncidentRequiredFields, "Narrative,FamilyViolence");
        Assert.True(await OwedAsync(incidentId));
        Assert.False(await OwedAsync(plain));

        await SaveAsync(incidentId, new("Yes"));
        Assert.True(await OwedAsync(incidentId)); // no victim listed
        await SaveAsync(incidentId, new("Yes", Victims: [new(victim, Injury: "None")]));
        Assert.True(await OwedAsync(incidentId)); // and no word of the notice
        await SaveAsync(incidentId, new("Yes", Victims: [new(victim, At(Occurred.AddHours(1)))]));
        Assert.False(await OwedAsync(incidentId));
        // A victim taken off the report since does not count.
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, victim));
        Assert.True(await OwedAsync(incidentId));
        await SaveAsync(incidentId, new("No"));
        Assert.False(await OwedAsync(incidentId));

        // A report with no sign of it that says it is: owed the same.
        await SaveAsync(plain, new("Possible"));
        Assert.True(await OwedAsync(plain));
    }

    [Fact]
    public async Task A_report_elsewhere_does_not_owe_the_section_unless_the_agency_asks_it()
    {
        await StateIsAsync("OK");
        var incidentId = await ReportAsync();
        await AssaultAsync(incidentId, "SE");

        Assert.True((await ReadAsync(incidentId)).Signaled);
        Assert.DoesNotContain(IncidentReportRequirements.FamilyViolence, (await Send(new GetIncidentReadinessQuery(incidentId))).Missing);
    }

    /// <summary>
    /// A plain assault's statute does not say whose family it was, so the officer's mark on the arrest's charge counts as a sign, on an
    /// arrest the reader may see alone.
    /// </summary>
    [Fact]
    public async Task An_arrest_marked_as_family_violence_is_a_sign_to_whoever_may_see_the_arrest()
    {
        var incidentId = await ReportAsync();
        var arrestId = await ArrestAsync(incidentId, familyViolence: null);
        Assert.False((await ReadAsync(incidentId)).Signaled);
        await MarkAsync(arrestId, false);
        Assert.False((await ReadAsync(incidentId)).Signaled);
        await MarkAsync(arrestId, true);

        var read = await ReadAsync(incidentId);
        Assert.True(read.Signaled);
        Assert.Contains(FamilyViolencePoints.Answer, CodesOf(read));
        Assert.Contains(IncidentReportRequirements.FamilyViolence, (await Send(new GetIncidentReadinessQuery(incidentId))).Missing);

        ActWith(new HashSet<string> { Permissions.IncidentRead });
        read = await ReadAsync(incidentId);
        Assert.False(read.Signaled);
        Assert.Empty(read.Points);
        Assert.DoesNotContain(IncidentReportRequirements.FamilyViolence, (await Send(new GetIncidentReadinessQuery(incidentId))).Missing);

        // Voided, or off the report, it says nothing of it.
        ActWith(null);
        await SetStatusAsync(RecordStatus.Voided);
        Assert.False((await ReadAsync(incidentId)).Signaled);
        await SetStatusAsync(RecordStatus.Draft);
        Assert.True((await ReadAsync(incidentId)).Signaled);
        await Send(new UnlinkArrestFromIncidentCommand(arrestId, incidentId));
        Assert.False((await ReadAsync(incidentId)).Signaled);

        async Task SetStatusAsync(RecordStatus status)
        {
            await using var db = CreateDb();
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, status));
        }
    }

    /// <summary>The same charge on the incident is a sign by itself, so on its arrest it is one until an officer says that it was not family violence.</summary>
    [Fact]
    public async Task An_arrest_for_an_offense_that_is_family_violence_by_its_statute_is_a_sign_unless_marked_otherwise()
    {
        var incidentId = await ReportAsync();
        var arrestId = await ArrestAsync(incidentId, familyViolence: null, citation: "25.07(a)(1)");
        Assert.True((await ReadAsync(incidentId)).Signaled);
        Assert.Contains(IncidentReportRequirements.FamilyViolence, (await Send(new GetIncidentReadinessQuery(incidentId))).Missing);

        await MarkAsync(arrestId, false);
        Assert.False((await ReadAsync(incidentId)).Signaled);
    }

    [Fact]
    public async Task An_arrest_that_a_court_order_keeps_from_the_reader_is_no_sign_to_them()
    {
        var incidentId = await ReportAsync();
        var arrestId = await ArrestAsync(incidentId, familyViolence: true);
        ActWith(Permissions.Agency.Except([Permissions.CourtOrderCarryOut]).ToHashSet());
        Assert.True((await ReadAsync(incidentId)).Signaled);

        await HoldForCourtOrderAsync(AuditSubjects.Arrest, arrestId);

        Assert.False((await ReadAsync(incidentId)).Signaled);
        Assert.DoesNotContain(IncidentReportRequirements.FamilyViolence, (await Send(new GetIncidentReadinessQuery(incidentId))).Missing);
    }

    [Fact]
    public async Task The_people_who_can_be_listed_are_the_reports_but_its_suspects_and_organizations()
    {
        var incidentId = await ReportAsync();
        var witness = await OnReportAsync(incidentId, "Lark", "Ines", "Witness");
        var victim = await OnReportAsync(incidentId, "Harlow", "Wren");
        await OnReportAsync(incidentId, "Harlow", "Reed", "Suspect");
        await OnReportAsync(incidentId, "Corner Store", "", "Victim", NameTypes.Business);

        Assert.Equal(
            [new(victim, "Victim", 1, true), new(witness, "Witness", 1, false)],
            (await ReadAsync(incidentId)).People);

        // Who else is on the report is for whoever may read its people, or save the section; the victims listed are in the read itself.
        ActWith(new HashSet<string> { Permissions.IncidentRead });
        Assert.Empty((await ReadAsync(incidentId)).People);
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.RecordsRead });
        Assert.Equal(2, (await ReadAsync(incidentId)).People.Count);
        ActWith(null);
        await SaveAsync(incidentId, new("Yes", Victims: [new(victim)]));
        ActWith(new HashSet<string> { Permissions.IncidentRead });
        Assert.Equal([new(victim, "Victim", 1, true)], (await ReadAsync(incidentId)).People);
    }

    private async Task<Guid> ArrestAsync(Guid incidentId, bool? familyViolence, string citation = "22.01(a)(1)")
    {
        var nameId = await CreateNameAsync("Harlow", "Reed", new DateTime(1983, 9, 1));
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId, Occurred, "A26-FV01", null);
        var charge = Charge.FromDpsList(JurisdictionId, AgencyA, "99989001", "ASSAULT CAUSES BODILY INJURY", "PC", citation,
            OffenseLevel.ClassAMisdemeanor, 1, new DateOnly(2020, 1, 1));
        db.AddRange(arrest, charge, new ArrestChargeLink(JurisdictionId, arrest.Id, charge.Id, UserA, 1, familyViolence: familyViolence));
        await db.SaveChangesAsync();
        await Send(new LinkArrestToIncidentCommand(arrest.Id, incidentId));
        return arrest.Id;
    }

    private async Task MarkAsync(Guid arrestId, bool familyViolence)
    {
        await using var db = CreateDb();
        await db.ArrestChargeLinks.Where(l => l.ArrestId == arrestId).ExecuteUpdateAsync(s => s.SetProperty(l => l.FamilyViolence, familyViolence));
    }
}

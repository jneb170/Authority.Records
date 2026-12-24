using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>An incident's family violence section (post-MVP item 7): what each answer takes, what is pointed out, and what the state's indicator makes of it.</summary>
public sealed class FamilyViolenceTests
{
    private static readonly DateTime Occurred = new(2026, 6, 15, 22, 30, 40, DateTimeKind.Utc);
    private static readonly DateTime Now = Occurred.AddDays(1);
    private static readonly FamilyViolenceQuestions Everything = new(ByStateLaw: true, Lethality: true);
    private static readonly StateProfile Texas = StateProfile.FromConfigValue("TX");
    private static readonly StateProfile Oklahoma = StateProfile.FromConfigValue("OK");
    private static readonly FamilyViolenceLaw Law = Texas.FamilyViolenceLawOn(new DateOnly(2026, 6, 15))!;
    private static readonly Guid Victim = Guid.NewGuid();

    private static FamilyViolenceEntry With(FamilyViolenceVictimEntry victim, string answer = FamilyViolenceAnswers.Yes) => new(answer, Victims: [victim]);

    private static IReadOnlyList<(string Field, int? Victim)> Refused(
        FamilyViolenceEntry entry, FamilyViolenceEntry? before = null, FamilyViolenceQuestions? asked = null, DateTime? occurred = null) =>
        [.. FamilyViolenceEntry.Problems((before ?? FamilyViolenceEntry.Empty).Normalized(), entry.Normalized(), asked ?? Everything, occurred ?? Occurred, Now)
            .Select(p => (p.Field, p.VictimIndex))];

    // ----- What is refused -----

    [Fact]
    public void A_whole_section_is_taken_and_a_blank_code_is_no_answer()
    {
        var whole = new FamilyViolenceEntry(FamilyViolenceAnswers.Yes, true, false, FamilyViolenceHistory.Unknown, EmergencyOrderRequesters.Officer, true, Now.AddHours(-2), true,
            Now.AddHours(-1), [new(Victim, Now.AddHours(-3), null, true, FamilyViolenceInjuries.Visible, true, LethalityResults.HighDanger)]);

        Assert.Empty(Refused(whole));
        Assert.Empty(Refused(new(" ", EarlierViolence: "", OrderRequestedBy: " ")));
        Assert.True(whole.IsComplete);
    }

    [Fact]
    public void Nothing_is_kept_without_an_answer_or_under_a_code_nobody_offers()
    {
        Assert.Equal([(FamilyViolenceFields.Answer, null)], Refused(new(ChildrenPresent: true)));
        Assert.Equal([(FamilyViolenceFields.Answer, null)], Refused(new(Victims: [new(Victim)])));
        Assert.Equal(
            [
                (FamilyViolenceFields.EarlierViolence, null), (FamilyViolenceFields.OrderRequestedBy, null), (FamilyViolenceFields.NoticeNotGiven, 0),
                (FamilyViolenceFields.Injury, 0), (FamilyViolenceFields.Lethality, 0),
            ],
            Refused(new(FamilyViolenceAnswers.Yes, EarlierViolence: "Often", OrderRequestedBy: "Neighbor",
                Victims: [new(Victim, NoticeNotGiven: "Forgot", Injury: "Bruise", Lethality: "9")])));
        Assert.Equal([(FamilyViolenceFields.Answer, null)], Refused(new("yes")));
    }

    [Fact]
    public void Under_a_no_only_the_notice_is_kept()
    {
        Assert.Empty(Refused(new(FamilyViolenceAnswers.No)));
        Assert.Empty(Refused(With(new(Victim, Now.AddHours(-1)), FamilyViolenceAnswers.No)));
        Assert.Empty(Refused(With(new(Victim, NoticeNotGiven: FamilyViolenceNoticeReasons.Refused), FamilyViolenceAnswers.No)));

        Assert.Equal(
            [
                (FamilyViolenceFields.ChildrenPresent, null), (FamilyViolenceFields.DeadlyWeapon, null), (FamilyViolenceFields.EarlierViolence, null),
                (FamilyViolenceFields.OrderRequestedBy, null), (FamilyViolenceFields.FosterHome, null), (FamilyViolenceFields.SuspectMilitary, null),
                (FamilyViolenceFields.BreathingImpeded, 0), (FamilyViolenceFields.Injury, 0), (FamilyViolenceFields.Lethality, 0),
            ],
            Refused(new(FamilyViolenceAnswers.No, false, false, FamilyViolenceHistory.No, EmergencyOrderRequesters.NotRequested, false, null, false, null,
                [new(Victim, BreathingImpeded: false, Injury: FamilyViolenceInjuries.None, Lethality: LethalityResults.NotDone)])));
    }

    [Fact]
    public void A_notice_has_a_time_or_a_reason_and_a_photograph_an_injury()
    {
        Assert.Equal([(FamilyViolenceFields.NoticeNotGiven, 0)], Refused(With(new(Victim, Now, FamilyViolenceNoticeReasons.Refused))));
        foreach (var injury in (string?[])[null, FamilyViolenceInjuries.None])
            Assert.Equal([(FamilyViolenceFields.InjuriesPhotographed, 0)], Refused(With(new(Victim, Injury: injury, InjuriesPhotographed: true))));
        foreach (var injury in (string[])[FamilyViolenceInjuries.Reported, FamilyViolenceInjuries.Visible, FamilyViolenceInjuries.Serious])
            Assert.Empty(Refused(With(new(Victim, Injury: injury, InjuriesPhotographed: false))));
        Assert.Equal([(FamilyViolenceFields.Person, 1)], Refused(new(FamilyViolenceAnswers.Yes, Victims: [new(Victim), new(Victim)])));
    }

    [Fact]
    public void A_time_is_after_the_incident_and_not_in_the_future_and_one_saved_before_is_not_measured_again()
    {
        FamilyViolenceEntry At(DateTime at) => new(FamilyViolenceAnswers.Yes, FosterHome: true, FosterHomeReportedAtUtc: at, SuspectMilitary: true, MilitaryNoticeAtUtc: at,
            Victims: [new(Victim, at)]);
        (string, int?)[] all = [(FamilyViolenceFields.FosterHomeReportedAt, null), (FamilyViolenceFields.MilitaryNoticeAt, null), (FamilyViolenceFields.NoticeGivenAt, 0)];

        Assert.Empty(Refused(At(Now)));
        Assert.Equal(all, Refused(At(Now.AddMinutes(1))));
        // The minute the incident happened in: a typed time has no seconds.
        Assert.Empty(Refused(At(new DateTime(2026, 6, 15, 22, 30, 0, DateTimeKind.Utc))));
        var early = At(new DateTime(2026, 6, 15, 22, 29, 0, DateTimeKind.Utc));
        Assert.Equal(all, Refused(early));

        // The incident's own time was corrected since: another part of the section can still be saved.
        Assert.Empty(Refused(early with { ChildrenPresent = true }, before: early));
        Assert.Empty(FamilyViolenceEntry.Problems(FamilyViolenceEntry.Empty, early, Everything, occurredOnUtc: null, Now));
    }

    [Fact]
    public void What_an_agency_does_not_ask_is_refused_unless_it_was_recorded_before()
    {
        var asked = new FamilyViolenceQuestions(ByStateLaw: false, Lethality: false);
        var entry = new FamilyViolenceEntry(FamilyViolenceAnswers.Yes, FosterHome: true, FosterHomeReportedAtUtc: Now, SuspectMilitary: true,
            Victims: [new(Victim, Lethality: LethalityResults.Declined)]);

        Assert.Equal([(FamilyViolenceFields.FosterHome, null), (FamilyViolenceFields.SuspectMilitary, null), (FamilyViolenceFields.Lethality, 0)], Refused(entry, asked: asked));
        Assert.Empty(Refused(entry with { ChildrenPresent = false }, before: entry, asked: asked));
        Assert.Equal([(FamilyViolenceFields.FosterHome, null)], Refused(entry with { FosterHome = false, FosterHomeReportedAtUtc = null }, before: entry, asked: asked));
        Assert.Empty(Refused(entry with { FosterHome = null, FosterHomeReportedAtUtc = null, SuspectMilitary = null, Victims = [] }, before: entry, asked: asked));

        Assert.Equal([(FamilyViolenceFields.FosterHomeReportedAt, null), (FamilyViolenceFields.MilitaryNoticeAt, null)],
            Refused(new(FamilyViolenceAnswers.Yes, FosterHome: false, FosterHomeReportedAtUtc: Now, MilitaryNoticeAtUtc: Now)));
    }

    // ----- What is pointed out -----

    private static IReadOnlyList<FamilyViolencePoint> Points(
        FamilyViolenceEntry section, FamilyViolenceFacts? facts = null, FamilyViolenceQuestions? asked = null, FamilyViolenceLaw? law = null, DateTime? now = null) =>
        FamilyViolencePoints.Of(section, facts ?? new(true, false, 0, Occurred), asked ?? new(true, false), law ?? Law, now ?? Now);

    private static (string, string)[] CodesOf(IReadOnlyList<FamilyViolencePoint> points) => [.. points.Select(p => (p.Code, p.State))];

    [Fact]
    public void An_unanswered_report_is_pointed_out_only_where_it_shows_signs()
    {
        Assert.Equal([(FamilyViolencePoints.Answer, FamilyViolencePoints.Missing)], CodesOf(Points(FamilyViolenceEntry.Empty)));
        Assert.Empty(Points(FamilyViolenceEntry.Empty, new(false, false, 0, Occurred)));
        Assert.Empty(Points(new(FamilyViolenceAnswers.No)));
        Assert.Equal([(FamilyViolencePoints.Relationship, FamilyViolencePoints.Note)], CodesOf(Points(new(FamilyViolenceAnswers.No), new(true, true, 1, Occurred))));
    }

    [Theory]
    [InlineData(FamilyViolenceAnswers.Yes)]
    [InlineData(FamilyViolenceAnswers.Possible)]
    public void Each_victim_is_owed_the_notice(string answer)
    {
        var listed = Assert.Single(Points(new(answer)));
        Assert.Equal((FamilyViolencePoints.Victims, "Code of Criminal Procedure art. 5.04(b)"), (listed.Code, listed.Law));

        var other = Guid.NewGuid();
        var notice = Assert.Single(Points(new(answer, Victims: [new(Victim, Now), new(other)])));
        Assert.Equal((FamilyViolencePoints.Notice, FamilyViolencePoints.Missing, (Guid?)other), (notice.Code, notice.State, notice.InvolvementId));
        Assert.False(new FamilyViolenceEntry(answer).IsComplete);
        Assert.False(new FamilyViolenceEntry(answer, Victims: [new(Victim, Now), new(other)]).IsComplete);
        Assert.True(new FamilyViolenceEntry(answer, Victims: [new(Victim, Now), new(other, NoticeNotGiven: FamilyViolenceNoticeReasons.Child)]).IsComplete);
        Assert.True(new FamilyViolenceEntry(FamilyViolenceAnswers.No).IsComplete);
        Assert.False(FamilyViolenceEntry.Empty.IsComplete);
    }

    [Fact]
    public void What_makes_the_emergency_order_mandatory_is_a_deadly_weapon_or_serious_bodily_injury()
    {
        FamilyViolenceEntry Of(bool? weapon, string injury) => new(FamilyViolenceAnswers.Yes, DeadlyWeapon: weapon, Victims: [new(Victim, Now, Injury: injury, InjuriesPhotographed: null)]);
        foreach (var section in new[] { Of(true, FamilyViolenceInjuries.None), Of(false, FamilyViolenceInjuries.Serious) })
        {
            Assert.True(section.OrderMandatory);
            var order = Assert.Single(Points(section), p => p.Code == FamilyViolencePoints.EmergencyOrder);
            Assert.Equal((FamilyViolencePoints.Note, "Code of Criminal Procedure art. 17.292(b)"), (order.State, order.Law));
        }
        Assert.False(Of(false, FamilyViolenceInjuries.Visible).OrderMandatory);
        Assert.False(Of(null, FamilyViolenceInjuries.Reported).OrderMandatory);
    }

    [Fact]
    public void Photographs_are_asked_of_a_visible_injury_and_a_lethality_assessment_where_the_agency_makes_them()
    {
        FamilyViolenceEntry Of(string injury, bool? taken) => With(new(Victim, Now, Injury: injury, InjuriesPhotographed: taken));
        bool Asked(FamilyViolenceEntry section) => Points(section).Any(p => p.Code == FamilyViolencePoints.Photos);

        Assert.True(Asked(Of(FamilyViolenceInjuries.Visible, null)));
        Assert.True(Asked(Of(FamilyViolenceInjuries.Serious, false)));
        Assert.False(Asked(Of(FamilyViolenceInjuries.Visible, true)));
        Assert.False(Asked(Of(FamilyViolenceInjuries.Reported, null)));

        Assert.DoesNotContain(Points(Of(FamilyViolenceInjuries.None, null)), p => p.Code == FamilyViolencePoints.Lethality);
        Assert.Contains(Points(Of(FamilyViolenceInjuries.None, null), asked: Everything), p => p.Code == FamilyViolencePoints.Lethality);
        Assert.DoesNotContain(Points(With(new(Victim, Now, Lethality: LethalityResults.NotDone)), asked: Everything), p => p.Code == FamilyViolencePoints.Lethality);
    }

    [Fact]
    public void A_foster_home_is_reported_within_a_day_of_the_call_and_the_military_told()
    {
        var section = new FamilyViolenceEntry(FamilyViolenceAnswers.Yes, FosterHome: true, SuspectMilitary: true, Victims: [new(Victim, Now)]);

        var due = Points(section, now: Occurred.AddHours(24)).ToDictionary(p => p.Code);
        Assert.Equal((FamilyViolencePoints.Due, (DateTime?)Occurred.AddHours(24), Law.FosterHome),
            (due[FamilyViolencePoints.FosterHome].State, due[FamilyViolencePoints.FosterHome].DueAtUtc, due[FamilyViolencePoints.FosterHome].Law));
        Assert.Equal(FamilyViolencePoints.Missing, due[FamilyViolencePoints.MilitaryNotice].State);
        Assert.Equal(FamilyViolencePoints.Past, Points(section, now: Occurred.AddHours(24).AddMinutes(1)).Single(p => p.Code == FamilyViolencePoints.FosterHome).State);

        Assert.Empty(Points(section with { FosterHomeReportedAtUtc = Now, MilitaryNoticeAtUtc = Now }));
    }

    [Fact]
    public void An_agency_with_no_such_law_on_file_is_shown_no_law_and_nothing_that_only_that_law_asks()
    {
        var section = new FamilyViolenceEntry(FamilyViolenceAnswers.Yes, DeadlyWeapon: true, FosterHome: true, SuspectMilitary: true,
            Victims: [new(Victim, BreathingImpeded: true, Injury: FamilyViolenceInjuries.Serious)]);
        var points = FamilyViolencePoints.Of(section, new(true, true, 1, Occurred), new(false, false), law: null, Now);

        Assert.Equal([FamilyViolencePoints.Notice, FamilyViolencePoints.Unlisted, FamilyViolencePoints.Photos], points.Select(p => p.Code));
        Assert.All(points, p => Assert.Null(p.Law));
        Assert.Null(Oklahoma.FamilyViolenceLawOn(new DateOnly(2026, 6, 15)));
    }

    [Fact]
    public void Breathing_is_an_offense_level_and_a_family_victim_left_out_is_counted_and_not_named()
    {
        var points = Points(With(new(Victim, Now, BreathingImpeded: true)), new(true, true, 2, Occurred)).ToDictionary(p => p.Code);

        Assert.Equal(("Penal Code 22.01(b)(2)(B)", (Guid?)Victim), (points[FamilyViolencePoints.Breathing].Law, points[FamilyViolencePoints.Breathing].InvolvementId));
        Assert.Contains("third degree felony", points[FamilyViolencePoints.Breathing].Text, StringComparison.Ordinal);
        Assert.Null(points[FamilyViolencePoints.Unlisted].InvolvementId);
        Assert.StartsWith("2 victims", points[FamilyViolencePoints.Unlisted].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_law_is_cited_by_the_number_it_had_on_the_day_of_the_report()
    {
        var before = Texas.FamilyViolenceLawOn(new DateOnly(2027, 3, 31))!;
        var after = Texas.FamilyViolenceLawOn(new DateOnly(2027, 4, 1))!;

        Assert.Equal(("Code of Criminal Procedure art. 5.04(b)", "Code of Criminal Procedure art. 5.05(a)", "Code of Criminal Procedure art. 5.05(a-1)",
            "Code of Criminal Procedure art. 5.05(a-2)"), (before.Notice, before.Report, before.FosterHome, before.Military));
        Assert.Equal(("Code of Criminal Procedure art. 5A.006", "Code of Criminal Procedure art. 5A.009(a)", "Code of Criminal Procedure art. 5A.009(c)",
            "Code of Criminal Procedure art. 5A.009(b)"), (after.Notice, after.Report, after.FosterHome, after.Military));
        Assert.Equal((before.EmergencyOrder, before.Breathing), (after.EmergencyOrder, after.Breathing));
    }

    // ----- Which reports it is put to -----

    [Theory]
    [InlineData("22.01(b)(2)", true)]
    [InlineData("22.01(b)(2)(B)", true)]
    [InlineData("22.01 (B)(2)(A)", true)]
    [InlineData("22.01(b-3)", true)]
    [InlineData("22.02(b)(1)", true)]
    [InlineData("22.02(b)(1)(A)", true)]
    [InlineData("22.02(b)(1)(B)", false)]
    [InlineData("25.07", true)]
    [InlineData("25.07(a)(1)", true)]
    [InlineData("25.072", true)]
    [InlineData("25.11(a)", true)]
    [InlineData("22.01(a)(1)", false)]
    [InlineData("22.01(b)(1)", false)]
    [InlineData("22.02(a)(2)", false)]
    [InlineData("25.071", false)]
    [InlineData("25.111", false)]
    [InlineData(null, false)]
    public void A_charge_is_a_sign_by_its_own_statute(string? citation, bool isOne)
    {
        Assert.Equal(isOne, FamilyViolenceCall.IsFamilyViolence(new("TX", "PC", citation)));
        Assert.False(FamilyViolenceCall.IsFamilyViolence(new("OK", "PC", citation)));
        Assert.False(FamilyViolenceCall.IsFamilyViolence(new("TX", "HSC", citation)));
    }

    private static Incident Assault(string relationship)
    {
        var incident = Create(Occurred);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13A"], injuries: ["L"], circumstances: ["06"], relationships: [(1, relationship)]), Context);
        return incident;
    }

    [Theory]
    [InlineData("SE", true, true)]
    [InlineData("BG", true, true)] // dating: the FBI's partner values and Texas's
    [InlineData("OK", true, false)] // "otherwise known" may be family in Texas alone, where the officer says which
    [InlineData("AQ", false, false)]
    [InlineData("ST", false, false)]
    public void A_relationship_is_a_sign_by_the_agencys_state(string relationship, bool inTexas, bool elsewhere)
    {
        Assert.Equal(inTexas, FamilyViolenceCall.IsSignaled(Assault(relationship), [], false, Texas));
        Assert.Equal(elsewhere, FamilyViolenceCall.IsSignaled(Assault(relationship), [], false, Oklahoma));
    }

    [Fact]
    public void A_charge_or_the_officers_own_indicator_is_a_sign_too()
    {
        var incident = Assault("AQ");
        Assert.True(FamilyViolenceCall.IsSignaled(incident, [new("TX", "PC", "31.03"), new("TX", "PC", "25.07")], false, Texas));
        Assert.False(FamilyViolenceCall.IsSignaled(incident, [new("TX", "PC", "31.03")], false, Texas));
        Assert.True(FamilyViolenceCall.IsSignaled(incident, [], arrestMarked: true, Texas));
        incident.SetTexasFamilyViolence(true, Context);
        Assert.True(FamilyViolenceCall.IsSignaled(incident, [], false, Texas));
    }

    // ----- The section on its incident -----

    private static bool Set(IncidentFamilyViolence section, Incident incident, FamilyViolenceEntry entry) => section.Set(incident, entry, Everything, Now, Context);

    [Theory]
    [InlineData("AQ", FamilyViolenceAnswers.Yes, true)]
    [InlineData("SE", FamilyViolenceAnswers.No, false)]
    [InlineData("SE", FamilyViolenceAnswers.Possible, true)] // possible leaves it to the relationships
    [InlineData("AQ", FamilyViolenceAnswers.Possible, false)]
    [InlineData("OK", FamilyViolenceAnswers.Possible, null)]
    [InlineData("OK", FamilyViolenceAnswers.Yes, true)]
    public void The_states_indicator_is_derived_from_the_answer(string relationship, string answer, bool? effective)
    {
        var incident = Assault(relationship);
        Set(new IncidentFamilyViolence(incident), incident, new(answer));

        var indicator = TexasFamilyViolence.Evaluate(incident);
        Assert.Equal((true, effective), (indicator.Applies, indicator.Effective));

        // What the officer said in the NIBRS section itself still goes first.
        incident.SetTexasFamilyViolence(effective != true, Context);
        Assert.Equal(effective != true, TexasFamilyViolence.Evaluate(incident).Effective);
    }

    [Fact]
    public void The_answer_alone_does_not_make_the_states_segment_apply()
    {
        var incident = Create(Occurred);
        incident.AddOffense("23H", Offense(), Context);
        Set(new IncidentFamilyViolence(incident), incident, new(FamilyViolenceAnswers.Yes));

        Assert.False(TexasFamilyViolence.Evaluate(incident).Applies);
        Assert.Null(TexasFamilyViolence.Evaluate(incident).Effective);
    }

    [Fact]
    public void A_save_replaces_the_section_and_says_which_parts_changed_and_never_what_was_answered()
    {
        var incident = Create(Occurred);
        var section = new IncidentFamilyViolence(incident);
        var other = Guid.NewGuid();
        Assert.True(Set(section, incident, new(FamilyViolenceAnswers.Yes, ChildrenPresent: true, EarlierViolence: FamilyViolenceHistory.Yes,
            Victims: [new(Victim, Now, BreathingImpeded: true), new(other, NoticeNotGiven: FamilyViolenceNoticeReasons.NotPresent)])));
        var version = section.SectionVersion;

        // The same again changes nothing.
        incident.ClearDomainEvents();
        Assert.False(Set(section, incident, section.Entry(incident.FamilyViolenceAnswer)));
        Assert.Equal(version, section.SectionVersion);
        Assert.Empty(incident.DomainEvents);

        Assert.True(Set(section, incident, new(FamilyViolenceAnswers.Yes, ChildrenPresent: false, Victims: [new(Victim, Now, BreathingImpeded: false)])));
        Assert.NotEqual(version, section.SectionVersion);
        Assert.Null(section.EarlierViolence);
        Assert.Equal([Victim], section.Entry(null).VictimList.Select(v => v.InvolvementId));
        var said = Assert.IsType<IncidentFamilyViolenceUpdatedDomainEvent>(Assert.Single(incident.DomainEvents));
        Assert.Equal(["answers", "notice to the victim", "victims"], said.ChangedParts);

        // Taking the answer back takes the section back.
        Assert.True(Set(section, incident, FamilyViolenceEntry.Empty));
        Assert.Null(incident.FamilyViolenceAnswer);
        Assert.Equal(FamilyViolenceEntry.Empty with { Victims = [] }, section.Entry(null) with { Victims = [] });
        Assert.Empty(section.Entry(null).VictimList);
    }

    [Fact]
    public void A_refused_save_changes_nothing_and_another_incidents_section_is_no_ones()
    {
        var incident = Create(Occurred);
        var section = new IncidentFamilyViolence(incident);
        Set(section, incident, new(FamilyViolenceAnswers.Yes));
        var version = section.SectionVersion;

        var refused = Assert.Throws<DomainException>(() => Set(section, incident, new(FamilyViolenceAnswers.No, DeadlyWeapon: true)));
        Assert.Equal(IncidentFamilyViolence.CodePrefix + FamilyViolenceFields.DeadlyWeapon, refused.Code);
        Assert.Equal((version, FamilyViolenceAnswers.Yes), (section.SectionVersion, incident.FamilyViolenceAnswer));
        Assert.Throws<InvalidOperationException>(() => Set(section, Create(Occurred), new(FamilyViolenceAnswers.Yes)));
    }

    [Fact]
    public void A_victim_whose_role_changed_keeps_what_was_recorded_of_them()
    {
        var incident = Create(Occurred);
        var section = new IncidentFamilyViolence(incident);
        Set(section, incident, With(new(Victim, Now, Injury: FamilyViolenceInjuries.Visible)));
        var version = section.SectionVersion;

        section.FollowVictim(Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(version, section.SectionVersion);
        var entry = Guid.NewGuid();
        section.FollowVictim(Victim, entry);
        Assert.NotEqual(version, section.SectionVersion);
        Assert.Equal(new FamilyViolenceVictimEntry(entry, Now, Injury: FamilyViolenceInjuries.Visible), Assert.Single(section.Entry(null).VictimList));
    }

    // ----- What a finished report needs -----

    [Fact]
    public void The_section_is_required_by_default_in_Texas_alone()
    {
        var incomplete = new IncidentReportFacts(true, true, true, 1, 1, FamilyViolenceIncomplete: true);

        Assert.Equal(
            [IncidentReportRequirements.FamilyViolence],
            IncidentReportRequirements.Missing(IncidentReportRequirements.DefaultFor(Texas), incomplete));
        Assert.Empty(IncidentReportRequirements.Missing(IncidentReportRequirements.DefaultFor(Oklahoma), incomplete));
        Assert.Equal([IncidentReportRequirements.FamilyViolence], IncidentReportRequirements.Missing(IncidentReportRequirements.All, incomplete));
        Assert.Empty(IncidentReportRequirements.Missing(IncidentReportRequirements.All, incomplete with { FamilyViolenceIncomplete = false }));
    }

    [Fact]
    public void Every_code_fits_its_column_and_every_part_has_a_label()
    {
        IReadOnlyList<FamilyViolenceChoice>[] lists = [FamilyViolenceAnswers.All, FamilyViolenceNoticeReasons.All, FamilyViolenceInjuries.All, FamilyViolenceHistory.All,
            EmergencyOrderRequesters.All, LethalityResults.All];
        Assert.All(lists.SelectMany(l => l), c => Assert.InRange(c.Code.Length, 1, FamilyViolenceAnswers.MaxLength));
        Assert.All(lists, l => Assert.Equal(l.Count, l.Select(c => c.Code).Distinct().Count()));
        var fields = typeof(FamilyViolenceFields).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.All(fields, f => Assert.NotEqual(f, FamilyViolenceFields.Label(f)));
    }
}

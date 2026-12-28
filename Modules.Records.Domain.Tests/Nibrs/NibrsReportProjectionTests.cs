using System.Globalization;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The reportable projection and its fingerprint (roadmap 1.2, specification section 5): stable across runs and
/// cultures, changed by each reportable field, unchanged by the ORI and the submission month, and changed by the
/// projection version.
/// </summary>
public sealed class NibrsReportProjectionTests
{
    private static readonly DateOnly IncidentDate = new(2026, 6, 15);
    private static readonly Guid Person = new("11111111-1111-1111-1111-111111111111");

    /// <summary>
    /// A complete aggravated assault: one offense, one victim, one offender, cleared by an arrest, in a Texas agency
    /// that reports cargo theft. Every build has new ids and the same reportable values.
    /// </summary>
    private static (Incident Incident, NibrsCheckContext Context) Assault()
    {
        var incident = NibrsTestIncident.Create(incidentNum: "26-000100");
        incident.AddOffense("13A", NibrsTestIncident.Offense(weapons: ["12"], bias: ["88"]), NibrsTestIncident.Context);
        incident.AddOffender(NibrsTestIncident.Offender(age: "36", sex: "M", race: "W") with { NameId = Person }, NibrsTestIncident.Context);
        incident.AddVictim(NibrsTestIncident.Person(["13A"], age: "40", sex: "F", race: "W", injuries: ["B"], circumstances: ["01"],
            relationships: [(1, "AQ")]), NibrsTestIncident.Context);

        var arrestees = NibrsTestArrest.ArresteesOn(incident.Id, NibrsTestArrest.Arrest(
            NibrsTestArrest.Details(offense: "13A", age: "36"), person: Person, number: "AR-26-000001", incidents: [incident.Id]));
        var context = NibrsCheckContext.ForTests(IncidentDate, ori: "TX0000000", incidentHour: 22, arrestees: arrestees);
        return (incident, context);
    }

    private static string Fingerprint((Incident Incident, NibrsCheckContext Context) x) =>
        NibrsReportFingerprint.Of(NibrsIncidentReport.Build(x.Incident, x.Context));

    /// <summary>
    /// The pinned assault's fingerprint, recorded once: a change here means every accepted report would be marked changed.
    /// If the projection is meant to change for reports like it, raise NibrsReportProjection.ProjectionVersion and record
    /// the new value. Roadmap 1.10N's Property Segment did not change it (specification 1.10N, D13).
    /// </summary>
    private const string PinnedAssault = "v1:3e18a9a1a6238599441d867e0774cda9526c5b7408c6f501aa2aac27925d80b1";

    /// <summary>
    /// The pinned assault as version 1 kept it when the state accepted it, before roadmap 1.10N built the Property
    /// Segment (<c>Property: []</c>), captured from the code of that time.
    /// </summary>
    private const string AcceptedBeforePropertySegment = """
        {"Version":1,"ReportType":"GroupAIncident","Report":{"Ori":"TX0000000","Administrative":{"IncidentNumber":"26-000100","IncidentDate":"2026-06-15","ReportDateIndicator":null,"IncidentHour":"22","CargoTheft":null,"ExceptionalClearance":"N","ExceptionalClearanceDate":null},"Offenses":[{"OffenseCode":"13A","AttemptedCompleted":"C","OffenderSuspectedOfUsing":["N"],"BiasMotivations":["88"],"LocationType":"20","PremisesEntered":null,"MethodOfEntry":null,"CriminalActivities":[],"Weapons":["12"]}],"Property":[],"Victims":[{"SequenceNumber":1,"OffenseCodes":["13A"],"VictimType":"I","OfficerActivity":null,"OfficerAssignment":null,"OfficerOtherOri":null,"Age":"40","Sex":"F","Race":"W","Ethnicity":null,"ResidentStatus":null,"Circumstances":["01"],"JustifiableHomicideCircumstance":null,"Injuries":["B"],"Relationships":[{"OffenderSequenceNumber":1,"Code":"AQ"}]}],"Offenders":[{"SequenceNumber":1,"Age":"36","Sex":"M","Race":"W","Ethnicity":null}],"Arrestees":[{"SequenceNumber":1,"TransactionNumber":"AR-26-000001","ArrestDate":"2026-06-16","TypeOfArrest":"O","MultipleArresteeIndicator":"N","ArrestOffenseCode":"13A","ArmedWith":["01"],"Age":"36","Sex":"M","Race":"W","Ethnicity":null,"ResidentStatus":null,"JuvenileDisposition":null}],"TexasFamilyViolence":{"FamilyViolence":"N"},"TexasSexualAssault":[],"Version":1}}
        """;

    // ---------------------------------------------------------------------
    // Stability
    // ---------------------------------------------------------------------

    [Fact]
    public void The_fingerprint_is_the_same_on_every_build_and_run()
    {
        var first = Fingerprint(Assault());
        var second = Fingerprint(Assault());

        Assert.Equal(first, second);
        Assert.Equal(PinnedAssault, first);
    }

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("fa-IR")]
    [InlineData("th-TH")]
    [InlineData("de-DE")]
    [InlineData("ja-JP")]
    public void The_fingerprint_does_not_depend_on_the_culture(string culture)
    {
        var invariant = RunIn(CultureInfo.InvariantCulture, () => Fingerprint(Assault()));

        var there = RunIn(new CultureInfo(culture), () => Fingerprint(Assault()));

        Assert.Equal(invariant, there);
    }

    [Fact]
    public void The_fingerprint_does_not_depend_on_the_machines_time_zone()
    {
        // Every date is taken in the record's own zone before the projection (DE 3 and DE 42 are agency-local), so the
        // projection reads no clock and no zone; the same values give the same fingerprint wherever it runs.
        var (incident, context) = Assault();
        var report = NibrsIncidentReport.Build(incident, context);

        Assert.Equal(IncidentDate, report.Administrative.IncidentDate);
        Assert.Equal("22", report.Administrative.IncidentHour);
        Assert.Equal(NibrsTestArrest.ArrestDate, report.Arrestees.Single().ArrestDate);
        Assert.Equal(Fingerprint(Assault()), NibrsReportFingerprint.Of(report));
    }

    [Fact]
    public void The_ori_is_not_part_of_the_fingerprint_but_is_kept_with_the_report_and_its_keys()
    {
        var (incident, context) = Assault();
        var report = NibrsIncidentReport.Build(incident, context);
        var otherOri = NibrsIncidentReport.Build(incident, context with { Ori = "TX1234567" });
        var noOri = NibrsIncidentReport.Build(incident, context with { Ori = null });

        Assert.Equal(NibrsReportFingerprint.Of(report), NibrsReportFingerprint.Of(otherOri));
        Assert.Equal(NibrsReportFingerprint.Of(report), NibrsReportFingerprint.Of(noOri));
        Assert.Equal(new NibrsReportKeys("TX0000000", "26-000100", IncidentDate), report.Keys);
        Assert.Equal("TX1234567", otherOri.Keys.Ori);
    }

    [Fact]
    public void A_victims_name_link_is_not_part_of_the_report_or_its_fingerprint()
    {
        // Roadmap 1.13 PR 6 (D17): linking a business victim to its organization, or a person victim to a name, never
        // re-queues a report the state accepted, since the link is not reported.
        var (incident, context) = Assault();
        var business = incident.AddVictim(NibrsTestIncident.NonPerson("B", "13A"), NibrsTestIncident.Context);
        var person = incident.Victims.Single(v => v.Id != business.Id);
        var before = NibrsIncidentReport.Build(incident, context);

        incident.UpdateVictim(business.Id, business.Details with { NameId = Guid.NewGuid() }, NibrsTestIncident.Context);
        incident.UpdateVictim(person.Id, person.Details with { NameId = Guid.NewGuid() }, NibrsTestIncident.Context);
        var after = NibrsIncidentReport.Build(incident, context);

        Assert.Equal(NibrsReportFingerprint.Of(before), NibrsReportFingerprint.Of(after));
        Assert.Equal(NibrsReportFingerprint.Segments(before), NibrsReportFingerprint.Segments(after));
    }

    [Fact]
    public void The_submission_month_is_not_part_of_the_fingerprint()
    {
        // The projection has no submission month or year: a report submitted in July or in December is the same report.
        var (incident, context) = Assault();

        var july = NibrsIncidentReport.Build(incident, context with { Today = new DateOnly(2026, 7, 5) });
        var december = NibrsIncidentReport.Build(incident, context with { Today = new DateOnly(2026, 12, 5) });

        Assert.Equal(NibrsReportFingerprint.Of(july), NibrsReportFingerprint.Of(december));
    }

    [Fact]
    public void The_fingerprint_changes_with_the_projection_version_and_says_which()
    {
        var (incident, context) = Assault();
        var report = NibrsIncidentReport.Build(incident, context);
        var next = report with { Version = NibrsReportProjection.ProjectionVersion + 1 };

        Assert.StartsWith($"v{NibrsReportProjection.ProjectionVersion}:", NibrsReportFingerprint.Of(report));
        Assert.StartsWith($"v{NibrsReportProjection.ProjectionVersion + 1}:", NibrsReportFingerprint.Of(next));
        Assert.NotEqual(NibrsReportFingerprint.Of(report).Split(':')[1], NibrsReportFingerprint.Of(next).Split(':')[1]);
    }

    [Fact]
    public void The_order_codes_were_entered_in_does_not_change_the_fingerprint()
    {
        var one = Assault();
        var two = Assault();
        var offense = one.Incident.Offenses.Single();
        one.Incident.UpdateOffense(offense.Id, "13A", NibrsTestIncident.Offense(weapons: ["12", "40"], bias: ["88"]), NibrsTestIncident.Context);
        var other = two.Incident.Offenses.Single();
        two.Incident.UpdateOffense(other.Id, "13A", NibrsTestIncident.Offense(weapons: ["40", "12"], bias: ["88"]), NibrsTestIncident.Context);

        // A second offense added before or after: offenses are ordered by code, not by when they were added.
        one.Incident.AddOffense("290", NibrsTestIncident.Offense(location: "20"), NibrsTestIncident.Context);
        var first = two.Incident.Offenses.Single();
        two.Incident.RemoveOffense(first.Id, NibrsTestIncident.Context);
        two.Incident.AddOffense("290", NibrsTestIncident.Offense(location: "20"), NibrsTestIncident.Context);
        two.Incident.AddOffense("13A", NibrsTestIncident.Offense(weapons: ["40", "12"], bias: ["88"]), NibrsTestIncident.Context);
        var victim = two.Incident.Victims.Single();
        two.Incident.UpdateVictim(victim.Id, NibrsTestIncident.Person(["13A"], age: "40", sex: "F", race: "W", injuries: ["B"], circumstances: ["01"],
            relationships: [(1, "AQ")]), NibrsTestIncident.Context);

        Assert.Equal(Fingerprint(one), Fingerprint(two));
    }

    // ---------------------------------------------------------------------
    // Each reportable field
    // ---------------------------------------------------------------------

    private static void UpdateVictim(Incident incident, Func<IncidentVictimDetails, IncidentVictimDetails> change)
    {
        var victim = incident.Victims.Single();
        incident.UpdateVictim(victim.Id, change(victim.Details), NibrsTestIncident.Context);
    }

    private static void UpdateOffense(Incident incident, Func<IncidentOffenseDetails, IncidentOffenseDetails> change, string code = "13A")
    {
        var offense = incident.Offenses.Single();
        incident.UpdateOffense(offense.Id, code, change(offense.Details), NibrsTestIncident.Context);
    }

    private static void UpdateOffender(Incident incident, Func<IncidentOffenderDetails, IncidentOffenderDetails> change)
    {
        var offender = incident.Offenders.Single();
        incident.UpdateOffender(offender.Id, change(offender.Details), NibrsTestIncident.Context);
    }

    private static NibrsCheckContext WithArrestee(NibrsCheckContext context, Guid incidentId, NibrsArresteeDetails details,
        string number = "AR-26-000001", DateOnly? date = null) =>
        context with
        {
            Arrestees = NibrsTestArrest.ArresteesOn(incidentId,
                NibrsTestArrest.Arrest(details, person: Person, number: number, date: date, incidents: [incidentId])),
        };

    private static readonly NibrsArresteeDetails Arrestee = NibrsTestArrest.Details(offense: "13A", age: "36");

    /// <summary>One change to one reportable data element each, named by the element.</summary>
    public static TheoryData<string> Changes => new(ChangeList.Keys);

    private static readonly Dictionary<string, Func<Incident, NibrsCheckContext, NibrsCheckContext>> ChangeList = new()
    {
        ["DE 2 incident number"] = (i, c) => { i.CorrectIncidentNumber("26-000101", "Typed wrong at entry", NibrsTestIncident.Context, TimeSpan.FromMinutes(30)); return c; },
        ["DE 2A cargo theft"] = (i, c) => { i.SetCargoTheft(false, NibrsTestIncident.Context); return c; },
        ["DE 3 date"] = (_, c) => c with { IncidentDate = IncidentDate.AddDays(-1) },
        ["DE 3 hour"] = (_, c) => c with { IncidentHour = 21 },
        ["DE 3 report date"] = (_, c) => c with { IsReportDate = true },
        ["DE 4 clearance"] = (i, c) => { i.ClearExceptionally("B", IncidentDate.AddDays(3), true, null, null, IncidentDate.AddDays(10), NibrsTestIncident.Context, TimeSpan.FromMinutes(30)); return c; },
        ["DE 6 offense"] = (i, c) => { UpdateOffense(i, d => d, code: "13B"); return c; },
        ["DE 7 attempted"] = (i, c) => { UpdateOffense(i, d => d with { AttemptedCompleted = "A" }); return c; },
        ["DE 8 suspected of using"] = (i, c) => { UpdateOffense(i, d => d with { OffenderSuspectedOfUsing = ["A"] }); return c; },
        ["DE 8A bias"] = (i, c) => { UpdateOffense(i, d => d with { BiasMotivations = ["99"] }); return c; },
        ["DE 9 location"] = (i, c) => { UpdateOffense(i, d => d with { LocationType = "13" }); return c; },
        ["DE 13 weapon"] = (i, c) => { UpdateOffense(i, d => d with { Weapons = [new NibrsWeapon("12", Automatic: false), new NibrsWeapon("40")] }); return c; },
        ["DE 25 victim type"] = (i, c) => { UpdateVictim(i, d => d with { VictimType = "L", OfficerActivity = "01", OfficerAssignment = "F" }); return c; },
        ["DE 26 victim age"] = (i, c) => { UpdateVictim(i, d => d with { Age = "41" }); return c; },
        ["DE 27 victim sex"] = (i, c) => { UpdateVictim(i, d => d with { Sex = "M" }); return c; },
        ["DE 28 victim race"] = (i, c) => { UpdateVictim(i, d => d with { Race = "B" }); return c; },
        ["DE 29 victim ethnicity"] = (i, c) => { UpdateVictim(i, d => d with { Ethnicity = "H" }); return c; },
        ["DE 30 victim resident status"] = (i, c) => { UpdateVictim(i, d => d with { ResidentStatus = "R" }); return c; },
        ["DE 31 circumstance"] = (i, c) => { UpdateVictim(i, d => d with { Circumstances = ["02"] }); return c; },
        ["DE 33 injury"] = (i, c) => { UpdateVictim(i, d => d with { Injuries = ["I"] }); return c; },
        ["DE 35 relationship"] = (i, c) => { UpdateVictim(i, d => d with { Relationships = [new NibrsRelationship(1, "ST")] }); return c; },
        ["DE 37 offender age"] = (i, c) => { UpdateOffender(i, d => d with { Age = "37" }); return c; },
        ["DE 38 offender sex"] = (i, c) => { UpdateOffender(i, d => d with { Sex = "F" }); return c; },
        ["DE 39 offender race"] = (i, c) => { UpdateOffender(i, d => d with { Race = "B" }); return c; },
        ["DE 39A offender ethnicity"] = (i, c) => { UpdateOffender(i, d => d with { Ethnicity = "N" }); return c; },
        ["a second offender"] = (i, c) => { i.AddOffender(NibrsTestIncident.Offender(), NibrsTestIncident.Context); return c; },
        ["no arrestee"] = (_, c) => c with { Arrestees = [] },
        ["DE 41 transaction number"] = (i, c) => WithArrestee(c, i.Id, Arrestee, number: "AR-26-000002"),
        ["DE 42 arrest date"] = (i, c) => WithArrestee(c, i.Id, Arrestee, date: NibrsTestArrest.ArrestDate.AddDays(1)),
        ["DE 43 type of arrest"] = (i, c) => WithArrestee(c, i.Id, Arrestee with { TypeOfArrest = "T" }),
        ["DE 45 arrest offense"] = (i, c) => WithArrestee(c, i.Id, Arrestee with { ArrestOffenseCode = "13B" }),
        ["DE 46 armed with"] = (i, c) => WithArrestee(c, i.Id, Arrestee with { ArmedWith = [new NibrsWeapon("12")] }),
        ["DE 47 arrestee age"] = (i, c) => WithArrestee(c, i.Id, Arrestee with { Age = "37" }),
        ["DE 48 arrestee sex"] = (i, c) => WithArrestee(c, i.Id, Arrestee with { Sex = "F" }),
        ["DE 49 arrestee race"] = (i, c) => WithArrestee(c, i.Id, Arrestee with { Race = "B" }),
        ["DE 50 arrestee ethnicity"] = (i, c) => WithArrestee(c, i.Id, Arrestee with { Ethnicity = "H" }),
        ["DE 51 arrestee resident status"] = (i, c) => WithArrestee(c, i.Id, Arrestee with { ResidentStatus = "N" }),
        ["DE 52 juvenile disposition"] = (i, c) => WithArrestee(c, i.Id, Arrestee with { Age = "16", JuvenileDisposition = "H" }),
        ["Texas T2 family violence"] = (i, c) => { i.SetTexasFamilyViolence(true, NibrsTestIncident.Context); return c; },
        ["Texas Segment 9 line"] = (i, c) => { i.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, ["04"], null), NibrsTestIncident.Context); return c; },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void The_fingerprint_changes_with_each_reportable_field(string change)
    {
        var before = Fingerprint(Assault());
        var (incident, context) = Assault();

        var changedContext = ChangeList[change](incident, context);

        Assert.NotEqual(before, NibrsReportFingerprint.Of(NibrsIncidentReport.Build(incident, changedContext)));
    }

    [Fact]
    public void The_changed_segments_name_where_the_report_differs()
    {
        // The change summary names the segment groups whose canonical form differs.
        var (incident, context) = Assault();
        var accepted = NibrsIncidentReport.Build(incident, context);
        UpdateVictim(incident, d => d with { Age = "41" });

        var changed = NibrsReportFingerprint.ChangedSegments(accepted, NibrsIncidentReport.Build(incident, context));

        Assert.Equal([NibrsReportFingerprint.Victim], changed);
    }

    // ---------------------------------------------------------------------
    // What the projection holds
    // ---------------------------------------------------------------------

    [Fact]
    public void The_administrative_segment_reports_the_hour_cargo_theft_and_clearance_as_nibrs_codes()
    {
        var (incident, context) = Assault();
        incident.SetCargoTheft(false, NibrsTestIncident.Context);

        var report = NibrsIncidentReport.Build(incident, context);

        Assert.Equal(new NibrsAdministrativeSegment("26-000100", IncidentDate, null, "22", "N", "N", null), report.Administrative);
        Assert.Empty(report.Property);
    }

    [Fact]
    public void An_unknown_hour_and_a_report_date_are_blank_and_R()
    {
        var (incident, context) = Assault();

        Assert.Null(NibrsIncidentReport.Build(incident, context with { IncidentHour = null }).Administrative.IncidentHour);
        var reportDate = NibrsIncidentReport.Build(incident, context with { IsReportDate = true }).Administrative;
        Assert.Equal(("R", (string?)null), (reportDate.ReportDateIndicator, reportDate.IncidentHour));
    }

    [Fact]
    public void An_agency_that_does_not_report_cargo_theft_leaves_de_2a_out()
    {
        var (incident, context) = Assault();
        incident.SetCargoTheft(true, NibrsTestIncident.Context);

        Assert.Null(NibrsIncidentReport.Build(incident, context with { ReportsCargoTheft = false }).Administrative.CargoTheft);
    }

    [Fact]
    public void Incident_numbers_are_reported_in_capitals()
    {
        var incident = NibrsTestIncident.Create(incidentNum: "26-ab01");
        incident.AddOffense("13A", NibrsTestIncident.Offense(weapons: ["12"]), NibrsTestIncident.Context);

        Assert.Equal("26-AB01", NibrsIncidentReport.Build(incident, NibrsTestIncident.CheckContext).Administrative.IncidentNumber);
    }

    [Fact]
    public void The_arrestee_segment_is_built_from_the_apprehensions_primary_record()
    {
        var (incident, context) = Assault();

        var arrestee = Assert.Single(NibrsIncidentReport.Build(incident, context).Arrestees);

        Assert.Equal(new NibrsArresteeSegment(1, "AR-26-000001", NibrsTestArrest.ArrestDate, "O", "N", "13A", [], "36", "M", "W", null, null, null),
            arrestee with { ArmedWith = [] });
        Assert.Equal(["01"], arrestee.ArmedWith);
    }

    [Fact]
    public void A_texas_agency_reports_segment_8_and_segment_9_and_another_state_does_not()
    {
        var (incident, context) = Assault();
        incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, ["04"], null), NibrsTestIncident.Context);

        var texas = NibrsIncidentReport.Build(incident, context);
        var oklahoma = NibrsIncidentReport.Build(incident, context with { State = StateProfile.FromConfigValue("OK"), Ori = "OK0000000" });

        Assert.Equal(new TexasFamilyViolenceSegment("N"), texas.TexasFamilyViolence);
        var line = Assert.Single(texas.TexasSexualAssault);
        Assert.Equal((1, 1, "04"), (line.VictimSequenceNumber, line.OffenderSequenceNumber, line.Codes.Single()));
        Assert.Null(oklahoma.TexasFamilyViolence);
        Assert.Empty(oklahoma.TexasSexualAssault);
    }

    [Fact]
    public void A_segment_9_line_takes_its_arrest_transaction_number_from_the_offenders_370_arrest()
    {
        // T-936: the line names the arrest of that offender's person with DE 45 370 or 90C.
        var (incident, context) = Assault();
        incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, ["06"], new TexasSexOffenseDetails
        {
            VictimAge = "1416", VictimSex = "F", VictimRace = "W", OffenderAge = "36", OffenderSex = "M", OffenderRace = "W",
            Relationship = "AQ", Weapons = [new NibrsWeapon("99")], Injuries = ["N"], LocationType = "20", OffenderSuspectedOfUsing = ["N"],
            BiasMotivations = ["88"],
        }), NibrsTestIncident.Context);

        var withoutArrest = Assert.Single(NibrsIncidentReport.Build(incident, context).TexasSexualAssault);
        var with370 = Assert.Single(NibrsIncidentReport.Build(incident, WithArrestee(context, incident.Id, Arrestee with { ArrestOffenseCode = "370" })).TexasSexualAssault);

        Assert.Null(withoutArrest.ArrestTransactionNumber);
        Assert.Equal(("AR-26-000001", 1), (with370.ArrestTransactionNumber, with370.ArresteeSequenceNumber));
        // DPS's Segment 9 notes: the youngest age of a range.
        Assert.Equal("14", with370.Extended!.VictimAge);
    }

    [Fact]
    public void Whether_an_incident_is_a_group_a_report()
    {
        var texas = NibrsTestIncident.TexasContext;
        var oklahoma = NibrsTestIncident.CheckContext;
        var incident = NibrsTestIncident.Create();
        // A standalone Segment 9 (DPS "Standalone Segment 9 submissions"): an 08 line with no Group A offense.
        incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 0, ["08"], new TexasSexOffenseDetails
        {
            VictimAge = "30", VictimSex = "F", VictimRace = "W", OffenderAge = "00", OffenderSex = "U", OffenderRace = "U",
            Relationship = "RU", Weapons = [new NibrsWeapon("99")], Injuries = ["N"], LocationType = "20", OffenderSuspectedOfUsing = ["N"],
            BiasMotivations = ["88"],
        }), NibrsTestIncident.Context);

        Assert.Contains("draft", NibrsIncidentReport.WhyNotReported(incident, texas)!.Detail);

        incident.Open(NibrsTestIncident.Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        Assert.Null(NibrsIncidentReport.WhyNotReported(incident, texas));
        Assert.Equal(NibrsNotReportedReason.NoGroupAOffense, NibrsIncidentReport.WhyNotReported(incident, oklahoma)!.Reason);

        incident.Void("Entered in error", NibrsTestIncident.Context, TimeSpan.FromMinutes(30));
        Assert.Contains("voided", NibrsIncidentReport.WhyNotReported(incident, texas)!.Detail);
    }

    // ---------------------------------------------------------------------
    // Group B
    // ---------------------------------------------------------------------

    [Fact]
    public void A_group_b_report_is_the_primary_records_arrestee_with_no_de_44()
    {
        var (apprehension, classification) = NibrsTestArrest.Classify([NibrsTestArrest.Arrest(NibrsTestArrest.Details(offense: "90C"), number: "AR-26-000009")]).Single();

        var report = NibrsGroupBArrestReport.Build(apprehension, classification, new NibrsArrestCheckContext("TX0000000", new DateOnly(2026, 11, 26)));

        Assert.Equal(NibrsReportType.GroupBArrest, report.ReportType);
        Assert.Equal((1, "AR-26-000009", (string?)null, "90C"),
            (report.Arrestee.SequenceNumber, report.Arrestee.TransactionNumber, report.Arrestee.MultipleArresteeIndicator, report.Arrestee.ArrestOffenseCode));
        Assert.Equal(new NibrsReportKeys("TX0000000", "AR-26-000009", NibrsTestArrest.ArrestDate), report.Keys);
        Assert.Null(NibrsGroupBArrestReport.WhyNotReported(apprehension, classification, NibrsArrestSourceKind.Arrest, apprehension.Primary.Id));
    }

    [Fact]
    public void Only_a_group_b_apprehension_builds_a_group_b_report()
    {
        var incidentId = Guid.NewGuid();
        var (apprehension, classification) = NibrsTestArrest.Classify(
            [NibrsTestArrest.Arrest(NibrsTestArrest.Details(offense: "90C"), incidents: [incidentId])], NibrsTestArrest.Incident(incidentId)).Single();

        Assert.Throws<ArgumentException>(() => NibrsGroupBArrestReport.Build(apprehension, classification, new NibrsArrestCheckContext("TX0000000", new DateOnly(2026, 11, 26))));
        var why = NibrsGroupBArrestReport.WhyNotReported(apprehension, classification, NibrsArrestSourceKind.Arrest, apprehension.Primary.Id)!;
        Assert.Equal(NibrsNotReportedReason.ArresteeOnIncident, why.Reason);
        Assert.Contains("arrestee", why.Detail);
        // What is stored and listed does not say an incident is linked.
        Assert.DoesNotContain("incident", why.Neutral, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_group_b_report_kept_under_a_record_that_is_no_longer_the_primary_is_not_reported()
    {
        var person = Guid.NewGuid();
        var citation = NibrsTestArrest.Citation(NibrsTestArrest.Details(type: null, offense: "90C"), person: person);
        var arrest = NibrsTestArrest.Arrest(NibrsTestArrest.Details(offense: "90C"), person: person, number: "AR-26-000010");
        var (apprehension, classification) = NibrsTestArrest.Classify([citation, arrest]).Single();

        var why = NibrsGroupBArrestReport.WhyNotReported(apprehension, classification, NibrsArrestSourceKind.Citation, citation.Id)!;
        Assert.Equal(NibrsNotReportedReason.ReportedUnderAnotherRecord, why.Reason);
        Assert.Contains("Arrest AR-26-000010", why.Detail);
        // What is stored, listed and audited names no other record.
        Assert.DoesNotContain("AR-26", why.Neutral);
    }

    // ---------------------------------------------------------------------
    // JSON
    // ---------------------------------------------------------------------

    [Fact]
    public void A_report_read_back_from_its_json_has_the_same_fingerprint()
    {
        var (incident, context) = Assault();
        incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, ["04"], null), NibrsTestIncident.Context);
        var report = NibrsIncidentReport.Build(incident, context);
        var (apprehension, classification) = NibrsTestArrest.Classify([NibrsTestArrest.Arrest(NibrsTestArrest.Details(offense: "90C"))]).Single();
        var groupB = NibrsGroupBArrestReport.Build(apprehension, classification, new NibrsArrestCheckContext(null, new DateOnly(2026, 11, 26)));

        var incidentBack = NibrsReportJson.TryRead(NibrsReportJson.Serialize(report));
        var groupBBack = NibrsReportJson.TryRead(NibrsReportJson.Serialize(groupB));

        Assert.Equal(NibrsReportFingerprint.Of(report), NibrsReportFingerprint.Of(Assert.IsType<NibrsIncidentReport>(incidentBack)));
        Assert.Equal(NibrsReportFingerprint.Of(groupB), NibrsReportFingerprint.Of(Assert.IsType<NibrsGroupBArrestReport>(groupBBack)));
        Assert.Equal(NibrsReportProjection.ProjectionVersion, NibrsReportJson.VersionOf(NibrsReportJson.Serialize(report)));
        Assert.Null(NibrsReportJson.TryRead("not json"));
    }

    [Fact]
    public void A_report_kept_under_another_projection_version_is_read_only_by_the_any_version_reader()
    {
        var (incident, context) = Assault();
        var json = NibrsReportJson.Serialize(NibrsIncidentReport.Build(incident, context));
        var at = json.IndexOf($"\"Version\":{NibrsReportProjection.ProjectionVersion}", StringComparison.Ordinal);
        var older = json[..at] + "\"Version\":0" + json[(at + $"\"Version\":{NibrsReportProjection.ProjectionVersion}".Length)..];

        // Never compared as this version's (D13: "resubmit it whole"), but its shape is read for what a version leaves alone.
        Assert.Equal(0, NibrsReportJson.VersionOf(older));
        Assert.Null(NibrsReportJson.TryRead(older));
        var read = Assert.IsType<NibrsIncidentReport>(NibrsReportJson.TryReadAnyVersion(older));
        Assert.Equal(incident.Offenses.Count, read.Offenses.Count);
        Assert.Null(NibrsReportJson.TryReadAnyVersion(""));
        Assert.Null(NibrsReportJson.TryReadAnyVersion("not json"));
    }

    // ---------------------------------------------------------------------
    // The Property Segment (roadmap 1.10N, D11 and D13)
    // ---------------------------------------------------------------------

    private static NibrsPropertyEntry StolenEntry(string code, long value) =>
        new(Guid.NewGuid(), 1, "7", code, code, value, false, IncidentDate);

    [Fact]
    public void A_report_with_no_property_keeps_its_pinned_fingerprint_whether_or_not_the_property_is_loaded()
    {
        // D13: the Property group is still exactly "count=0" with no segment, so no accepted report without property is
        // marked changed by 1.10N, and the projection version stays 1.
        var (incident, context) = Assault();

        Assert.Equal(1, NibrsReportProjection.ProjectionVersion);
        Assert.Equal(PinnedAssault, Fingerprint((incident, context)));
        Assert.Equal(PinnedAssault, Fingerprint((incident, context with { Property = [] })));
    }

    [Fact]
    public void While_the_property_is_not_loaded_no_property_segment_is_written()
    {
        // D11: an attempted burglary would report the derived None and a stolen item a Stolen segment; with no property loaded
        // (the context's Property null, as only tests leave it since 1.10N PR 3's loader) nothing is projected.
        var incident = NibrsTestIncident.Create();
        incident.AddOffense("220", NibrsTestIncident.Offense(attemptedCompleted: "A", methodOfEntry: "F"), NibrsTestIncident.Context);
        var context = NibrsCheckContext.ForTests(IncidentDate);

        Assert.Empty(NibrsIncidentReport.Build(incident, context).Property);
        Assert.Equal(["1"], NibrsIncidentReport.Build(incident, context with { Property = [] }).Property.Select(p => p.LossType));
        Assert.Equal(["7"], NibrsIncidentReport.Build(incident, context with { Property = [StolenEntry("04", 120)] }).Property.Select(p => p.LossType));
    }

    [Fact]
    public void An_accepted_version_1_projection_reads_back_and_compares_segment_by_segment()
    {
        var accepted = Assert.IsType<NibrsIncidentReport>(NibrsReportJson.TryRead(AcceptedBeforePropertySegment));
        var (incident, context) = Assault();

        Assert.Empty(accepted.Property);
        Assert.Equal(PinnedAssault, NibrsReportFingerprint.Of(accepted));
        Assert.Empty(NibrsReportFingerprint.ChangedSegments(accepted, NibrsIncidentReport.Build(incident, context with { Property = [] })));

        // A report that gains property is marked changed in its Property segment only.
        var withProperty = NibrsIncidentReport.Build(incident, context with { Property = [StolenEntry("13", 400)] });
        Assert.Equal([NibrsReportFingerprint.Property], NibrsReportFingerprint.ChangedSegments(accepted, withProperty));
    }

    /// <summary>The pinned assault's report with a Recovered, a Seized (drugs) and a Stolen segment written into it.</summary>
    private static NibrsIncidentReport WithProperty()
    {
        var (incident, context) = Assault();
        return NibrsIncidentReport.Build(incident, context) with
        {
            Property =
            [
                new NibrsPropertySegment("5", [new NibrsPropertyDescription("03", 8_000, new DateOnly(2026, 6, 20))], null, 1, []),
                new NibrsPropertySegment("6", [new NibrsPropertyDescription("10", null, null)], null, null, [new NibrsDrugEntry("E", 0.953m, "OZ")]),
                new NibrsPropertySegment("7", [new NibrsPropertyDescription("03", 9_000, null), new NibrsPropertyDescription("17", 500, null)], 1, null, []),
            ],
        };
    }

    [Fact]
    public void The_property_groups_canonical_form_is_pinned()
    {
        // Recorded once, as the assault's is: once accepted reports carry property (1.10N PR 3), a change to how the group
        // is written would mark every one of them changed. Drug entries (PR 2b) are written already, so 2b adds no form.
        Assert.Equal(PinnedWithProperty, NibrsReportFingerprint.Of(WithProperty()));
    }

    private const string PinnedWithProperty = "v1:c548205bfb672397da694cf5af9abf013e2d82ae1a4c65991120b35de6895fa2";

    private static NibrsIncidentReport ChangeSegment(NibrsIncidentReport report, int index, Func<NibrsPropertySegment, NibrsPropertySegment> change) =>
        report with { Property = report.Property.Select((s, i) => i == index ? change(s) : s).ToList() };

    private static NibrsPropertySegment ChangeDescription(NibrsPropertySegment segment, int index, Func<NibrsPropertyDescription, NibrsPropertyDescription> change) =>
        segment with { Descriptions = segment.Descriptions.Select((d, i) => i == index ? change(d) : d).ToList() };

    private static readonly Dictionary<string, Func<NibrsIncidentReport, NibrsIncidentReport>> PropertyChangeList = new()
    {
        ["DE 14 loss type"] = r => ChangeSegment(r, 2, s => s with { LossType = "4" }),
        ["DE 15 description"] = r => ChangeSegment(r, 2, s => ChangeDescription(s, 1, d => d with { Code = "13" })),
        ["DE 16 value"] = r => ChangeSegment(r, 2, s => ChangeDescription(s, 1, d => d with { Value = 501 })),
        ["DE 16 blank"] = r => ChangeSegment(r, 2, s => ChangeDescription(s, 1, d => d with { Value = null })),
        ["DE 17 date recovered"] = r => ChangeSegment(r, 0, s => ChangeDescription(s, 0, d => d with { DateRecovered = new DateOnly(2026, 6, 21) })),
        ["DE 18 stolen vehicles"] = r => ChangeSegment(r, 2, s => s with { StolenVehicles = 2 }),
        ["DE 19 recovered vehicles"] = r => ChangeSegment(r, 0, s => s with { RecoveredVehicles = null }),
        ["DE 20 drug type"] = r => ChangeSegment(r, 1, s => s with { Drugs = [new NibrsDrugEntry("A", 0.953m, "OZ")] }),
        ["DE 21 quantity"] = r => ChangeSegment(r, 1, s => s with { Drugs = [new NibrsDrugEntry("E", 0.954m, "OZ")] }),
        ["DE 22 measurement"] = r => ChangeSegment(r, 1, s => s with { Drugs = [new NibrsDrugEntry("E", 0.953m, "GM")] }),
        ["a description more"] = r => ChangeSegment(r, 2, s => s with { Descriptions = [.. s.Descriptions, new NibrsPropertyDescription("20", 40, null)] }),
        ["a drug entry more"] = r => ChangeSegment(r, 1, s => s with { Drugs = [.. s.Drugs, new NibrsDrugEntry("U", 1m, "XX")] }),
        ["a segment fewer"] = r => r with { Property = r.Property.Take(2).ToList() },
    };

    public static TheoryData<string> PropertyChanges => new(PropertyChangeList.Keys);

    [Theory]
    [MemberData(nameof(PropertyChanges))]
    public void The_property_group_changes_with_each_property_data_element_and_names_only_property(string change)
    {
        var before = WithProperty();

        var after = PropertyChangeList[change](before);

        Assert.NotEqual(NibrsReportFingerprint.Of(before), NibrsReportFingerprint.Of(after));
        Assert.Equal([NibrsReportFingerprint.Property], NibrsReportFingerprint.ChangedSegments(before, after));
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("ar-SA")]
    [InlineData("fa-IR")]
    public void The_property_group_does_not_depend_on_the_culture(string culture)
    {
        // DE 21's decimals are written invariantly with three places, whatever the machine's decimal separator.
        var invariant = RunIn(CultureInfo.InvariantCulture, () => NibrsReportFingerprint.Of(WithProperty()));

        Assert.Equal(invariant, RunIn(new CultureInfo(culture), () => NibrsReportFingerprint.Of(WithProperty())));
    }

    [Fact]
    public void A_report_with_property_read_back_from_its_json_has_the_same_fingerprint()
    {
        var report = WithProperty();

        var back = Assert.IsType<NibrsIncidentReport>(NibrsReportJson.TryRead(NibrsReportJson.Serialize(report)));

        Assert.Equal(NibrsReportFingerprint.Of(report), NibrsReportFingerprint.Of(back));
        Assert.Empty(NibrsReportFingerprint.ChangedSegments(report, back));
    }

    // ---------------------------------------------------------------------
    // Drugs in the projection (roadmap 1.10N PR 2b, D6, D7 and D14)
    // ---------------------------------------------------------------------

    private static NibrsPropertyEntry SeizedDrugs(params NibrsPropertyDrugLine[] lines) =>
        new(Guid.NewGuid(), 1, "6", "10", "10", null, false, IncidentDate, lines);

    private static (Incident Incident, NibrsCheckContext Context) DrugCase(params NibrsPropertyDrugLine[] lines)
    {
        var incident = NibrsTestIncident.Create();
        incident.AddOffense("35A", NibrsTestIncident.Offense(attemptedCompleted: "C", location: "13", activities: ["P"]), NibrsTestIncident.Context);
        return (incident, NibrsCheckContext.ForTests(IncidentDate) with { Property = [SeizedDrugs(lines)] });
    }

    private static readonly NibrsPropertyDrugLine[] ThreeDrugs =
        [new("A", 1.5m, "KG"), new("E", 2.125m, "LB"), new("F", 2m, "FO")];

    private static readonly NibrsPropertyDrugLine[] FourDrugs = [.. ThreeDrugs, new("P", 500m, "DU")];

    [Fact]
    public void A_drug_case_projects_its_seized_drugs_in_the_seized_segment()
    {
        var (incident, context) = DrugCase(FourDrugs);

        var seized = Assert.Single(NibrsIncidentReport.Build(incident, context).Property);

        Assert.Equal("6", seized.LossType);
        Assert.Equal([new NibrsPropertyDescription("10", null, null)], seized.Descriptions);
        // Texas by default: P ranks third, ahead of crack, so those two are reported (in code order).
        Assert.Equal([new NibrsDrugEntry("A", 1.5m, "KG"), new NibrsDrugEntry("P", 500m, "DU"), new NibrsDrugEntry("X", null, null)], seized.Drugs);
    }

    [Fact]
    public void Up_to_three_drug_entries_project_the_same_whatever_the_drug_order_or_the_incidents_choice()
    {
        // D6: ordering three or fewer by code keeps a choice that changes nothing reported out of the projection, so it
        // marks no accepted report changed.
        var (incident, context) = DrugCase(ThreeDrugs);
        var before = NibrsIncidentReport.Build(incident, context);

        incident.SetNibrsDrugPriority(["F", "E"], NibrsTestIncident.Context);
        var after = NibrsIncidentReport.Build(incident, context with { DrugPriority = NibrsDrugPriorities.National });

        Assert.Equal(NibrsReportFingerprint.Of(before), NibrsReportFingerprint.Of(after));
    }

    [Fact]
    public void Past_three_drug_entries_the_choice_and_the_agencys_order_change_only_the_property_and_drug_overflow_groups()
    {
        // D14: the effective drug order is part of the projection, so a change of either marks an accepted report changed.
        // In Texas it also decides which entries Segment 8's drug overflow carries (D19, 1.10N PR 5a).
        var (incident, context) = DrugCase(FourDrugs);
        var texas = NibrsIncidentReport.Build(incident, context);
        string[] changed = [NibrsReportFingerprint.Property, NibrsReportFingerprint.TexasDrugSeizure];

        var national = NibrsIncidentReport.Build(incident, context with { DrugPriority = NibrsDrugPriorities.National });
        Assert.Equal(changed, NibrsReportFingerprint.ChangedSegments(texas, national));

        incident.SetNibrsDrugPriority(["E", "A"], NibrsTestIncident.Context);
        var chosen = NibrsIncidentReport.Build(incident, context);
        Assert.Equal(changed, NibrsReportFingerprint.ChangedSegments(texas, chosen));
        Assert.Equal(["A", "E", "X"], chosen.Property.Single().Drugs.Select(d => d.DrugType));
        // Once chosen, the agency's order no longer decides the two reported first, and Segment 8 writes the entries it
        // carries after them in code order (D19, the owner's ruling of 9 December 2026), so ranking P before F (Texas's
        // order) or F before P (the national one) reports the same and changes no group.
        var chosenNational = NibrsIncidentReport.Build(incident, context with { DrugPriority = NibrsDrugPriorities.National });
        Assert.Empty(NibrsReportFingerprint.ChangedSegments(chosen, chosenNational));
        Assert.Equal(["F", "P"], chosen.TexasDrugSeizure!.Drugs.Select(d => d.DrugType));
        Assert.Equal(["F", "P"], chosenNational.TexasDrugSeizure!.Drugs.Select(d => d.DrugType));
    }

    [Fact]
    public void A_report_with_drugs_and_x_reads_back_from_its_json_with_the_same_fingerprint()
    {
        var (incident, context) = DrugCase(FourDrugs);
        incident.SetOffensePropertyLoss(incident.Offenses.Single().Id, "1", ["D", "H"], NibrsTestIncident.Context);
        var report = NibrsIncidentReport.Build(incident, context);

        var back = Assert.IsType<NibrsIncidentReport>(NibrsReportJson.TryRead(NibrsReportJson.Serialize(report)));

        Assert.Equal(["1", "6"], back.Property.Select(p => p.LossType));
        Assert.Equal([new NibrsDrugEntry("D", null, null), new NibrsDrugEntry("H", null, null)], back.Property[0].Drugs);
        Assert.Equal(NibrsReportFingerprint.Of(report), NibrsReportFingerprint.Of(back));
    }

    [Fact]
    public void Reports_of_different_kinds_or_versions_name_every_group_of_both()
    {
        // D13: ChangedSegments takes the groups of both reports, so a group the accepted report had and the current one
        // lacks is named as well; here every group differs, since the canonical forms are not comparable.
        var (incident, context) = Assault();
        var report = NibrsIncidentReport.Build(incident, context);
        var (apprehension, classification) = NibrsTestArrest.Classify([NibrsTestArrest.Arrest(NibrsTestArrest.Details(offense: "90C"))]).Single();
        var groupB = NibrsGroupBArrestReport.Build(apprehension, classification, new NibrsArrestCheckContext(null, new DateOnly(2026, 11, 26)));
        string[] incidentGroups =
        [
            NibrsReportFingerprint.Administrative, NibrsReportFingerprint.Offense, NibrsReportFingerprint.Property,
            NibrsReportFingerprint.Victim, NibrsReportFingerprint.Offender, NibrsReportFingerprint.Arrestee,
            NibrsReportFingerprint.TexasFamilyViolence, NibrsReportFingerprint.TexasSexualAssault,
        ];

        Assert.Equal([.. incidentGroups, NibrsReportFingerprint.GroupBArrest], NibrsReportFingerprint.ChangedSegments(report, groupB));
        Assert.Equal([.. incidentGroups, NibrsReportFingerprint.GroupBArrest], NibrsReportFingerprint.ChangedSegments(groupB, report));
        Assert.Equal(incidentGroups, NibrsReportFingerprint.ChangedSegments(report with { Version = 0 }, report));
    }

    private static T RunIn<T>(CultureInfo culture, Func<T> action)
    {
        var (current, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
            CultureInfo.CurrentUICulture = ui;
        }
    }
}

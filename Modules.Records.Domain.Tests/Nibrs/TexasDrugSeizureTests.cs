using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.Submission.SubmissionTestData;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// Texas Segment 8's drug seizure part (roadmap 1.10N PR 5a, D17 and D19): the incident's fields and gardens, labs and
/// precursors with the save's refusals, and the projection's segment with the drug overflow past three seized entries.
/// </summary>
public sealed class TexasDrugSeizureTests
{
    private static readonly DateOnly IncidentDate = new(2026, 6, 15);

    private static readonly TexasDrugSeizure Greenhouses = new()
    {
        MarijuanaFieldType = 4,
        MarijuanaFieldCount = 2,
        P2pLabs = 5,
        Precursors = [new TexasPrecursorChemical(12, "lb"), new TexasPrecursorChemical(500, " GM ")],
    };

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

    // ---------------------------------------------------------------------
    // The save (T-830 to T-839, T-883)
    // ---------------------------------------------------------------------

    public static TheoryData<string, TexasDrugSeizure> Refused => new()
    {
        { "field type 0 (T-830)", new TexasDrugSeizure { MarijuanaFieldType = 0, MarijuanaFieldCount = 1 } },
        { "field type 5 (T-830)", new TexasDrugSeizure { MarijuanaFieldType = 5, MarijuanaFieldCount = 1 } },
        { "field count 0 (T-831)", new TexasDrugSeizure { MarijuanaFieldType = 1, MarijuanaFieldCount = 0 } },
        { "field count 10 (T-831)", new TexasDrugSeizure { MarijuanaFieldType = 1, MarijuanaFieldCount = 10 } },
        { "type without count (T-836)", new TexasDrugSeizure { MarijuanaFieldType = 2 } },
        { "count without type (T-837)", new TexasDrugSeizure { MarijuanaFieldCount = 2 } },
        { "lab count 0 (T-838)", new TexasDrugSeizure { MethamphetamineLabs = 0 } },
        { "lab count 10 (T-839)", new TexasDrugSeizure { OtherLabs = 10 } },
        { "seven precursors", new TexasDrugSeizure { Precursors = [.. new[] { "GM", "KG", "OZ", "LB", "ML", "LT", "FO" }.Select(m => new TexasPrecursorChemical(1, m))] } },
        { "quantity 0 (T-835)", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(0, "GM")] } },
        { "quantity over seven digits (T-832)", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(10_000_000, "GM")] } },
        { "dosage units (T-833)", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(5, "DU")] } },
        { "not reported (T-833)", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(5, "XX")] } },
        { "no measurement (T-834)", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(5, " ")] } },
        { "a measurement twice (T-883)", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(5, "gm"), new TexasPrecursorChemical(7, "GM")] } },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void The_save_refuses_what_segment_8_cannot_hold_and_changes_nothing(string why, TexasDrugSeizure seizure)
    {
        var incident = NibrsTestIncident.Create();
        incident.SetTexasDrugSeizure(Greenhouses, NibrsTestIncident.Context);
        incident.ClearDomainEvents();

        var ex = Assert.Throws<DomainException>(() => incident.SetTexasDrugSeizure(seizure, NibrsTestIncident.Context));

        Assert.True(ex.Code == TexasDrugSeizure.RefusalCode, why);
        Assert.True(Greenhouses.Normalized()!.SameAs(incident.TexasDrugSeizure), why);
        Assert.Empty(incident.DomainEvents);
    }

    [Fact]
    public void A_seizure_is_kept_in_canonical_form_and_raises_one_event_naming_no_value()
    {
        var incident = NibrsTestIncident.Create();
        incident.ClearDomainEvents();

        incident.SetTexasDrugSeizure(Greenhouses, NibrsTestIncident.Context);

        var stored = incident.TexasDrugSeizure!;
        Assert.Equal((4, 2), (stored.MarijuanaFieldType, stored.MarijuanaFieldCount));
        Assert.Equal([null, null, 5, null, null, null], stored.Labs);
        // Trimmed, in capitals, and in the order of DPS's T9 list (GM before LB), whatever order they were entered in.
        Assert.Equal([new TexasPrecursorChemical(500, "GM"), new TexasPrecursorChemical(12, "LB")], stored.Precursors);
        Assert.Equal([1, 2], incident.TexasPrecursors.Select(p => p.LineNumber));

        var e = Assert.IsType<IncidentNibrsSegmentChangedDomainEvent>(Assert.Single(incident.DomainEvents));
        Assert.Equal((IncidentNibrsSegments.TexasDrugSeizure, IncidentNibrsChanges.Added, incident.Id), (e.Segment, e.Change, e.ItemId));
        Assert.Equal("Texas drug seizure (Segment 8)", e.Label);
    }

    [Fact]
    public void The_same_seizure_again_changes_nothing_and_a_new_quantity_keeps_the_measurements_row()
    {
        var incident = NibrsTestIncident.Create();
        incident.SetTexasDrugSeizure(Greenhouses, NibrsTestIncident.Context);
        var gramsRow = incident.TexasPrecursors.Single(p => p.Measurement == "GM").Id;
        incident.ClearDomainEvents();

        // Entered in another order and case: the same data.
        incident.SetTexasDrugSeizure(Greenhouses with { Precursors = [new TexasPrecursorChemical(500, "gm"), new TexasPrecursorChemical(12, "LB")] }, NibrsTestIncident.Context);
        Assert.Empty(incident.DomainEvents);

        incident.SetTexasDrugSeizure(Greenhouses with { Precursors = [new TexasPrecursorChemical(750, "GM"), new TexasPrecursorChemical(3, "GL")] }, NibrsTestIncident.Context);

        Assert.Equal(gramsRow, incident.TexasPrecursors.Single(p => p.Measurement == "GM").Id);
        Assert.Equal([new TexasPrecursorChemical(750, "GM"), new TexasPrecursorChemical(3, "GL")], incident.TexasDrugSeizure!.Precursors);
        Assert.Equal(IncidentNibrsChanges.Updated, Assert.IsType<IncidentNibrsSegmentChangedDomainEvent>(Assert.Single(incident.DomainEvents)).Change);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Null_or_nothing_entered_clears_the_seizure(bool sendNull)
    {
        var incident = NibrsTestIncident.Create();
        incident.SetTexasDrugSeizure(Greenhouses, NibrsTestIncident.Context);
        incident.ClearDomainEvents();

        incident.SetTexasDrugSeizure(sendNull ? null : new TexasDrugSeizure(), NibrsTestIncident.Context);

        Assert.Null(incident.TexasDrugSeizure);
        Assert.Empty(incident.TexasPrecursors);
        Assert.Null(incident.TexasMarijuanaFieldType);
        Assert.Equal(IncidentNibrsChanges.Removed, Assert.IsType<IncidentNibrsSegmentChangedDomainEvent>(Assert.Single(incident.DomainEvents)).Change);

        // Clearing what is already clear is no change.
        incident.ClearDomainEvents();
        incident.SetTexasDrugSeizure(null, NibrsTestIncident.Context);
        Assert.Empty(incident.DomainEvents);
    }

    [Fact]
    public void On_an_opened_incident_it_needs_the_editors_lock_and_is_saved_separately()
    {
        var incident = NibrsTestIncident.Create();
        incident.Open(NibrsTestIncident.Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));

        var ex = Assert.Throws<DomainException>(() => incident.SetTexasDrugSeizure(Greenhouses, NibrsTestIncident.Context));
        Assert.Equal("record.lock.required", ex.Code);

        incident.AcquireLock(NibrsTestIncident.Context, TimeSpan.FromMinutes(10));
        incident.SetTexasDrugSeizure(Greenhouses, NibrsTestIncident.Context);
        Assert.NotNull(incident.TexasDrugSeizure);
        // Its own command, so it does not move the content version the incident's editor began from (1.25 PR 5).
        Assert.True(incident.IsSavedSeparately(nameof(Incident.TexasMarijuanaFieldType)));
        Assert.True(incident.IsSavedSeparately(nameof(Incident.TexasOtherLabs)));
    }

    // ---------------------------------------------------------------------
    // The projection (D17, D19)
    // ---------------------------------------------------------------------

    [Fact]
    public void Past_three_seized_entries_segment_8_carries_the_rest_in_code_order()
    {
        var (incident, context) = DrugCase(FourDrugs);

        var report = NibrsIncidentReport.Build(incident, context);

        // Texas's default order ranks P, A, F, E: A and P are reported beside X, and F and E go to Segment 8, written in code
        // order as the two reported first are (the owner's ruling of 9 December 2026).
        Assert.Equal(["A", "P", "X"], report.Property.Single().Drugs.Select(d => d.DrugType));
        var seizure = Assert.IsType<TexasDrugSeizureSegment>(report.TexasDrugSeizure);
        Assert.Equal([new NibrsDrugEntry("E", 2.125m, "LB"), new NibrsDrugEntry("F", 2m, "FO")], seizure.Drugs);
        Assert.Null(seizure.MarijuanaFieldType);
        Assert.Equal([null, null, null, null, null, null], seizure.Labs);
        Assert.Empty(seizure.Precursors);
        // Drugs only: no family violence indicator applies, so Segment 8's T2 is blank (open question 5).
        Assert.Null(report.TexasFamilyViolence);
    }

    [Fact]
    public void The_incidents_choice_decides_the_two_reported_first_and_so_the_overflow()
    {
        // The specification's example (PR 2b): with A, E chosen, P and F go to Segment 8, in code order.
        var (incident, context) = DrugCase(FourDrugs);
        incident.SetNibrsDrugPriority(["A", "E"], NibrsTestIncident.Context);

        var seizure = NibrsIncidentReport.Build(incident, context).TexasDrugSeizure!;

        Assert.Equal([new NibrsDrugEntry("F", 2m, "FO"), new NibrsDrugEntry("P", 500m, "DU")], seizure.Drugs);
    }

    [Fact]
    public void Reordering_the_agencys_drug_list_around_the_incidents_choice_changes_nothing_reported()
    {
        // The owner's ruling of 9 December 2026 (on #619): with A and E chosen, the agency's order no longer decides what is
        // reported, only which entries Segment 8 carries past sixteen, so moving F before P (the national order) reports the
        // same Segment 8 and marks no accepted report changed.
        var (incident, context) = DrugCase(FourDrugs);
        incident.SetNibrsDrugPriority(["A", "E"], NibrsTestIncident.Context);
        var accepted = NibrsIncidentReport.Build(incident, context);

        var reordered = NibrsIncidentReport.Build(incident, context with { DrugPriority = NibrsDrugPriorities.National });

        Assert.Equal(accepted.TexasDrugSeizure!.Drugs, reordered.TexasDrugSeizure!.Drugs);
        Assert.Empty(NibrsReportFingerprint.ChangedSegments(accepted, reordered));
        Assert.Equal(NibrsReportFingerprint.Of(accepted), NibrsReportFingerprint.Of(reordered));
    }

    [Fact]
    public void Three_entries_or_fewer_and_no_data_report_no_drug_seizure_part()
    {
        var (incident, context) = DrugCase(ThreeDrugs);

        var report = NibrsIncidentReport.Build(incident, context);

        Assert.Null(report.TexasDrugSeizure);
        Assert.DoesNotContain(NibrsReportFingerprint.TexasDrugSeizure, NibrsReportFingerprint.Segments(report).Select(s => s.Segment));
    }

    [Fact]
    public void The_overflow_takes_fourteen_entries_and_leaves_the_rest_to_rms_017()
    {
        // Seventeen drug types, one entry each: two in Segment 3, fourteen in Segment 8, one left out. The agency's order picks
        // the fourteen (U, ranked last, is left out) and they are written in code order.
        var lines = NibrsDrugPriorities.Texas.Select(code => new NibrsPropertyDrugLine(code, 1m, "GM")).ToArray();
        var (incident, context) = DrugCase(lines);

        var seizure = NibrsIncidentReport.Build(incident, context).TexasDrugSeizure!;

        Assert.Equal(NibrsPropertyDrugs.TexasOverflowMax, seizure.Drugs.Count);
        Assert.Equal(NibrsDrugPriorities.Texas.Skip(2).Take(14).Order(StringComparer.Ordinal), seizure.Drugs.Select(d => d.DrugType));
        Assert.DoesNotContain(seizure.Drugs, d => d.DrugType == NibrsCodes.DrugUnknown);

        // Ranking U third carries U instead of E, now the last, still written in code order.
        string[] uThird = ["D", "H", NibrsCodes.DrugUnknown, .. NibrsDrugPriorities.Texas.Where(c => c is not ("D" or "H" or NibrsCodes.DrugUnknown))];
        var withU = NibrsIncidentReport.Build(incident, context with { DrugPriority = uThird }).TexasDrugSeizure!;
        Assert.Equal(uThird.Skip(2).Take(14).Order(StringComparer.Ordinal), withU.Drugs.Select(d => d.DrugType));
        Assert.DoesNotContain(withU.Drugs, d => d.DrugType == NibrsCodes.DrugMarijuana);
    }

    [Fact]
    public void Seizure_data_alone_makes_segment_8_and_nothing_is_reported_outside_texas()
    {
        var (incident, context) = DrugCase(ThreeDrugs);
        incident.SetTexasDrugSeizure(Greenhouses, NibrsTestIncident.Context);

        var texas = NibrsIncidentReport.Build(incident, context).TexasDrugSeizure!;
        var oklahoma = NibrsIncidentReport.Build(incident, context with { State = StateProfile.FromConfigValue("OK"), Ori = "OK0000000" });

        Assert.Empty(texas.Drugs);
        Assert.Equal((4, 2), (texas.MarijuanaFieldType, texas.MarijuanaFieldCount));
        Assert.Equal([null, null, 5, null, null, null], texas.Labs);
        Assert.Equal([new TexasPrecursorChemical(500, "GM"), new TexasPrecursorChemical(12, "LB")], texas.Precursors);
        // Data kept from before a change of state is neither shown nor reported (D17).
        Assert.Null(oklahoma.TexasDrugSeizure);
        Assert.DoesNotContain(NibrsReportFingerprint.TexasDrugSeizure, NibrsReportFingerprint.Segments(oklahoma).Select(s => s.Segment));
    }

    [Fact]
    public void While_the_property_is_not_loaded_there_is_no_overflow()
    {
        var (incident, context) = DrugCase(FourDrugs);

        Assert.Null(NibrsIncidentReport.Build(incident, context with { Property = null }).TexasDrugSeizure);
    }

    [Fact]
    public void Entering_seizure_data_changes_only_the_drug_seizure_group_which_the_accepted_report_lacked()
    {
        var (incident, context) = DrugCase(ThreeDrugs);
        var accepted = NibrsIncidentReport.Build(incident, context);

        incident.SetTexasDrugSeizure(Greenhouses, NibrsTestIncident.Context);
        var now = NibrsIncidentReport.Build(incident, context);

        Assert.Equal([NibrsReportFingerprint.TexasDrugSeizure], NibrsReportFingerprint.ChangedSegments(accepted, now));
        Assert.Equal([NibrsReportFingerprint.TexasDrugSeizure], NibrsReportFingerprint.ChangedSegments(now, accepted));
        Assert.NotEqual(NibrsReportFingerprint.Of(accepted), NibrsReportFingerprint.Of(now));
    }

    public static TheoryData<string, TexasDrugSeizure> EachField => new()
    {
        { "T4", Greenhouses with { MarijuanaFieldType = 3 } },
        { "T5", Greenhouses with { MarijuanaFieldCount = 3 } },
        { "T6 meth", Greenhouses with { MethamphetamineLabs = 1 } },
        { "T6 amphetamine", Greenhouses with { AmphetamineLabs = 1 } },
        { "T6 P2P", Greenhouses with { P2pLabs = 4 } },
        { "T6 PCP", Greenhouses with { PcpLabs = 1 } },
        { "T6 crack", Greenhouses with { CrackCocaineLabs = 1 } },
        { "T6 other", Greenhouses with { OtherLabs = 1 } },
        { "T8", Greenhouses with { Precursors = [new TexasPrecursorChemical(13, "LB"), new TexasPrecursorChemical(500, "GM")] } },
        { "T9", Greenhouses with { Precursors = [new TexasPrecursorChemical(12, "KG"), new TexasPrecursorChemical(500, "GM")] } },
    };

    [Theory]
    [MemberData(nameof(EachField))]
    public void Each_field_changes_the_drug_seizure_group(string field, TexasDrugSeizure changed)
    {
        var (incident, context) = DrugCase(ThreeDrugs);
        incident.SetTexasDrugSeizure(Greenhouses, NibrsTestIncident.Context);
        var before = NibrsIncidentReport.Build(incident, context);

        incident.SetTexasDrugSeizure(changed, NibrsTestIncident.Context);

        Assert.True(
            NibrsReportFingerprint.ChangedSegments(before, NibrsIncidentReport.Build(incident, context)).SequenceEqual([NibrsReportFingerprint.TexasDrugSeizure]),
            field);
    }

    [Fact]
    public void A_report_with_a_drug_seizure_reads_back_from_its_json_with_the_same_fingerprint()
    {
        var (incident, context) = DrugCase(FourDrugs);
        incident.SetTexasDrugSeizure(Greenhouses, NibrsTestIncident.Context);
        var report = NibrsIncidentReport.Build(incident, context);

        var back = Assert.IsType<NibrsIncidentReport>(NibrsReportJson.TryRead(NibrsReportJson.Serialize(report)));

        Assert.Equal(report.TexasDrugSeizure!.Drugs, back.TexasDrugSeizure!.Drugs);
        Assert.Equal(report.TexasDrugSeizure.Precursors, back.TexasDrugSeizure.Precursors);
        Assert.Equal(NibrsReportFingerprint.Of(report), NibrsReportFingerprint.Of(back));
    }

    // ---------------------------------------------------------------------
    // The flat file (1.15 D25): written by the Texas file since 1.15 PR 7, refused by the FBI's
    // ---------------------------------------------------------------------

    [Fact]
    public void A_report_with_a_drug_seizure_is_written_by_the_Texas_file_and_refused_by_the_FBI_file()
    {
        var seizure = new TexasDrugSeizureSegment([], 1, 1, [null, null, null, null, null, null], []);

        var segment8 = Texas.Lines(NibrsFileEntry.First(TexasAssault() with { TexasDrugSeizure = seizure })).Single(l => l[4] == '8');
        var values = NibrsSegmentLayouts.TexasSegment8.Layout.Read(segment8);
        Assert.Equal(("Y", "1", "1"), (values[NibrsSegmentLayouts.TexasSegment8.FamilyViolence],
            values[NibrsSegmentLayouts.TexasSegment8.MarijuanaFieldType], values[NibrsSegmentLayouts.TexasSegment8.MarijuanaFieldCount]));
        // The FBI's file carries no Texas segment: the same refusal as for Segment 8's family violence indicator.
        var texasSegment = Assert.Single(Fbi.Refusals(NibrsFileEntry.First(Assault() with { TexasFamilyViolence = new TexasFamilyViolenceSegment("Y") })));
        Assert.Equal(texasSegment, Assert.Single(Fbi.Refusals(NibrsFileEntry.First(Assault() with { TexasDrugSeizure = seizure }))));
    }
}

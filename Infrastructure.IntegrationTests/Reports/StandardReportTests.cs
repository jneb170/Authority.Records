using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using M = Modules.Records.Application.Reports.Measures.ReportMeasures;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// The measure catalog and the internal standard reports (roadmap 1.21 PR 4, <c>Documents/specs/1.21-reports.md</c>, D1,
/// D7 to D11, D14 to D21) through the real pipeline on SQLite, over a fixture agency whose figures can be counted by
/// hand: the records are real (visibility is the lists' own rule, D10), and their fact rows are written here so each
/// figure is known. Every figure is checked with its drill-down, which lists exactly the rows it counted (D19).
/// </summary>
public sealed partial class StandardReportTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    // A sergeant who also supervises cases: the default role set (1.3 PR 6) moved case supervision to the investigations
    // supervisor, and the two together hold what the patrol supervisor held before.
    private static readonly IReadOnlySet<string> Supervisor =
        RolePermissions.For(RoleNames.Supervisor).Union(RolePermissions.For(RoleNames.InvestigationsSupervisor)).ToHashSet(StringComparer.Ordinal);
    private static readonly DateOnly March1 = new(2026, 3, 1);
    private static readonly DateOnly April30 = new(2026, 4, 30);

    // ---------------------------------------------------------------------------------------------
    // Offenses by period and area (D18)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Offenses_by_category_and_month_count_what_each_reader_may_open_and_drill_down_to_the_same_rows()
    {
        var f = await FixtureAsync();

        ActWith(Officer);
        var officer = await RunAsync(StandardReports.Offenses, Spring with { Comparison = ReportComparison.SamePeriodLastYear });
        Assert.Equal(["202603", "202604", "total"], officer.Columns.Select(c => c.Key));
        Assert.Equal("March 2026", officer.Columns[0].Label);
        Assert.Equal([1m, 1m, 2m], Values(officer, NibrsOffenseGroups.Violent));
        Assert.Equal([1m, 0m, 1m], Values(officer, NibrsOffenseGroups.Property));
        // The juvenile-restricted incident's simple assault is not counted for a reader who may not open it (D10).
        Assert.Equal([1m, 0m, 1m], Values(officer, NibrsOffenseGroups.Other));
        Assert.Equal([3m, 1m, 4m], officer.Total!.Cells.Select(c => c.Value));
        // The same months last year: one larceny in March 2025; under 10, so no percent change (D4).
        var property = Row(officer, NibrsOffenseGroups.Property).Cells;
        Assert.Equal(new ReportComparisonValue(1m, null), property[0].SamePeriodLastYear);
        Assert.Equal(new ReportComparisonValue(1m, null), property[2].SamePeriodLastYear);
        Assert.Null(property[0].PriorPeriod);
        Assert.Contains(ReportLabels.InternalLine, officer.Metadata.Captions);
        Assert.Equal(StandardReports.Offenses, officer.Metadata.DefinitionKey);
        // The period's records, each once: I1, I2 and I3 (last year's larceny is a comparison, not counted here).
        Assert.Equal(3, officer.Metadata.RecordsCounted);
        // The aggravated assault's incident has no known occurrence; the burglary's is waiting for review again (D2, D3).
        Assert.Equal(1, officer.Metadata.DateEstimated);
        Assert.Equal(1, officer.Metadata.WaitingForReview);
        Assert.False(officer.Metadata.Provisional);

        // The total row, by the key the result gives it, and a month's cell, whose days the drill-down names.
        var total = await DrillAsync(StandardReports.Offenses, Spring, M.Offenses, officer.Total!.Key, "202604");
        Assert.Equal([f.I3], total.Items.Select(i => i.RecordId));
        Assert.Equal((new DateOnly(2026, 4, 1), April30), (total.From, total.To));

        var violent = await DrillAsync(StandardReports.Offenses, Spring, M.Offenses, NibrsOffenseGroups.Violent, null);
        Assert.Equal(2, violent.TotalCount);
        Assert.Equal([f.I1, f.I3], violent.Items.Select(i => i.RecordId));
        Assert.Equal(["120 Robbery", "13A Aggravated Assault"], violent.Items.Select(i => i.Detail));
        Assert.Equal(f.Number1, violent.Items[0].Number);
        var lastYear = await DrillAsync(StandardReports.Offenses, Spring with { Comparison = ReportComparison.SamePeriodLastYear },
            M.Offenses, NibrsOffenseGroups.Property, "202603", ReportCellPeriod.SamePeriodLastYear);
        Assert.Equal([f.I4], lastYear.Items.Select(i => i.RecordId));
        Assert.Equal(new DateOnly(2025, 3, 1), lastYear.From);

        // A holder of restricted.juvenile counts it, and the drill-down agrees.
        ActWith(Supervisor);
        var holder = await RunAsync(StandardReports.Offenses, Spring);
        Assert.Equal([2m, 0m, 2m], Values(holder, NibrsOffenseGroups.Other));
        Assert.Equal(5m, holder.Total!.Cells[^1].Value);
        var other = await DrillAsync(StandardReports.Offenses, Spring, M.Offenses, NibrsOffenseGroups.Other, ReportTable.TotalColumn);
        Assert.Equal(new[] { f.I5, f.I1 }, other.Items.Select(i => i.RecordId));
    }

    [Fact]
    public async Task The_entered_date_places_offenses_by_when_they_were_entered()
    {
        await FixtureAsync();
        ActWith(Officer);
        var april = new ReportParameters { From = new DateOnly(2026, 4, 1), To = April30, Columns = ReportDimensions.None };

        // Occurred in April: the aggravated assault. Entered in April: it and the burglary of 31 March, entered on 2 April.
        Assert.Equal(1m, (await RunAsync(StandardReports.Offenses, april)).Total!.Cells.Single().Value);
        var entered = await RunAsync(StandardReports.Offenses, april with { DateBasis = ReportDateBasis.Entered });
        Assert.Equal(2m, entered.Total!.Cells.Single().Value);
        Assert.Equal(ReportDateBasis.Entered, entered.Metadata.DateBasis);
        // Dated by the entered date, nothing is estimated.
        Assert.Equal(0, entered.Metadata.DateEstimated);
        // The counting note names the date the run used (D1), not the measure's default.
        var note = entered.Metadata.HowCounted.Single(n => n.Measure == ReportMeasures.Offenses).Text;
        Assert.Contains("Dated by the date the incident was entered", note);
        Assert.DoesNotContain("occurred", note);
        Assert.Contains("Dated by when the offense occurred",
            (await RunAsync(StandardReports.Offenses, april)).Metadata.HowCounted.Single(n => n.Measure == ReportMeasures.Offenses).Text);
    }

    [Fact]
    public async Task Offense_rows_by_code_leave_out_unfounded_offenses_and_another_agencys_records()
    {
        await FixtureAsync();
        ActWith(Officer);
        var result = await RunAsync(StandardReports.Offenses, Spring with { Rows = ReportDimensions.Code, Columns = ReportDimensions.None });

        // 11A on the third incident is unfounded (D2); the second agency's robbery is never counted.
        Assert.Equal(["120", "13A", "13B", "220"], result.Rows.Select(r => r.Key));
        Assert.All(result.Rows, r => Assert.Equal(1m, r.Cells.Single().Value));
        Assert.Equal(4m, result.Total!.Cells.Single().Value);
    }

    [Fact]
    public async Task Victims_the_nibrs_convention_and_distinct_incidents_count_their_own_units()
    {
        var f = await FixtureAsync();
        ActWith(Officer);
        var byCategory = Spring with { Columns = ReportDimensions.None };

        var victims = await RunAsync(StandardReports.Offenses, byCategory with { Measure = M.Victims });
        Assert.Equal([2m, 0m, 1m], victims.Rows.Select(r => r.Cells.Single().Value));
        Assert.Equal(3m, victims.Total!.Cells.Single().Value);

        // Crimes against persons by victim (the assault with no victim segment counts none), the rest by offense.
        var convention = await RunAsync(StandardReports.Offenses, byCategory with { Measure = M.OffensesNibrsConvention });
        Assert.Equal([1m, 1m, 1m], convention.Rows.Select(r => r.Cells.Single().Value));

        var incidents = await RunAsync(StandardReports.Offenses, byCategory with { Measure = M.IncidentsDistinct });
        Assert.Equal([2m, 1m, 1m], incidents.Rows.Select(r => r.Cells.Single().Value));
        // The robbery and assault incident is in two rows, once in the total.
        Assert.Equal(3m, incidents.Total!.Cells.Single().Value);
        Assert.True(incidents.Metadata.RowsOverlap);
        var drill = await DrillAsync(StandardReports.Offenses, byCategory with { Measure = M.IncidentsDistinct }, M.IncidentsDistinct, null, null);
        Assert.Equal(3, drill.TotalCount);
        Assert.Equal(2, drill.Items.Single(i => i.RecordId == f.I1).Counted);

        var split = await RunAsync(StandardReports.Offenses, byCategory with { Split = ReportDimensions.AttemptedCompleted });
        Assert.Equal([M.OffensesCompleted, M.OffensesAttempted], split.Measures.Select(m => m.Key));
        Assert.Equal([0m, 1m], Row(split, NibrsOffenseGroups.Property).Cells.Select(c => c.Value));
    }

    [Fact]
    public async Task Family_violence_rows_hold_only_crimes_against_persons_and_robberies_of_a_family_violence_incident()
    {
        await FixtureAsync();
        ActWith(Officer);
        var throughJune = Spring with { To = new DateOnly(2026, 6, 30), Rows = ReportDimensions.FamilyViolence, Columns = ReportDimensions.None };
        var result = await RunAsync(StandardReports.Offenses, throughJune);

        // The first incident is family violence: its robbery and its assault count. So is June's assault, on a family
        // violence incident whose vandalism is not a crime against a person: that counts as not family violence (Review,
        // PR 3, item 19). The burglary and the aggravated assault of other incidents do not.
        Assert.Equal([3m, 3m], result.Rows.Select(r => r.Cells.Single().Value));
        Assert.Contains(result.Metadata.Captions, c => c.Contains("Texas NIBRS addendum", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Area_columns_sum_to_the_total_with_a_no_location_column_and_need_location_read()
    {
        await FixtureAsync();
        ActWith(Officer);
        var result = await RunAsync(StandardReports.Offenses, Spring with { Columns = ReportDimensions.Zip });

        Assert.Equal(["78701", "78702", ReportLabels.NoLocation, ReportTable.TotalColumn], result.Columns.Select(c => c.Key));
        Assert.Equal("No location", result.Columns[2].Label);
        Assert.Equal([2m, 1m, 1m, 4m], result.Total!.Cells.Select(c => c.Value));

        ActWith(Without(Officer, Permissions.LocationRead));
        var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() =>
            RunAsync(StandardReports.Offenses, Spring with { Columns = ReportDimensions.Zip }));
        Assert.Equal(Permissions.LocationRead, refused.Permission);
        await Assert.ThrowsAsync<ReportNeedsPermissionException>(() =>
            RunAsync(StandardReports.Offenses, Spring with { Areas = ["78701"] }));
        // Without areas the report still runs, with agency totals.
        Assert.Equal(4m, (await RunAsync(StandardReports.Offenses, Spring)).Total!.Cells[^1].Value);
    }

    [Fact]
    public async Task Filters_narrow_by_area_and_code()
    {
        await FixtureAsync();
        ActWith(Officer);

        var area = await RunAsync(StandardReports.Offenses, Spring with { Columns = ReportDimensions.None, Areas = ["78701-1234"] });
        Assert.Equal(2m, area.Total!.Cells.Single().Value);
        var codes = await RunAsync(StandardReports.Offenses, Spring with { Columns = ReportDimensions.None, Codes = ["220", "13a"] });
        Assert.Equal(2m, codes.Total!.Cells.Single().Value);
    }

    [Fact]
    public async Task An_area_filter_finds_a_record_only_through_a_location_the_reader_may_read()
    {
        var f = await FixtureAsync();
        ActWith(Officer);
        Guid central;
        await using (var db = CreateDb())
        {
            central = (await db.IncidentFacts.Where(x => x.IncidentId == f.I1).Select(x => x.LocationId).SingleAsync())!.Value;
            // The arrest of 5 March was made there too, so the arrest rows' filter is checked as well as the offenses'.
            await db.ArrestFacts.Where(a => a.ArrestId == f.A1).ExecuteUpdateAsync(set => set
                .SetProperty(a => a.LocationId, (Guid?)central).SetProperty(a => a.AreaZip, "78701").SetProperty(a => a.AreaCity, "AUSTIN"));
        }
        var inArea = Spring with { Columns = ReportDimensions.None, Areas = ["78701"] };
        var inCity = Spring with { Columns = ReportDimensions.None, Areas = ["Austin"] };
        Assert.Equal(2m, (await RunAsync(StandardReports.Offenses, inArea)).Total!.Cells.Single().Value);
        Assert.Equal(1m, (await RunAsync(StandardReports.ArrestsByCharge, inArea)).Total!.Cells.Single().Value);
        // By city: the two offenses there and the burglary at the other Austin location.
        Assert.Equal(3m, (await RunAsync(StandardReports.Offenses, inCity)).Total!.Cells.Single().Value);

        // The location is deleted (directly, so its facts keep the area copied from it). Its records still count, under
        // "Location not readable", but its ZIP code no longer finds them: no filter reveals the area the rows hide.
        await using (var db = CreateDb())
        {
            var location = await db.Locations.SingleAsync(l => l.Id == central);
            db.Entry(location).Property(l => l.IsDeleted).CurrentValue = true;
            await db.SaveChangesAsync();
        }
        var byZip = await RunAsync(StandardReports.Offenses, Spring with { Columns = ReportDimensions.Zip });
        Assert.Contains(byZip.Columns, c => c.Key == ReportLabels.UnreadableLocation);
        Assert.Equal(4m, byZip.Total!.Cells[^1].Value);
        Assert.Equal(0m, (await RunAsync(StandardReports.Offenses, inArea)).Total!.Cells.Single().Value);
        Assert.Equal(0m, (await RunAsync(StandardReports.ArrestsByCharge, inArea)).Total!.Cells.Single().Value);
        Assert.Equal(1m, (await RunAsync(StandardReports.Offenses, inCity)).Total!.Cells.Single().Value);
        Assert.Equal(0m, (await RunAsync(StandardReports.ArrestsByCharge, inCity)).Total!.Cells.Single().Value);
    }

    // ---------------------------------------------------------------------------------------------
    // Arrests by charge (D8, D11)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Arrests_count_once_under_the_most_serious_charge_and_persons_once()
    {
        var f = await FixtureAsync();
        ActWith(Officer);
        var byCharge = Spring with { Columns = ReportDimensions.None };

        var arrests = await RunAsync(StandardReports.ArrestsByCharge, byCharge);
        Assert.Equal([f.ChargeRobbery.ToString("D"), ReportLabels.NotRecorded], arrests.Rows.Select(r => r.Key));
        Assert.Equal("ROBBERY (29.02)", arrests.Rows[0].Label);
        Assert.Equal("Most serious charge not decided", arrests.Rows[1].Label);
        Assert.Equal([2m, 1m], arrests.Rows.Select(r => r.Cells.Single().Value));
        Assert.Equal(3m, arrests.Total!.Cells.Single().Value);

        var persons = await RunAsync(StandardReports.ArrestsByCharge, byCharge with { Measure = M.Arrestees });
        Assert.Equal([2m, 1m], persons.Rows.Select(r => r.Cells.Single().Value));
        Assert.Equal(2m, persons.Total!.Cells.Single().Value);
        Assert.Contains(persons.Metadata.Captions, c => c.StartsWith("1 of the arrests counted have no linked name", StringComparison.Ordinal));
        var drill = await DrillAsync(StandardReports.ArrestsByCharge, byCharge with { Measure = M.Arrestees }, M.Arrestees, null, null);
        Assert.Equal(2, drill.TotalCount);
        Assert.Equal([2, 1], drill.Items.Select(i => i.Counted));

        var charges = await RunAsync(StandardReports.ArrestsByCharge, byCharge with { Measure = M.ArrestCharges });
        Assert.Equal(3m, charges.Total!.Cells.Single().Value);
        Assert.Contains("An arrest with three charges counts three times.", charges.Metadata.Captions);
    }

    [Fact]
    public async Task The_juvenile_split_needs_restricted_juvenile()
    {
        await FixtureAsync();
        var throughMay = Spring with { To = new DateOnly(2026, 5, 31), Columns = ReportDimensions.None, Split = ReportDimensions.JuvenileAdult };

        ActWith(Officer);
        var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => RunAsync(StandardReports.ArrestsByCharge, throughMay));
        Assert.Equal(Permissions.RestrictedJuvenile, refused.Permission);

        ActWith(Supervisor);
        var split = await RunAsync(StandardReports.ArrestsByCharge, throughMay);
        Assert.Equal([M.ArrestsAdult, M.ArrestsJuvenile], split.Measures.Select(m => m.Key));
        Assert.Equal([3m, 1m], split.Total!.Cells.Select(c => c.Value));
    }

    // ---------------------------------------------------------------------------------------------
    // Citations by officer (D16)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Citations_by_officer_key_one_badge_as_one_row_sorted_by_name_with_the_caption()
    {
        await FixtureAsync();
        ActWith(Officer);
        var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => RunAsync(StandardReports.CitationsByOfficer, Spring));
        Assert.Equal(Permissions.ReportsOfficer, refused.Permission);

        ActWith(Supervisor);
        var result = await RunAsync(StandardReports.CitationsByOfficer, Spring with { Columns = ReportDimensions.None });
        Assert.Equal(["badge:1234", ReportLabels.NotRecorded], result.Rows.Select(r => r.Key));
        // Two typed names, one badge: one row, labelled as the latest citation prints the officer.
        Assert.Equal("JOHN SMITH (1234)", result.Rows[0].Label);
        Assert.Equal("Not recorded", result.Rows[1].Label);
        Assert.Equal([2m, 3m], result.Rows[0].Cells.Select(c => c.Value));
        Assert.Equal([1m, 0m], result.Rows[1].Cells.Select(c => c.Value));
        Assert.Contains("Citation counts are not a quota or a measure of officer performance.", result.Metadata.Captions);
        Assert.Contains(result.Metadata.Captions, c => c.Contains("720.002", StringComparison.Ordinal));

        ActWith(null); // the administrator changes the agency's state
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "CA"));
        ActWith(Supervisor);
        var elsewhere = await RunAsync(StandardReports.CitationsByOfficer, Spring with { Columns = ReportDimensions.None });
        Assert.DoesNotContain(elsewhere.Metadata.Captions, c => c.Contains("Texas", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------------------------------------
    // Case workload and aging (D9, D17)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Case_workload_counts_open_cases_by_status_and_age_and_summarises_them()
    {
        var f = await FixtureAsync();
        ActWith(Officer);
        var recent = new ReportParameters { Relative = ReportRelativePeriod.Last28Days };

        var status = await RunAsync(StandardReports.CaseWorkload, recent);
        Assert.Equal([nameof(CaseStatus.Unassigned), nameof(CaseStatus.Active), nameof(CaseStatus.PendingLab), nameof(CaseStatus.PendingWarrant),
            nameof(CaseStatus.PendingProsecution), ReportTable.TotalColumn], status.Columns.Select(c => c.Key));
        // Suspended and closed cases are not open (D9).
        Assert.Equal([1m, 3m, 0m, 0m, 0m, 4m], status.Total!.Cells.Select(c => c.Value));
        Assert.Equal(["Patrol", "No unit assigned"], status.Rows.Select(r => r.Label));

        var age = await RunAsync(StandardReports.CaseWorkload, recent with { Columns = ReportDimensions.AgeBand });
        Assert.Equal([2m, 2m, 0m, 0m, 0m, 4m], age.Total!.Cells.Select(c => c.Value));

        var summary = await RunAsync(StandardReports.CaseWorkload, recent with { Columns = ReportDimensions.Summary });
        decimal? Figure(string measure) => summary.Total!.Cells.Single(c => c.Measure == measure).Value;
        Assert.Equal(4m, Figure(M.CasesOpen));
        // Only the case quiet for 45 days since its assignment: not the unassigned one, nor the one handed over
        // yesterday after a quiet spell (the Cases list's Stalled queue).
        Assert.Equal(1m, Figure(M.CasesStalled));
        var stalled = await DrillAsync(StandardReports.CaseWorkload, recent with { Columns = ReportDimensions.Summary }, M.CasesStalled, null, null);
        Assert.Equal([45m], stalled.Items.Select(i => i.Value));
        Assert.Equal(25m, Figure(M.CasesAge));
        Assert.Equal(1m, Figure(M.CasesSuspended));
        Assert.Equal(5m, Figure(M.CasesSuspendedAge));
        Assert.Equal(1m, Figure(M.CasesOpened));
        Assert.Equal(1m, Figure(M.CasesClosed));
        Assert.Equal(2m, Figure(M.CasesFirstActivity));
        Assert.Equal(1m, Figure(M.CasesFirstActivityNone));
        var ages = await DrillAsync(StandardReports.CaseWorkload, recent with { Columns = ReportDimensions.Summary }, M.CasesAge, null, null);
        Assert.Equal([1m, 10m, 40m, 45m], ages.Items.Select(i => i.Value).Order());
        // A figure at the time of the run has no comparison to drill into.
        await Assert.ThrowsAsync<ReportCellNotFoundException>(() => DrillAsync(StandardReports.CaseWorkload,
            recent with { Columns = ReportDimensions.Summary, Comparison = ReportComparison.Both }, M.CasesOpen, null, null, ReportCellPeriod.PriorPeriod));

        var closed = await RunAsync(StandardReports.CaseWorkload, recent with { Columns = ReportDimensions.Disposition });
        Assert.Equal(1m, closed.Total!.Cells.Single(c => c.Column == CaseDispositions.ClearedByArrest).Value);

        // Investigators are officer-level figures (D17).
        var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() =>
            RunAsync(StandardReports.CaseWorkload, recent with { Rows = ReportDimensions.Investigator }));
        Assert.Equal(Permissions.ReportsOfficer, refused.Permission);
        ActWith(Supervisor);
        var investigators = await RunAsync(StandardReports.CaseWorkload, recent with { Rows = ReportDimensions.Investigator });
        Assert.Equal(["Det. Rivera", "No investigator assigned"], investigators.Rows.Select(r => r.Label));
        Assert.Contains(investigators.Metadata.Captions, c => c.StartsWith("Caseload is not comparable", StringComparison.Ordinal));
        _ = f;
    }

    // ---------------------------------------------------------------------------------------------
    // Clearance (D7, D11)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Clearance_shows_arrest_and_exceptional_apart_with_both_rates()
    {
        var f = await FixtureAsync();
        ActWith(Supervisor);
        var throughMay = Spring with { To = new DateOnly(2026, 5, 31) };
        var result = await RunAsync(StandardReports.Clearance, throughMay);
        decimal? Total(string measure) => result.Total!.Cells.Single(c => c.Measure == measure).Value;

        Assert.Equal(4m + 1m, Total(M.Offenses)); // the holder also counts the juvenile-restricted assault
        Assert.Equal(2m, Total(M.ClearancesByArrest));
        Assert.Equal(1m, Total(M.ClearancesExceptional));
        Assert.Equal(3m, Total(M.Clearances));
        Assert.Equal(0.6m, Total(M.ClearancesRate));
        Assert.Equal(3m, Total(M.ClearancesCohort));
        Assert.Equal(0.6m, Total(M.ClearancesCohortRate));
        // The arrest that cleared the first incident was of a 15-year-old (the FBI's under-18 convention).
        Assert.Equal(2m, Total(M.ClearancesJuvenile));

        // A rate's drill-down lists its two sides apart (D1).
        var numerator = await DrillAsync(StandardReports.Clearance, throughMay, M.ClearancesRate, null, null, part: ReportCellPart.Numerator);
        var denominator = await DrillAsync(StandardReports.Clearance, throughMay, M.ClearancesRate, null, null, part: ReportCellPart.Denominator);
        Assert.Equal(3, numerator.TotalCount);
        Assert.Equal(5, denominator.TotalCount);
        Assert.Equal(M.Clearances, numerator.Measure);

        // In the spring alone: the arrest in May clears nothing yet; the cohort counts it, by the date of the report.
        var spring = await RunAsync(StandardReports.Clearance, Spring);
        Assert.Equal(1, spring.Metadata.DateEstimated);
        Assert.Equal(1, spring.Metadata.WaitingForReview);
        Assert.Equal(0m, spring.Total!.Cells.Single(c => c.Measure == M.ClearancesByArrest).Value);
        Assert.Equal(3m, spring.Total!.Cells.Single(c => c.Measure == M.ClearancesCohort).Value);
        _ = f;
    }

    [Fact]
    public async Task Clearance_through_an_arrest_the_reader_cannot_open_is_no_clearance_and_withheld_without_both_reads()
    {
        await FixtureAsync();
        var throughMay = Spring with { To = new DateOnly(2026, 5, 31) };

        // The arrest is juvenile-restricted: for an officer the incident is not cleared by arrest (D7).
        ActWith(Officer);
        var officer = await RunAsync(StandardReports.Clearance, throughMay);
        Assert.Equal(0m, officer.Total!.Cells.Single(c => c.Measure == M.ClearancesByArrest).Value);
        Assert.Equal(1m, officer.Total!.Cells.Single(c => c.Measure == M.ClearancesCohort).Value);
        Assert.DoesNotContain(officer.Measures, m => m.Key == M.ClearancesJuvenile);
        Assert.Contains(officer.Metadata.NotIncluded, n => n.Reason.Contains(Permissions.RestrictedJuvenile, StringComparison.Ordinal));

        // Without citation.read, clearance by arrest, the totals and the rates are withheld; exceptional is shown (D11).
        ActWith(Without(Officer, Permissions.CitationRead));
        var withheld = await RunAsync(StandardReports.Clearance, throughMay);
        Assert.Equal([M.Offenses, M.ClearancesExceptional], withheld.Measures.Select(m => m.Key));
        Assert.Contains(withheld.Metadata.NotIncluded, n => n.Reason.Contains(Permissions.CitationRead, StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------------------------------------
    // Readiness, limits, the cell's own checks
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Before_the_first_fill_every_report_answers_that_the_figures_are_being_prepared()
    {
        await FixtureAsync(complete: false);
        ActWith(Supervisor);

        await Assert.ThrowsAsync<ReportFactsBuildingException>(() => RunAsync(StandardReports.Offenses, Spring));
        await Assert.ThrowsAsync<ReportFactsBuildingException>(() => Send(new GetAnalyticsSummaryQuery()));
        await Assert.ThrowsAsync<ReportFactsBuildingException>(() => Send(new GetDailyActivityQuery(March1)));
        await Assert.ThrowsAsync<ReportFactsBuildingException>(() => Send(new GetAnalyticsMapQuery()));
    }

    [Fact]
    public async Task A_result_over_the_cell_limit_is_refused_not_cut_short()
    {
        await FixtureAsync();
        ActWith(Officer);
        var refused = await Assert.ThrowsAsync<ReportTooLargeException>(() => RunAsync(StandardReports.Offenses, new ReportParameters
        {
            From = new DateOnly(2018, 1, 1), To = new DateOnly(2026, 12, 31), Rows = ReportDimensions.Code, Grouping = ReportPeriodGrouping.Day,
        }));
        Assert.Equal(ReportTooLargeException.ErrorCode, refused.Code);
    }

    [Fact]
    public async Task A_cell_the_result_does_not_have_is_not_found()
    {
        await FixtureAsync();
        ActWith(Officer);
        await Assert.ThrowsAsync<ReportCellNotFoundException>(() => DrillAsync(StandardReports.Offenses, Spring, M.Victims, null, null));
        await Assert.ThrowsAsync<ReportCellNotFoundException>(() => DrillAsync(StandardReports.Offenses, Spring, M.Offenses, "no-such-row", null));
        await Assert.ThrowsAsync<ReportCellNotFoundException>(() =>
            DrillAsync(StandardReports.Offenses, Spring, M.Offenses, null, null, ReportCellPeriod.PriorPeriod));
    }

    [Fact]
    public async Task The_catalog_lists_only_what_the_reader_may_run()
    {
        await FixtureAsync();
        ActWith(Officer);
        var officer = await Send(new GetReportCatalogQuery());
        Assert.DoesNotContain(officer.Standard, r => r.Key == StandardReports.CitationsByOfficer);
        Assert.DoesNotContain(officer.Standard.Single(r => r.Key == StandardReports.CaseWorkload).Rows, c => c.Key == ReportDimensions.Investigator);
        Assert.Empty(officer.Standard.Single(r => r.Key == StandardReports.ArrestsByCharge).Splits);
        Assert.Equal(M.All.Count, officer.Measures.Count);

        ActWith(Without(Officer, Permissions.ArrestRead));
        Assert.DoesNotContain((await Send(new GetReportCatalogQuery())).Standard, r => r.Key == StandardReports.ArrestsByCharge);

        ActWith(Supervisor);
        var supervisor = await Send(new GetReportCatalogQuery());
        Assert.Contains(supervisor.Standard, r => r.Key == StandardReports.CitationsByOfficer);
    }

    // ---------------------------------------------------------------------------------------------
    // Daily activity (D15), the analytics tiles and map (D20, D21)
    // ---------------------------------------------------------------------------------------------

    /// <summary>Roadmap 1.12: a place named for a protected victim is shown without that name, as its own screen shows it.</summary>
    [Fact]
    public async Task Daily_activity_shows_no_place_by_the_name_of_a_protected_victim()
    {
        var f = await FixtureAsync();
        ActWith(new HashSet<string>(Permissions.Agency));
        var victim = await CreateNameAsync("Quellinger", "Alma", new DateTime(1980, 6, 1));
        var home = await CreateLocationAsync("Harborview", "Austin");
        await using (var db = CreateDb())
        {
            await db.Locations.Where(l => l.Id == home).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.CommonPlaceName, "Quellinger residence").SetProperty(l => l.Address, "Quellinger residence, 12 Harborview, Austin"));
            await db.Incidents.Where(i => i.Id == f.I1).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, home));
            await db.IncidentFacts.Where(i => i.IncidentId == f.I1).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, home));
        }
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, f.I1, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        async Task<string?> AddressAsync() => Assert.Single((await Send(new GetDailyActivityQuery(new DateOnly(2026, 3, 16)))).Incidents!).Address;

        Assert.Equal("Quellinger residence, 12 Harborview, Austin", await AddressAsync());
        ActWith(Officer);
        Assert.Equal("12 Harborview, Austin", await AddressAsync());
    }

    [Fact]
    public async Task Daily_activity_lists_what_was_approved_arrested_and_issued_that_day_and_the_drafts_waiting()
    {
        var f = await FixtureAsync();
        ActWith(Officer);

        var day = await Send(new GetDailyActivityQuery(new DateOnly(2026, 3, 16)));
        var incident = Assert.Single(day.Incidents!);
        Assert.Equal(f.I1, incident.IncidentId);
        Assert.Equal(["120 Robbery", "13B Simple Assault"], incident.Offenses);
        Assert.Equal("Patrol", incident.OwningUnit);
        Assert.NotNull(incident.Address);
        Assert.Empty(day.Arrests!);
        Assert.True(day.Drafts!.NotSubmitted >= 1);
        Assert.Contains(day.GetAuditSubjects(), s => s.RecordId == f.I1);

        var arrests = await Send(new GetDailyActivityQuery(new DateOnly(2026, 3, 5)));
        var arrest = Assert.Single(arrests.Arrests!);
        Assert.Equal("ROBBERY", arrest.MostSeriousCharge);
        Assert.False(arrest.Juvenile);

        // Each section only for a reader of its type.
        ActWith(Without(Officer, Permissions.ArrestRead));
        var withheld = await Send(new GetDailyActivityQuery(new DateOnly(2026, 3, 5)));
        Assert.Null(withheld.Arrests);
        Assert.Contains(withheld.NotIncluded, n => n.What == "Arrests");

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new GetDailyActivityQuery(null, new DateTime(2026, 3, 5, 6, 0, 0), new DateTime(2026, 3, 6, 7, 0, 0))));

        // A shift: the arrest at 10:00 agency time on 5 March is in the morning shift and not in the afternoon one.
        ActWith(Officer);
        var morning = await Send(new GetDailyActivityQuery(null, new DateTime(2026, 3, 5, 6, 0, 0), new DateTime(2026, 3, 5, 14, 0, 0)));
        Assert.Equal([f.A1], morning.Arrests!.Select(a => a.ArrestId));
        Assert.Null(morning.Date);
        var afternoon = await Send(new GetDailyActivityQuery(null, new DateTime(2026, 3, 5, 14, 0, 0), new DateTime(2026, 3, 5, 22, 0, 0)));
        Assert.Empty(afternoon.Arrests!);
    }

    [Fact]
    public async Task The_analytics_tiles_count_their_measures_and_link_to_reports_the_reader_may_run()
    {
        await FixtureAsync();
        ActWith(Officer);
        var summary = await Send(new GetAnalyticsSummaryQuery(ReportRelativePeriod.Last7Days));

        var keys = summary.Tiles.Select(t => t.Key).ToList();
        Assert.Equal(["incidents-entered", "offenses-violent", "offenses-property", "offenses-other", "incidents-open", "arrests", "citations",
            "citations-needing-correction", "cases-open", "cases-stalled"], keys);
        // Every fixture incident the officer may open is Open now.
        Assert.Equal(5m, summary.Tiles.Single(t => t.Key == "incidents-open").Value);
        Assert.Null(summary.Tiles.Single(t => t.Key == "incidents-open").PriorPeriod);
        Assert.Equal(1m, summary.Tiles.Single(t => t.Key == "incidents-entered").Value);
        Assert.NotNull(summary.Tiles.Single(t => t.Key == "incidents-entered").SamePeriodLastYear);
        // The officer may not run citations by officer, so that tile names no report.
        Assert.Null(summary.Tiles.Single(t => t.Key == "citations").Report);
        Assert.Equal(StandardReports.Offenses, summary.Tiles.Single(t => t.Key == "offenses-violent").Report!.Key);
        Assert.Equal(4m, summary.Tiles.Single(t => t.Key == "cases-open").Value);
        Assert.Equal(1m, summary.Tiles.Single(t => t.Key == "cases-stalled").Value);

        ActWith(Without(Officer, Permissions.CitationRead));
        var withheld = await Send(new GetAnalyticsSummaryQuery());
        Assert.DoesNotContain(withheld.Tiles, t => t.Key.StartsWith("citations", StringComparison.Ordinal));
        Assert.Contains(withheld.Metadata.NotIncluded, n => n.What == "Citations");
    }

    [Fact]
    public async Task The_analytics_map_shows_the_records_the_reader_may_open_and_needs_location_read()
    {
        var f = await FixtureAsync();
        ActWith(Officer);
        var map = await Send(new GetAnalyticsMapQuery(AnalyticsMapWindow.Last7Days));
        var marker = Assert.Single(map.Markers);
        Assert.Equal(f.Today, marker.RecordId);
        Assert.Equal(30.27, marker.Lat, 3);
        // A record with a time entered carries it, and its date.
        Assert.NotNull(marker.AtUtc);
        Assert.InRange(marker.Date, map.From, map.To);
        Assert.False(marker.DateEstimated);
        Assert.Contains(map.GetAuditSubjects(), s => s.RecordId == f.Today);
        // Today's incident is in every window; March's, at a location with no coordinates, in none.
        foreach (var window in new[] { AnalyticsMapWindow.Last24Hours, AnalyticsMapWindow.Last28Days, AnalyticsMapWindow.Last90Days })
            Assert.Equal([f.Today], (await Send(new GetAnalyticsMapQuery(window))).Markers.Select(m => m.RecordId));
        // The window as applied: the last 24 hours span the agency's yesterday and today, whatever days are read for margin.
        var day = await Send(new GetAnalyticsMapQuery(AnalyticsMapWindow.Last24Hours));
        Assert.Equal((map.To.AddDays(-1), map.To), (day.From, day.To));
        Assert.Equal(map.To.AddDays(-6), map.From);

        ActWith(Without(Officer, Permissions.LocationRead));
        var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetAnalyticsMapQuery()));
        Assert.Equal(Permissions.LocationRead, refused.Permission);
    }

    [Fact]
    public async Task The_map_says_when_its_figures_are_being_refreshed()
    {
        var f = await FixtureAsync();
        ActWith(Officer);
        Assert.False((await Send(new GetAnalyticsMapQuery(AnalyticsMapWindow.Last7Days))).Refreshing);
        var cell = new GetReportCellRowsQuery(new ReportReference(StandardReports.Offenses), Spring, new ReportCellReference(M.Offenses, null, null));
        Assert.False((await Send(cell)).Refreshing);

        // Work queued for the agency: the map says its figures are being refreshed (D34), as the reports do.
        await using (var db = CreateDb())
        {
            db.ReportFactsQueue.Add(new ReportFactsQueueEntry(JurisdictionId, AgencyA, ReportFactRecordTypes.Incident, f.Today, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        Assert.True((await Send(new GetAnalyticsMapQuery(AnalyticsMapWindow.Last7Days))).Refreshing);
        Assert.True((await Send(cell)).Refreshing);
    }

    [Fact]
    public async Task A_record_with_no_time_entered_is_in_no_window_of_hours_and_shows_no_time()
    {
        var f = await FixtureAsync();
        ActWith(Officer);
        var zone = AgencyTimeZone.FromConfigValue(null);
        DateTime Midnight(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
        var march3 = new DateOnly(2026, 3, 3);
        var march5 = new DateOnly(2026, 3, 5);
        // As the fact builder keeps a record whose time was not entered: its date, a placeholder instant at midnight and
        // no hour.
        await using (var db = CreateDb())
        {
            var todayAt = Midnight(today);
            var march15At = Midnight(new DateOnly(2026, 3, 15));
            // Today's incident with its occurrence unknown, as the builder keeps one: dated by its entry (D3).
            await db.IncidentFacts.Where(x => x.IncidentId == f.Today).ExecuteUpdateAsync(set => set
                .SetProperty(x => x.OccurredHour, (int?)null).SetProperty(x => x.OccurredAtUtc, (DateTime?)todayAt)
                .SetProperty(x => x.OccurredEstimated, true));
            await db.IncidentFacts.Where(x => x.IncidentId == f.I1).ExecuteUpdateAsync(set => set
                .SetProperty(x => x.OccurredHour, (int?)null).SetProperty(x => x.OccurredAtUtc, (DateTime?)march15At));
            await db.ArrestFacts.Where(x => x.ArrestId == f.A1).ExecuteUpdateAsync(set => set
                .SetProperty(x => x.ArrestHour, (int?)null).SetProperty(x => x.ArrestedAtUtc, (DateTime?)Midnight(march5)));
            await db.CitationFacts.Where(x => x.IssueDate == march3).ExecuteUpdateAsync(set => set
                .SetProperty(x => x.IssueHour, (int?)null).SetProperty(x => x.IssuedAtUtc, (DateTime?)Midnight(march3)));
            // An arrest and a citation made today at the mapped location, with no time entered (the fixture's of 20 March
            // and 4 March, moved).
            var mapped = await db.IncidentFacts.Where(x => x.IncidentId == f.Today).Select(x => x.LocationId).SingleAsync();
            await db.ArrestFacts.Where(x => x.ArrestDate == new DateOnly(2026, 3, 20)).ExecuteUpdateAsync(set => set
                .SetProperty(x => x.ArrestDate, today).SetProperty(x => x.ArrestYear, today.Year).SetProperty(x => x.ArrestMonth, today.Month)
                .SetProperty(x => x.ArrestDay, today.DayNumber).SetProperty(x => x.LocationId, mapped)
                .SetProperty(x => x.ArrestHour, (int?)null).SetProperty(x => x.ArrestedAtUtc, (DateTime?)todayAt));
            await db.CitationFacts.Where(x => x.IssueDate == new DateOnly(2026, 3, 4)).ExecuteUpdateAsync(set => set
                .SetProperty(x => x.IssueDate, today).SetProperty(x => x.IssueYear, today.Year).SetProperty(x => x.IssueMonth, today.Month)
                .SetProperty(x => x.IssueDay, today.DayNumber).SetProperty(x => x.LocationId, mapped)
                .SetProperty(x => x.IssueHour, (int?)null).SetProperty(x => x.IssuedAtUtc, (DateTime?)todayAt));
        }

        // The 24-hour map leaves out today's incident, arrest and citation, which the seven-day map still shows by their date.
        Assert.Empty((await Send(new GetAnalyticsMapQuery(AnalyticsMapWindow.Last24Hours))).Markers);
        var week = await Send(new GetAnalyticsMapQuery(AnalyticsMapWindow.Last7Days));
        Assert.Equal(["Arrest", "Citation", "Incident"], week.Markers.Select(m => m.RecordType).Order(StringComparer.Ordinal));
        // Each is placed on its date, with no time: never the placeholder midnight (spec Review "PR 4", item 19).
        Assert.All(week.Markers, m => Assert.Null(m.AtUtc));
        Assert.All(week.Markers.Where(m => m.RecordType != "Incident"), m => Assert.Equal(today, m.Date));
        // Only the incident's date is estimated; an arrest's or a citation's date is its own.
        Assert.Equal(["Incident"], week.Markers.Where(m => m.DateEstimated).Select(m => m.RecordType));

        // A shift from midnight holds neither the arrest nor the citation, though their placeholder instants fall in it.
        Assert.Empty((await Send(new GetDailyActivityQuery(null, march5.ToDateTime(TimeOnly.MinValue), march5.ToDateTime(new TimeOnly(8, 0))))).Arrests!);
        Assert.Empty((await Send(new GetDailyActivityQuery(null, march3.ToDateTime(TimeOnly.MinValue), march3.ToDateTime(new TimeOnly(8, 0))))).Citations!);

        // On their dates they are listed, with no time rather than a made-up midnight.
        Assert.Null(Assert.Single((await Send(new GetDailyActivityQuery(march5))).Arrests!).ArrestedAtUtc);
        Assert.Null(Assert.Single((await Send(new GetDailyActivityQuery(march3))).Citations!).IssuedAtUtc);
        Assert.Null(Assert.Single((await Send(new GetDailyActivityQuery(new DateOnly(2026, 3, 16)))).Incidents!).OccurredAtUtc);
    }

    // ---------------------------------------------------------------------------------------------
    // Fixture
    // ---------------------------------------------------------------------------------------------

    private static ReportParameters Spring => new() { From = March1, To = April30 };

    private sealed record Fixture(
        Guid I1, Guid I2, Guid I3, Guid I4, Guid I5, Guid Today, string Number1, Guid ChargeRobbery, Guid A1);

    /// <summary>
    /// The fixture agency (the spec's Testing Plan), with real records so visibility is the lists' own rule, and fact rows
    /// written by hand so every figure is known:
    /// <list type="bullet">
    /// <item>I1 (15 March 2026, ZIP 78701, family violence): a robbery and a simple assault; two victims, one of both
    /// offenses; cleared on 10 May by the arrest of a 15-year-old (juvenile-restricted); approved on 16 March;</item>
    /// <item>I2 (31 March, ZIP 78702): an attempted burglary, cleared exceptionally on 15 April;</item>
    /// <item>I3 (1 April, no location): an aggravated assault and an unfounded rape;</item>
    /// <item>I4 (20 March 2025, ZIP 78701): a larceny, last year;</item>
    /// <item>I5 (10 March, ZIP 78701, juvenile-restricted): a simple assault;</item>
    /// <item>an incident entered today at a location with coordinates, and one of the second agency;</item>
    /// <item>arrests on 5 March (robbery), 20 March (no charge decided, same person) and 2 April (robbery and theft, no
    /// linked name), and the juvenile one in May;</item>
    /// <item>citations on 3 and 4 March under one badge typed two ways, and one on 5 April with no officer;</item>
    /// <item>cases: one active, assigned 10 days ago to Patrol and Det. Rivera, first activity 2 days later; one
    /// unassigned, opened 40 days ago; one suspended 5 days ago; one closed yesterday, cleared by arrest.</item>
    /// </list>
    /// </summary>
    private async Task<Fixture> FixtureAsync(bool complete = true)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));
        var unit = await UnitAsync("Patrol");
        var central = await CreateLocationAsync("Congress", "Austin");
        var east = await CreateLocationAsync("Chicon", "Austin");
        var mapped = await CreateLocationAsync("Lamar", "Austin");
        await using (var db = CreateDb())
        {
            var location = await db.Locations.SingleAsync(l => l.Id == mapped);
            db.Entry(location).Property(l => l.Latitude).CurrentValue = 30.27;
            db.Entry(location).Property(l => l.Longitude).CurrentValue = -97.74;
            // A place whose text nobody could read is on no map (roadmap 1.12, D25).
            db.Entry(await db.Locations.SingleAsync(l => l.Id == east)).Property(l => l.LegacyCoordinatesText).CurrentValue = "past the 2nd gate";
            await db.SaveChangesAsync();
        }

        var i1 = await CreateIncidentAsync();
        var i2 = await CreateIncidentAsync();
        var i3 = await CreateIncidentAsync();
        var i4 = await CreateIncidentAsync();
        // Restricted records are created by a colleague: their author takes part in them and would see them (1.3 D16).
        var colleague = Guid.NewGuid();
        ActAs(colleague, AgencyA);
        var i5 = await JuvenileRestrictedIncidentAsync();
        ActAs(UserA, AgencyA);
        var iToday = await CreateIncidentAsync();
        var i6 = await CreateIncidentAsync();
        var i7 = await CreateIncidentAsync();
        await CreateIncidentAsync(open: false); // a draft, for the daily activity's counts
        ActAs(UserB, AgencyB);
        var iB = await CreateIncidentAsync();
        ActAs(UserA, AgencyA);
        await using (var db = CreateDb())
        {
            foreach (var incident in await db.Incidents.Where(i => i.Id == i1 || i.Id == i2).ToListAsync())
                db.Entry(incident).Property(i => i.OwningUnitId).CurrentValue = unit;
            await db.SaveChangesAsync();
        }

        var robbery = await ChargeAsync("13990001", "ROBBERY", "29.02", "120");
        var theft = await ChargeAsync("23990001", "THEFT", "31.03", "23H");
        var person = await CreateNameAsync("ARRESTED", "PERSON", new DateTime(1990, 1, 1));
        var a1 = await ArrestAsync(person);
        var a2 = await ArrestAsync(person);
        var a3 = await ArrestAsync(person);
        var youngPerson = await CreateNameAsync("YOUNG", "PERSON", DateTime.UtcNow.Date.AddYears(-15));
        ActAs(colleague, AgencyA);
        var young = await ArrestAsync(youngPerson);
        ActAs(UserA, AgencyA);
        var c1 = await IssuedCitationAsync(person, "CT-1", i1);
        var c2 = await IssuedCitationAsync(person, "CT-2", i1);
        var c3 = await IssuedCitationAsync(person, "CT-3", i1);
        var k1 = await Send(new OpenCaseCommand(i1));
        var k2 = await Send(new OpenCaseCommand(i2));
        var k3 = await Send(new OpenCaseCommand(i3));
        var k4 = await Send(new OpenCaseCommand(i4));
        var k5 = await Send(new OpenCaseCommand(iToday));
        var k6 = await Send(new OpenCaseCommand(i6));
        var investigator = Guid.NewGuid();
        UserNames[investigator] = "Det. Rivera";

        await WipeFactsAsync();
        await using (var db = CreateDb())
        {
            var numbers = await db.Incidents.IgnoreQueryFilters().ToDictionaryAsync(i => i.Id, i => i.RecordNumber);
            long N(Guid id) => numbers[id];
            var arrestNumbers = await db.Arrests.ToDictionaryAsync(a => a.Id, a => a.RecordNumber);
            var citationNumbers = await db.Citations.ToDictionaryAsync(c => c.Id, c => c.RecordNumber);

            var mar15 = new DateOnly(2026, 3, 15);
            db.IncidentFacts.AddRange(
                Incident(i1, N(i1), mar15, central, "78701", approved: new DateOnly(2026, 3, 16), unit: unit),
                Incident(i2, N(i2), new DateOnly(2026, 3, 31), east, "78702", unit: unit),
                Incident(i3, N(i3), new DateOnly(2026, 4, 1), null, null),
                Incident(i4, N(i4), new DateOnly(2025, 3, 20), central, "78701"),
                Incident(i5, N(i5), new DateOnly(2026, 3, 10), central, "78701"),
                Incident(iToday, N(iToday), today, mapped, "78703"),
                Incident(iB, N(iB), mar15, central, "78701", agency: AgencyB));
            db.OffenseFacts.AddRange(
                Offense(i1, N(i1), "120", mar15, central, "78701", familyViolence: true),
                Offense(i1, N(i1), "13B", mar15, central, "78701", familyViolence: true),
                Offense(i2, N(i2), "220", new DateOnly(2026, 3, 31), east, "78702", attempted: true, exceptional: new DateOnly(2026, 4, 15), awaiting: true),
                Offense(i3, N(i3), "13A", new DateOnly(2026, 4, 1), null, null, estimated: true),
                Offense(i3, N(i3), "11A", new DateOnly(2026, 4, 1), null, null, unfounded: true, estimated: true),
                Offense(i4, N(i4), "23H", new DateOnly(2025, 3, 20), central, "78701"),
                Offense(i5, N(i5), "13B", new DateOnly(2026, 3, 10), central, "78701"),
                Offense(iB, N(iB), "120", mar15, central, "78701", agency: AgencyB),
                // June: a family violence incident with an assault and a vandalism.
                Offense(i7, N(i7), "13B", new DateOnly(2026, 6, 1), null, null, familyViolence: true),
                Offense(i7, N(i7), "290", new DateOnly(2026, 6, 1), null, null, familyViolence: true));
            var v1 = Guid.NewGuid();
            db.VictimFacts.AddRange(
                Victim(v1, i1, N(i1), "120", mar15),
                Victim(v1, i1, N(i1), "13B", mar15),
                Victim(Guid.NewGuid(), i1, N(i1), "120", mar15));
            db.ClearanceFacts.Add(new ClearanceFact
            {
                IncidentId = i1, SourceId = young, SourceType = ReportFactRecordTypes.Arrest, JurisdictionId = JurisdictionId, AgencyId = AgencyA,
                ClearedDate = new DateOnly(2026, 5, 10), ClearedYear = 2026, ClearedMonth = 5, ClearedDay = new DateOnly(2026, 5, 10).DayNumber,
            });

            db.ArrestFacts.AddRange(
                Arrest<ArrestFact>(a1, arrestNumbers[a1], new DateOnly(2026, 3, 5), robbery, person, "F2", "120"),
                Arrest<ArrestFact>(a2, arrestNumbers[a2], new DateOnly(2026, 3, 20), null, person, null, null),
                Arrest<ArrestFact>(a3, arrestNumbers[a3], new DateOnly(2026, 4, 2), robbery, null, "F2", "120"),
                Arrest<ArrestFact>(young, arrestNumbers[young], new DateOnly(2026, 5, 10), robbery, null, "F2", "120") with { AgeBand = ReportAgeBands.From10To17 });
            db.ArrestChargeFacts.AddRange(
                Arrest<ArrestChargeFact>(a1, arrestNumbers[a1], new DateOnly(2026, 3, 5), robbery, person, "F2", "120") with { ChargeId = robbery },
                Arrest<ArrestChargeFact>(a3, arrestNumbers[a3], new DateOnly(2026, 4, 2), robbery, null, "F2", "120") with { ChargeId = robbery },
                Arrest<ArrestChargeFact>(a3, arrestNumbers[a3], new DateOnly(2026, 4, 2), robbery, null, "F2", "120") with { ChargeId = theft, NibrsCode = "23H" });
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(young, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, RecordRestrictions.Juvenile, DateTime.UtcNow));

            db.CitationFacts.AddRange(
                Citation<CitationFact>(c1, citationNumbers[c1], new DateOnly(2026, 3, 3), "badge:1234"),
                Citation<CitationFact>(c2, citationNumbers[c2], new DateOnly(2026, 3, 4), "badge:1234"),
                Citation<CitationFact>(c3, citationNumbers[c3], new DateOnly(2026, 4, 5), null));
            db.ViolationFacts.AddRange(
                Citation<ViolationFact>(c1, citationNumbers[c1], new DateOnly(2026, 3, 3), "badge:1234") with { ChargeId = robbery },
                Citation<ViolationFact>(c1, citationNumbers[c1], new DateOnly(2026, 3, 3), "badge:1234") with { ChargeId = theft },
                Citation<ViolationFact>(c2, citationNumbers[c2], new DateOnly(2026, 3, 4), "badge:1234") with { ChargeId = robbery });
            db.CitationOfficerProfiles.AddRange(
                new CitationOfficerProfile(JurisdictionId, AgencyA, c1, null, null, "J. SMITH", null, "1234", null),
                new CitationOfficerProfile(JurisdictionId, AgencyA, c2, null, null, "JOHN SMITH", null, " 1234 ", null));

            db.CaseFacts.AddRange(
                Case(k1, i1, N(i1), CaseStatus.Active, opened: today.AddDays(-20)) with
                {
                    AssignedUnitId = unit, InvestigatorUserId = investigator, AssignedDate = today.AddDays(-10), AssignedDay = today.AddDays(-10).DayNumber,
                    LastActivityDate = today.AddDays(-2), FirstActivityDate = today.AddDays(-8),
                },
                Case(k2, i2, N(i2), CaseStatus.Unassigned, opened: today.AddDays(-40)),
                Case(k3, i3, N(i3), CaseStatus.Suspended, opened: today.AddDays(-60)) with { StatusChangedDate = today.AddDays(-5) },
                Case(k4, i4, N(i4), CaseStatus.Closed, opened: today.AddDays(-100)) with
                {
                    ClosedDate = today.AddDays(-1), ClosedDay = today.AddDays(-1).DayNumber, Disposition = CaseDispositions.ClearedByArrest,
                },
                // Handed over yesterday after 100 quiet days: not stalled, as on the Cases list; nothing logged since.
                Case(k5, iToday, N(iToday), CaseStatus.Active, opened: today.AddDays(-120)) with
                {
                    AssignedDate = today.AddDays(-1), AssignedDay = today.AddDays(-1).DayNumber, LastActivityDate = today.AddDays(-100),
                },
                // Assigned 45 days ago and quiet since: stalled.
                Case(k6, i6, N(i6), CaseStatus.Active, opened: today.AddDays(-50)) with
                {
                    AssignedDate = today.AddDays(-45), AssignedDay = today.AddDays(-45).DayNumber,
                });

            var state = new ReportFactsState(JurisdictionId, AgencyA, DateTime.UtcNow, ReportFactBuilder.Version);
            if (complete)
                state.CompleteFirstFill(DateTime.UtcNow);
            db.ReportFactsStates.Add(state);
            await db.SaveChangesAsync();

            return new Fixture(i1, i2, i3, i4, i5, iToday,
                await db.Incidents.Where(i => i.Id == i1).Select(i => i.IncidentNum).SingleAsync(), robbery, a1);
        }
    }

    private IncidentFact Incident(Guid id, long number, DateOnly occurred, Guid? location, string? zip, DateOnly? approved = null, Guid? unit = null, Guid? agency = null)
    {
        var approvedOn = approved ?? occurred;
        return new IncidentFact
        {
            IncidentId = id, JurisdictionId = JurisdictionId, AgencyId = agency ?? AgencyA, RecordNumber = number, OwningUnitId = unit,
            Status = nameof(RecordStatus.Open), ReviewStatus = ReviewStatuses.NotRequired,
            OccurredDate = occurred, OccurredYear = occurred.Year, OccurredMonth = occurred.Month, OccurredDay = occurred.DayNumber, OccurredHour = 12,
            OccurredAtUtc = occurred.ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc),
            EnteredDate = occurred, EnteredYear = occurred.Year, EnteredMonth = occurred.Month, EnteredDay = occurred.DayNumber, EnteredHour = 13,
            EnteredAtUtc = occurred.ToDateTime(new TimeOnly(19, 0), DateTimeKind.Utc),
            ApprovedDate = approvedOn, ApprovedYear = approvedOn.Year, ApprovedMonth = approvedOn.Month, ApprovedDay = approvedOn.DayNumber, ApprovedHour = 14,
            ApprovedAtUtc = approvedOn.ToDateTime(new TimeOnly(20, 0), DateTimeKind.Utc),
            LocationId = location, AreaZip = zip, AreaCity = location is null ? null : "AUSTIN",
            HasGroupAOffense = true,
        };
    }

    private OffenseFact Offense(
        Guid incident, long number, string code, DateOnly occurred, Guid? location, string? zip, bool attempted = false, bool unfounded = false,
        bool familyViolence = false, DateOnly? exceptional = null, Guid? agency = null, bool estimated = false, bool awaiting = false) => new()
    {
        IncidentId = incident, JurisdictionId = JurisdictionId, AgencyId = agency ?? AgencyA, RecordNumber = number, Status = nameof(RecordStatus.Open),
        OccurredDate = occurred, OccurredYear = occurred.Year, OccurredMonth = occurred.Month, OccurredDay = occurred.DayNumber, OccurredHour = 12,
        // Entered two days after it occurred, so a run by the entered date places rows differently.
        EnteredDate = occurred.AddDays(2), EnteredYear = occurred.AddDays(2).Year, EnteredMonth = occurred.AddDays(2).Month,
        EnteredDay = occurred.AddDays(2).DayNumber,
        ApprovedDate = occurred, ApprovedYear = occurred.Year, ApprovedMonth = occurred.Month, ApprovedDay = occurred.DayNumber,
        LocationId = location, AreaZip = zip, AreaCity = location is null ? null : "AUSTIN",
        FamilyViolence = familyViolence, OccurredEstimated = estimated, AwaitingReview = awaiting,
        ExceptionalClearance = exceptional is null ? null : "A",
        ExceptionalClearanceDate = exceptional, ExceptionalClearanceYear = exceptional?.Year, ExceptionalClearanceMonth = exceptional?.Month,
        ExceptionalClearanceDay = exceptional?.DayNumber,
        OffenseCode = code, FbiCategory = NibrsOffenseGroups.CategoryOf(code), CrimeAgainst = NibrsOffenseGroups.CrimeAgainstOf(code) ?? string.Empty,
        Attempted = attempted, Unfounded = unfounded,
    };

    private VictimFact Victim(Guid victim, Guid incident, long number, string code, DateOnly occurred) => new()
    {
        VictimId = victim, IncidentId = incident, JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = number, Status = nameof(RecordStatus.Open),
        OccurredDate = occurred, OccurredYear = occurred.Year, OccurredMonth = occurred.Month, OccurredDay = occurred.DayNumber,
        EnteredDate = occurred, EnteredYear = occurred.Year, EnteredMonth = occurred.Month, EnteredDay = occurred.DayNumber,
        ApprovedDate = occurred, ApprovedYear = occurred.Year, ApprovedMonth = occurred.Month, ApprovedDay = occurred.DayNumber,
        OffenseCode = code, FbiCategory = NibrsOffenseGroups.CategoryOf(code), CrimeAgainst = NibrsOffenseGroups.CrimeAgainstOf(code) ?? string.Empty,
        VictimType = "I", AgeBand = ReportAgeBands.From35To44, RelationshipCategory = ReportRelationshipCategories.IntimatePartner,
    };

    private T Arrest<T>(Guid id, long number, DateOnly date, Guid? charge, Guid? person, string? level, string? nibrs) where T : ArrestFactColumns, new() => new()
    {
        ArrestId = id, JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = number, Status = nameof(RecordStatus.Open),
        ArrestDate = date, ArrestYear = date.Year, ArrestMonth = date.Month, ArrestDay = date.DayNumber, ArrestHour = 10,
        ArrestedAtUtc = date.ToDateTime(new TimeOnly(16, 0), DateTimeKind.Utc),
        MostSeriousChargeId = charge, MostSeriousLevel = level, MostSeriousNibrsCode = nibrs, NibrsArrestOffenseCode = nibrs,
        PersonNameId = person, AgeBand = ReportAgeBands.From35To44, ChargeCount = charge is null ? 0 : 1,
    };

    private T Citation<T>(Guid id, long number, DateOnly date, string? officer) where T : CitationFactColumns, new() => new()
    {
        CitationId = id, JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = number, Status = nameof(RecordStatus.Open),
        IssueDate = date, IssueYear = date.Year, IssueMonth = date.Month, IssueDay = date.DayNumber, IssueHour = 9,
        IssuedAtUtc = date.ToDateTime(new TimeOnly(15, 0), DateTimeKind.Utc),
        OfficerKey = officer, AgeBand = ReportAgeBands.From35To44,
    };

    private CaseFact Case(Guid id, Guid incident, long number, CaseStatus status, DateOnly opened) => new()
    {
        CaseId = id, IncidentId = incident, JurisdictionId = JurisdictionId, AgencyId = AgencyA, IncidentRecordNumber = number,
        Status = status.ToString(), OpenedDate = opened, OpenedYear = opened.Year, OpenedMonth = opened.Month, OpenedDay = opened.DayNumber,
        StatusChangedDate = opened,
    };

    private async Task<Guid> UnitAsync(string name)
    {
        var unit = OrgUnit.Create(JurisdictionId, AgencyA, name, null, OrgUnitKind.Unit, null, null);
        await using var db = CreateDb();
        db.OrgUnits.Add(unit);
        await db.SaveChangesAsync();
        return unit.Id;
    }

    private async Task<Guid> JuvenileRestrictedIncidentAsync()
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("YOUNG", "SAM", DateTime.UtcNow.Date.AddYears(-14));
        var roleId = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, roleId));
        return incidentId;
    }

    private async Task<Guid> ChargeAsync(string dps, string name, string statute, string nibrs)
    {
        var charge = Charge.FromDpsList(JurisdictionId, AgencyA, dps, name, "F2", statute, OffenseLevel.SecondDegreeFelony, 1, new DateOnly(2019, 9, 1));
        charge.ApplyNibrsMapping(NibrsMappingKind.Reportable, [nibrs], nibrs);
        await using var db = CreateDb();
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    private async Task<Guid> ArrestAsync(Guid person)
    {
        var recordNumber = await Send(new CreateArrestCommand(person, new DateTime(2026, 3, 5, 10, 0, 0), [], "AR-" + Guid.NewGuid().ToString("N")[..8]));
        await using var db = CreateDb();
        var arrest = await db.Arrests.SingleAsync(a => a.RecordNumber == recordNumber);
        arrest.Open(new UserModificationContext(Acting.UserId), new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private async Task<Guid> IssuedCitationAsync(Guid person, string number, Guid incidentId)
    {
        await using var db = CreateDb();
        var issuedAt = new DateTime(2026, 3, 3, 9, 0, 0);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", issuedAt, number, null);
        var context = new UserModificationContext(UserA);
        citation.UpdateDetails("Speeding", issuedAt, Guid.NewGuid(), number, person, context, null);
        citation.AcquireLock(context, TimeSpan.FromMinutes(15));
        citation.Issue(context, new CitationIssueFacts(
            HasDefendantName: true, HasDefendantAddress: true, HasOffense: true, HasOffenseLocation: true,
            HasOfficerName: true, HasCourtAddress: true,
            CourtAppearanceDateTime: issuedAt.Date.AddDays(30).AddHours(9),
            HasViolationStatute: true, HasOfficerIdentifier: true, HasOfficerUnit: true,
            HasDefendantDateOfBirth: true, HasDriversLicense: true, HasVehiclePlate: true,
            HasDefendantSignature: true), CitationIssuePolicy.Default);
        citation.ReleaseLock(context);
        db.Citations.Add(citation);
        db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incidentId, citation.Id, UserA));
        await db.SaveChangesAsync();
        return citation.Id;
    }

    private async Task WipeFactsAsync()
    {
        await using var db = CreateDb();
        await db.IncidentFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.OffenseFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.VictimFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ClearanceFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ArrestFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ArrestChargeFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.CitationFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ViolationFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.CaseFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ReportFactAreas.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ReportFactsQueue.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ReportFactsStates.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => r.RecordType == RestrictableRecordTypes.Arrest).ExecuteDeleteAsync();
    }

    private Task<ReportResult> RunAsync(string key, ReportParameters parameters) => Send(new RunStandardReportQuery(key, parameters));

    private Task<ReportCellRows> DrillAsync(
        string key, ReportParameters parameters, string measure, string? row, string? column,
        ReportCellPeriod period = ReportCellPeriod.Current, ReportCellPart? part = null) =>
        Send(new GetReportCellRowsQuery(new ReportReference(key), parameters, new ReportCellReference(measure, row, column, period, part)));

    private static ReportRow Row(ReportResult result, string key) => result.Rows.Single(r => r.Key == key);

    private static IEnumerable<decimal?> Values(ReportResult result, string row) => Row(result, row).Cells.Select(c => c.Value);

    private static IReadOnlySet<string> Without(IReadOnlySet<string> held, string permission) =>
        held.Where(p => p != permission).ToHashSet(StringComparer.Ordinal);
}

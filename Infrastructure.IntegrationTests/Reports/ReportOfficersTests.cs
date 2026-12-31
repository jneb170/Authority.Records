using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Charges.Queries.GetChargeLabels;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;
using M = Modules.Records.Application.Reports.Measures.ReportMeasures;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// The officers and investigators a custom report may filter on (roadmap 1.28, spec Review "PR 8", item 4) and the charge
/// lookup by id, through the real pipeline on SQLite. The list is scoped as officer figures are: <c>reports.officer</c>
/// (and, for the whole list, <c>reports.build</c>, since only a definition takes a filter), only the records the reader
/// may open (D10), the reader's own agency, and each list behind its source's read. A saved report's own values are
/// named without <c>reports.build</c> (the owner's ruling of 6 December 2026 on #496).
/// </summary>
public sealed class ReportOfficersTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Analyst = RolePermissions.For(RoleNames.Analyst);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);
    private static readonly DateOnly March3 = new(2026, 3, 3);
    private static readonly ReportParameters March = new() { From = new DateOnly(2026, 3, 1), To = new DateOnly(2026, 3, 31) };

    [Fact]
    public async Task A_holder_lists_the_officers_and_investigators_of_the_records_they_may_open_sorted_by_name()
    {
        var f = await FixtureAsync();
        ActWith(Supervisor);

        var officers = await Send(new GetReportOfficersQuery());
        var investigators = await Send(new GetReportInvestigatorsQuery());

        // D16: one key per officer, labelled as the latest of their citations prints them; sorted by label, never by count.
        Assert.Equal(
            [
                ($"name:{f.Rivera:D}", "ANA RIVERA (77)"),
                ("badge:4471", "J. SMITH (4471)"),
                ("badge:12/3", "PAT DOE (12|3)"),
                ("badge:9999", "QUINN HIDDEN (9999)"),
            ],
            officers.Select(o => (o.Key, o.Label)));
        // D17: the cases' investigators by name, one no longer a named user in the jurisdiction as a run labels them, all
        // sorted by label as a run sorts its rows.
        Assert.Equal(
            [(f.Gone.ToString("D"), "A former user"), (f.Hidden.ToString("D"), "Det. Hidden"), (f.Detective.ToString("D"), "Det. Rivera")],
            investigators.Select(i => (i.Key, i.Label)));
        // Each value names a record on the audit row: an officer's name record, or for a badge alone the citation the label
        // is read from; an investigator's user. So the row names, and counts, every value listed.
        Assert.Equal(
            [(AuditNames.Name, f.Rivera), (AuditNames.Citation, f.Smith), (AuditNames.Citation, f.Doe), (AuditNames.Citation, f.Restricted)],
            officers.Select(o => o.GetAuditSubject()).Select(s => (s.RecordType, s.RecordId!.Value)));
        Assert.Equal(
            [(AuditNames.User, f.Gone), (AuditNames.User, f.Hidden), (AuditNames.User, f.Detective)],
            investigators.Select(i => i.GetAuditSubject()).Select(s => (s.RecordType, s.RecordId!.Value)));
    }

    [Fact]
    public async Task No_two_choices_read_alike()
    {
        var f = await FixtureAsync();
        // Rivera also wrote a citation by badge alone: a second key with the same label. A second Det. Rivera, and a second
        // former user, each hold a case.
        var bySmith = await IssuedCitationAsync(await CreateNameAsync("CITED", "AGAIN", new DateTime(1992, 1, 1)), "CT-" + Guid.NewGuid().ToString("N")[..8]);
        var twin = Guid.NewGuid();
        UserNames[twin] = "Det. Rivera";
        var i1 = await CreateIncidentAsync();
        var i2 = await CreateIncidentAsync();
        var k1 = await Send(new OpenCaseCommand(i1));
        var k2 = await Send(new OpenCaseCommand(i2));
        await using (var db = CreateDb())
        {
            var number = await db.Citations.Where(c => c.Id == bySmith).Select(c => c.RecordNumber).SingleAsync();
            var incidents = await db.Incidents.Where(i => i.Id == i1 || i.Id == i2).ToDictionaryAsync(i => i.Id, i => i.RecordNumber);
            // The saves projected their own facts; these rows stand in for them, as the fixture's do.
            await db.CitationFacts.IgnoreQueryFilters().Where(c => c.CitationId == bySmith).ExecuteDeleteAsync();
            await db.CaseFacts.IgnoreQueryFilters().Where(c => c.IncidentId == i1 || c.IncidentId == i2).ExecuteDeleteAsync();
            db.CitationFacts.Add(Citation(bySmith, number, March3, "badge:77"));
            db.CitationOfficerProfiles.Add(new CitationOfficerProfile(JurisdictionId, AgencyA, bySmith, null, null, "ANA RIVERA", null, "77", null));
            db.CaseFacts.AddRange(Case(k1, i1, incidents[i1], March3, twin), Case(k2, i2, incidents[i2], March3, Guid.NewGuid()));
            await db.SaveChangesAsync();
        }
        ActWith(Supervisor);

        var officers = await Send(new GetReportOfficersQuery());
        var investigators = await Send(new GetReportInvestigatorsQuery());

        Assert.Contains(($"name:{f.Rivera:D}", "ANA RIVERA (77), on a name record"), officers.Select(o => (o.Key, o.Label)));
        Assert.Contains(("badge:77", "ANA RIVERA (77), by badge only"), officers.Select(o => (o.Key, o.Label)));
        Assert.Equal(
            ["A former user (1)", "A former user (2)", "Det. Hidden", "Det. Rivera (1)", "Det. Rivera (2)"],
            investigators.Select(i => i.Label));
        Assert.Equal(officers.Count, officers.Select(o => o.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task An_investigator_whose_name_is_an_email_reads_the_same_in_the_choices_a_run_and_a_file()
    {
        var f = await FixtureAsync();
        // An account from before both names were required (1.3R): no name to tell, but nobody who has left.
        UserNames[f.Detective] = "rivera@old.example";
        ActWith(Supervisor);
        var key = f.Detective.ToString("D");
        var definition = new ReportDefinition
        {
            Source = C.Cases, Rows = [C.Investigator], Measures = [M.CasesCounted], Filters = [new ReportFilter(C.Investigator, [key])],
        };

        var choice = (await Send(new GetReportInvestigatorsQuery())).Single(i => i.Key == key);
        var standard = await Send(new RunStandardReportQuery(StandardReports.CaseWorkload, March with { Rows = ReportDimensions.Investigator }));
        var custom = await Send(new RunReportDefinitionQuery(definition, March));
        var file = await Send(new ExportReportResultCommand(new ReportReference(Definition: definition), ReportFileFormat.Pdf, March));

        Assert.Equal("User without a name", choice.Label);
        Assert.Equal("User without a name", standard.Rows.Single(r => r.Key == key).Label);
        Assert.Equal("User without a name", Assert.Single(custom.Rows).Label);
        Assert.Contains(file.Document!.About, a => a.Label.StartsWith("Filter: ", StringComparison.Ordinal) && a.Value == "User without a name");
    }

    [Fact]
    public async Task An_officer_or_investigator_known_only_from_records_the_reader_may_not_open_is_not_listed()
    {
        var f = await FixtureAsync();
        // Without restricted.juvenile, the restricted citation and the restricted incident's case are not theirs to count (D10).
        ActWith(Without(Supervisor, Permissions.RestrictedJuvenile));

        var officers = await Send(new GetReportOfficersQuery());
        var investigators = await Send(new GetReportInvestigatorsQuery());

        Assert.Equal(["badge:12/3", "badge:4471", $"name:{f.Rivera:D}"], officers.Select(o => o.Key).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(investigators, i => i.Key == f.Hidden.ToString("D"));
        Assert.Equal(2, investigators.Count);
    }

    [Fact]
    public async Task Each_list_needs_its_sources_reads_and_the_other_agency_reads_only_its_own()
    {
        await FixtureAsync();

        // Each list is refused, naming the read, as a run of its field is (D23, D25); the other list is unaffected.
        ActWith(Without(Supervisor, Permissions.CitationRead));
        Assert.Equal(Permissions.CitationRead,
            (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetReportOfficersQuery()))).Permission);
        Assert.Equal(3, (await Send(new GetReportInvestigatorsQuery())).Count);

        ActWith(Without(Supervisor, Permissions.CaseRead));
        Assert.Equal(Permissions.CaseRead,
            (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetReportInvestigatorsQuery()))).Permission);
        Assert.Equal(4, (await Send(new GetReportOfficersQuery())).Count);

        // The cases source needs the incidents' read too.
        ActWith(Without(Supervisor, Permissions.IncidentRead));
        Assert.Equal(Permissions.IncidentRead,
            (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetReportInvestigatorsQuery()))).Permission);

        // The other agency's supervisor reads only its own officer, and no case of ours.
        ActAs(UserB, AgencyB);
        ActWith(Supervisor);
        await using (var db = CreateDb())
        {
            var state = new ReportFactsState(JurisdictionId, AgencyB, DateTime.UtcNow, ReportFactBuilder.Version);
            state.CompleteFirstFill(DateTime.UtcNow);
            db.ReportFactsStates.Add(state);
            await db.SaveChangesAsync();
        }
        Assert.Equal([("badge:5555", "B OFFICER (5555)")], (await Send(new GetReportOfficersQuery())).Select(o => (o.Key, o.Label)));
        Assert.Empty(await Send(new GetReportInvestigatorsQuery()));
    }

    [Fact]
    public async Task A_reader_without_reports_officer_or_reports_build_is_refused_and_gets_nothing()
    {
        await FixtureAsync();

        // The officer and the analyst lack reports.officer: refused, naming it, as a run is (D25).
        foreach (var held in new[] { Officer, Analyst })
        {
            ActWith(held);
            Assert.Equal(Permissions.ReportsOfficer,
                (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetReportOfficersQuery()))).Permission);
            Assert.Equal(Permissions.ReportsOfficer,
                (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetReportInvestigatorsQuery()))).Permission);
        }

        // Only a definition being built takes the whole list (D27).
        ActWith(Without(Supervisor, Permissions.ReportsBuild));
        Assert.Equal(Permissions.ReportsBuild,
            (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetReportOfficersQuery()))).Permission);
        Assert.Equal(Permissions.ReportsBuild,
            (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetReportInvestigatorsQuery()))).Permission);

        // reports.run is the requests' own permission.
        ActWith(Without(Supervisor, Permissions.ReportsRun));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetReportOfficersQuery()));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetReportInvestigatorsQuery()));
    }

    [Fact]
    public async Task A_reader_who_runs_without_building_has_a_saved_filters_values_named_and_only_those()
    {
        var f = await FixtureAsync();
        // A sharee holding reports.officer but not reports.build (the owner's ruling on #496): the values asked about are
        // named, spelt as a saved definition may hold them, and nothing else; "none" and a key no record carries are not.
        var sharee = Without(Supervisor, Permissions.ReportsBuild);
        ActWith(sharee);

        var officers = await Send(new GetReportOfficersQuery(
            [$"name:{f.Rivera.ToString("D").ToUpperInvariant()}", " badge:12|3", "none", "badge:0000"]));
        Assert.Equal([($"name:{f.Rivera:D}", "ANA RIVERA (77)"), ("badge:12/3", "PAT DOE (12|3)")], officers.Select(o => (o.Key, o.Label)));
        // The audit row names only what was listed.
        Assert.Equal([(AuditNames.Name, f.Rivera), (AuditNames.Citation, f.Doe)],
            officers.Select(o => o.GetAuditSubject()).Select(s => (s.RecordType, s.RecordId!.Value)));

        var investigators = await Send(new GetReportInvestigatorsQuery([f.Detective.ToString("D").ToUpperInvariant(), "none"]));
        Assert.Equal([(f.Detective.ToString("D"), "Det. Rivera")], investigators.Select(i => (i.Key, i.Label)));
        Assert.Equal([(AuditNames.User, f.Detective)], investigators.Select(i => i.GetAuditSubject()).Select(s => (s.RecordType, s.RecordId!.Value)));

        // Asked about every value, the sharee gets the whole list, each read as the builder's checklist shows it (the
        // restricted citation's officer included: this sharee holds restricted.juvenile).
        ActWith(Supervisor);
        var whole = (await Send(new GetReportOfficersQuery())).Select(o => (o.Key, o.Label)).ToList();
        var wholeInvestigators = (await Send(new GetReportInvestigatorsQuery())).Select(i => (i.Key, i.Label)).ToList();
        ActWith(sharee);
        Assert.Equal(whole, (await Send(new GetReportOfficersQuery([.. whole.Select(o => o.Key)]))).Select(o => (o.Key, o.Label)));
        Assert.Contains(whole, o => o.Key == "badge:9999");
        Assert.Equal(wholeInvestigators,
            (await Send(new GetReportInvestigatorsQuery([.. wholeInvestigators.Select(i => i.Key)]))).Select(i => (i.Key, i.Label)));

        // Every other rule holds. Only the records the reader may open (D10): one known only from a restricted record is
        // not named.
        ActWith(Without(sharee, Permissions.RestrictedJuvenile));
        Assert.Empty(await Send(new GetReportOfficersQuery(["badge:9999"])));
        Assert.Empty(await Send(new GetReportInvestigatorsQuery([f.Hidden.ToString("D")])));
        // reports.officer and the source's reads, each refused naming it.
        foreach (var held in new[] { Officer, Analyst })
        {
            ActWith(held);
            Assert.Equal(Permissions.ReportsOfficer,
                (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetReportOfficersQuery(["badge:4471"])))).Permission);
            Assert.Equal(Permissions.ReportsOfficer, (await Assert.ThrowsAsync<ReportNeedsPermissionException>(
                () => Send(new GetReportInvestigatorsQuery([f.Detective.ToString("D")])))).Permission);
        }
        ActWith(Without(sharee, Permissions.CitationRead));
        Assert.Equal(Permissions.CitationRead,
            (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetReportOfficersQuery(["badge:4471"])))).Permission);
        ActWith(Without(sharee, Permissions.CaseRead));
        Assert.Equal(Permissions.CaseRead, (await Assert.ThrowsAsync<ReportNeedsPermissionException>(
            () => Send(new GetReportInvestigatorsQuery([f.Detective.ToString("D")])))).Permission);
        // The other agency's reader names none of ours.
        ActAs(UserB, AgencyB);
        ActWith(sharee);
        await using (var db = CreateDb())
        {
            var state = new ReportFactsState(JurisdictionId, AgencyB, DateTime.UtcNow, ReportFactBuilder.Version);
            state.CompleteFirstFill(DateTime.UtcNow);
            db.ReportFactsStates.Add(state);
            await db.SaveChangesAsync();
        }
        Assert.Empty(await Send(new GetReportOfficersQuery([$"name:{f.Rivera:D}", "badge:4471"])));
        Assert.Empty(await Send(new GetReportInvestigatorsQuery([f.Detective.ToString("D")])));

        // As many keys as a definition's filters hold, each as long as a filter's value at most.
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetReportOfficersQuery([])));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new GetReportOfficersQuery([.. Enumerable.Range(0, SavedReports.MaxFilterValues + 1).Select(i => $"badge:{i}")])));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetReportInvestigatorsQuery([" "])));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new GetReportInvestigatorsQuery([new string('a', SavedReports.FilterValueMaxLength + 1)])));
    }

    [Fact]
    public async Task The_keys_listed_are_the_values_the_builders_filters_match()
    {
        var f = await FixtureAsync();
        ActWith(Supervisor);
        var listed = await Send(new GetReportOfficersQuery());
        var investigators = await Send(new GetReportInvestigatorsQuery());

        async Task<decimal?> Citations(string key) => (await Send(new RunReportDefinitionQuery(
            new ReportDefinition { Source = C.Citations, Measures = [M.Citations], Filters = [new ReportFilter(C.Officer, [key])] }, March)))
            .Rows.Single().Cells.Single().Value;

        // Rivera's two citations (two typed names, one name record), Smith's, Doe's (a badge holding the key separator) and
        // the restricted one: each key finds its officer's citations.
        // One at a time: every context shares the harness's one SQLite connection, which is not safe to use concurrently.
        var counted = new List<decimal?>();
        foreach (var officer in listed)
            counted.Add(await Citations(officer.Key));
        Assert.Equal([2m, 1m, 1m, 1m], counted);

        foreach (var investigator in investigators)
        {
            var cases = await Send(new RunReportDefinitionQuery(new ReportDefinition
            {
                Source = C.Cases, Measures = [M.CasesCounted], Filters = [new ReportFilter(C.Investigator, [investigator.Key])],
            }, March));
            Assert.Equal(1m, cases.Rows.Single().Cells.Single().Value);
        }
        Assert.Contains(investigators, i => i.Key == f.Detective.ToString("D"));
    }

    [Fact]
    public async Task Before_the_first_fill_the_list_says_the_figures_are_being_prepared()
    {
        await FixtureAsync(complete: false);
        ActWith(Supervisor);
        await Assert.ThrowsAsync<ReportFactsBuildingException>(() => Send(new GetReportOfficersQuery()));
        await Assert.ThrowsAsync<ReportFactsBuildingException>(() => Send(new GetReportInvestigatorsQuery()));
    }

    // ---- The charge lookup by id ------------------------------------------------------------------------------------

    [Fact]
    public async Task Charge_labels_name_the_agencys_charges_whatever_became_of_them_and_no_other_agencys()
    {
        var theft = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "THEFT", "Larceny", "A", "Property", "23H", OffenseLevel.ClassAMisdemeanor, true,
            "PC", "31.03");
        var retired = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "OLD OFFENSE", "Other", "B", "Society", "90Z", OffenseLevel.ClassCMisdemeanor, true);
        retired.Deactivate();
        var elsewhere = new Charge(JurisdictionId, AgencyA, "CA", "CALIFORNIA THEFT", "Larceny", "A", "Property", "23H", OffenseLevel.MisdemeanorUnspecified, true,
            "PEN", "484");
        var theirs = new Charge(JurisdictionId, AgencyB, UsStates.Texas, "BRAVO THEFT", "Larceny", "A", "Property", "23H", OffenseLevel.ClassAMisdemeanor, true);
        await using (var db = CreateDb())
        {
            db.Charges.AddRange(theft, retired, elsewhere, theirs);
            await db.SaveChangesAsync();
        }

        ActWith(Officer);
        var labels = await Send(new GetChargeLabelsQuery([theft.Id, retired.Id, elsewhere.Id, theirs.Id, Guid.NewGuid(), theft.Id]));

        Assert.Equal(3, labels.Count);
        Assert.Equal("THEFT (31.03)", labels[theft.Id]);
        Assert.Equal("OLD OFFENSE", labels[retired.Id]);
        Assert.Equal("CALIFORNIA THEFT (484)", labels[elsewhere.Id]);

        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetChargeLabelsQuery([])));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetChargeLabelsQuery(Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToList())));
        ActWith(Without(Officer, Permissions.ChargeRead));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetChargeLabelsQuery([theft.Id])));
    }

    // ---- Fixture -----------------------------------------------------------------------------------------------------

    private static class AuditNames
    {
        public const string Name = Modules.Records.Application.Abstractions.Audit.AuditSubjects.Name;
        public const string User = Modules.Records.Application.Abstractions.Audit.AuditSubjects.User;
        public const string Citation = Modules.Records.Application.Abstractions.Audit.AuditSubjects.Citation;
    }

    private sealed record Fixture(Guid Rivera, Guid Detective, Guid Gone, Guid Hidden, Guid Smith, Guid Doe, Guid Restricted);

    /// <summary>
    /// <list type="bullet">
    /// <item>officer Rivera (a name record, badge 77) on two citations, printed "A. RIVERA" then "ANA RIVERA";</item>
    /// <item>J. Smith (badge " 4471 ", no name record) and Pat Doe (badge "12|3", holding the builder's key separator), one
    /// citation each, and a citation with no officer;</item>
    /// <item>Quinn Hidden (badge 9999) only on a juvenile-restricted citation;</item>
    /// <item>the other agency's officer (badge 5555), in its own facts;</item>
    /// <item>cases: one held by Det. Rivera, one by a former user, one unassigned, and one held by Det. Hidden on a
    /// juvenile-restricted incident.</item>
    /// </list>
    /// </summary>
    private async Task<Fixture> FixtureAsync(bool complete = true)
    {
        var person = await CreateNameAsync("CITED", "PERSON", new DateTime(1990, 1, 1));
        var rivera = await CreateNameAsync("RIVERA", "ANA", new DateTime(1985, 1, 1));
        var i1 = await CreateIncidentAsync();
        var i2 = await CreateIncidentAsync();
        var i3 = await CreateIncidentAsync();
        var k1 = await Send(new OpenCaseCommand(i1));
        var k2 = await Send(new OpenCaseCommand(i2));
        var k3 = await Send(new OpenCaseCommand(i3));
        // The restricted records are a colleague's: their author keeps a grant to them (1.3, D20), which the reader is not.
        var colleague = Guid.NewGuid();
        ActAs(colleague, AgencyA);
        var restrictedIncident = await CreateIncidentAsync();
        var k4 = await Send(new OpenCaseCommand(restrictedIncident));
        var restricted = await IssuedCitationAsync(person, "CT-" + Guid.NewGuid().ToString("N")[..8], colleague, AgencyA);
        ActAs(UserB, AgencyB);
        var theirs = await IssuedCitationAsync(await CreateNameAsync("CITED", "BRAVO", new DateTime(1991, 1, 1)), "CT-" + Guid.NewGuid().ToString("N")[..8], UserB, AgencyB);
        ActAs(UserA, AgencyA);
        var detective = Guid.NewGuid();
        var gone = Guid.NewGuid();
        var hidden = Guid.NewGuid();
        UserNames[detective] = "Det. Rivera";
        UserNames[hidden] = "Det. Hidden";

        var c1 = await IssuedCitationAsync(person, "CT-" + Guid.NewGuid().ToString("N")[..8]);
        var c2 = await IssuedCitationAsync(person, "CT-" + Guid.NewGuid().ToString("N")[..8]);
        var c3 = await IssuedCitationAsync(person, "CT-" + Guid.NewGuid().ToString("N")[..8]);
        var c4 = await IssuedCitationAsync(person, "CT-" + Guid.NewGuid().ToString("N")[..8]);
        var c5 = await IssuedCitationAsync(person, "CT-" + Guid.NewGuid().ToString("N")[..8]);

        await using var db = CreateDb();
        await db.CitationFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ViolationFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.CaseFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ReportFactsQueue.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ReportFactsStates.IgnoreQueryFilters().ExecuteDeleteAsync();

        var numbers = await db.Citations.IgnoreQueryFilters().ToDictionaryAsync(c => c.Id, c => c.RecordNumber);
        var incidentNumbers = await db.Incidents.IgnoreQueryFilters().ToDictionaryAsync(i => i.Id, i => i.RecordNumber);
        var today = March3;
        var riveraKey = $"name:{rivera:D}";
        db.CitationFacts.AddRange(
            Citation(c1, numbers[c1], today, riveraKey),
            Citation(c2, numbers[c2], today, riveraKey),
            Citation(c3, numbers[c3], today, "badge:4471"),
            Citation(c4, numbers[c4], today, "badge:12|3"),
            Citation(c5, numbers[c5], today, null),
            Citation(restricted, numbers[restricted], today, "badge:9999"),
            Citation(theirs, numbers[theirs], today, "badge:5555") with { AgencyId = AgencyB });
        db.CitationOfficerProfiles.AddRange(
            new CitationOfficerProfile(JurisdictionId, AgencyA, c1, rivera, null, "A. RIVERA", null, "77", null),
            new CitationOfficerProfile(JurisdictionId, AgencyA, c2, rivera, null, "ANA RIVERA", null, "77", null),
            new CitationOfficerProfile(JurisdictionId, AgencyA, c3, null, null, "J. SMITH", null, " 4471 ", null),
            new CitationOfficerProfile(JurisdictionId, AgencyA, c4, null, null, "PAT DOE", null, "12|3", null),
            new CitationOfficerProfile(JurisdictionId, AgencyA, restricted, null, null, "QUINN HIDDEN", null, "9999", null),
            new CitationOfficerProfile(JurisdictionId, AgencyB, theirs, null, null, "B OFFICER", null, "5555", null));
        db.Set<RestrictedRecord>().AddRange(
            new RestrictedRecord(restricted, JurisdictionId, AgencyA, RestrictableRecordTypes.Citation, RecordRestrictions.Juvenile, DateTime.UtcNow),
            new RestrictedRecord(restrictedIncident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Juvenile, DateTime.UtcNow));
        db.CaseFacts.AddRange(
            Case(k1, i1, incidentNumbers[i1], today, detective),
            Case(k2, i2, incidentNumbers[i2], today, gone),
            Case(k3, i3, incidentNumbers[i3], today, null),
            Case(k4, restrictedIncident, incidentNumbers[restrictedIncident], today, hidden));

        var state = new ReportFactsState(JurisdictionId, AgencyA, DateTime.UtcNow, ReportFactBuilder.Version);
        if (complete)
            state.CompleteFirstFill(DateTime.UtcNow);
        db.ReportFactsStates.Add(state);
        await db.SaveChangesAsync();
        return new Fixture(rivera, detective, gone, hidden, c3, c4, restricted);
    }

    private async Task<Guid> IssuedCitationAsync(Guid person, string number) => await IssuedCitationAsync(person, number, UserA, AgencyA);

    private async Task<Guid> IssuedCitationAsync(Guid person, string number, Guid author, Guid agency)
    {
        await using var db = CreateDb();
        var issuedAt = March3.ToDateTime(new TimeOnly(9, 0));
        var citation = new Citation(JurisdictionId, agency, "Speeding", issuedAt, number, null);
        var context = new UserModificationContext(author);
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
        await db.SaveChangesAsync();
        return citation.Id;
    }

    private CitationFact Citation(Guid id, long number, DateOnly date, string? officer) => new()
    {
        CitationId = id, JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = number, Status = nameof(RecordStatus.Open),
        IssueDate = date, IssueYear = date.Year, IssueMonth = date.Month, IssueDay = date.DayNumber, IssueHour = 9,
        IssuedAtUtc = date.ToDateTime(new TimeOnly(15, 0), DateTimeKind.Utc),
        OfficerKey = officer, AgeBand = ReportAgeBands.From35To44,
    };

    private CaseFact Case(Guid id, Guid incident, long number, DateOnly opened, Guid? investigator) => new()
    {
        CaseId = id, IncidentId = incident, JurisdictionId = JurisdictionId, AgencyId = AgencyA, IncidentRecordNumber = number,
        Status = (investigator is null ? CaseStatus.Unassigned : CaseStatus.Active).ToString(),
        OpenedDate = opened, OpenedYear = opened.Year, OpenedMonth = opened.Month, OpenedDay = opened.DayNumber, StatusChangedDate = opened,
        InvestigatorUserId = investigator,
    };

    private static IReadOnlySet<string> Without(IReadOnlySet<string> held, string permission) =>
        held.Where(p => p != permission).ToHashSet(StringComparer.Ordinal);
}

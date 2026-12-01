using System.Text.Json;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;

namespace Modules.Records.Application.Tests.Reports;

/// <summary>
/// The custom report builder's rules that need no database (roadmap 1.28, D22 to D25, D30): the allow-listed catalog, the
/// validation of a definition against it, and the run's audit row, which keeps the whole definition.
/// </summary>
public sealed class ReportBuilderRulesTests
{
    private static readonly ReportDefinitionValidator Validator = new();

    private static ReportDefinition Burglaries => new()
    {
        Source = C.Offenses,
        Rows = [C.FbiCategory],
        Columns = "period",
        Grouping = ReportPeriodGrouping.Month,
        Measures = [ReportMeasures.Offenses],
        Filters = [new ReportFilter(C.OffenseCode, ["220", "120"]), new ReportFilter(C.Zip, ["78701"])],
    };

    private static IReadOnlyList<string> Errors(ReportDefinition definition) =>
        Validator.Validate(definition).Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}").ToList();

    // ---- The catalog (D23) ----------------------------------------------------------------------------------------

    [Fact]
    public void Every_source_offers_its_measures_from_the_one_catalog_and_its_dates()
    {
        Assert.Equal(
            [C.Incidents, C.Offenses, C.Victims, C.Arrests, C.ArrestCharges, C.Citations, C.Violations, C.Cases],
            C.Sources.Select(s => s.Key));
        foreach (var source in C.Sources)
        {
            Assert.NotEmpty(source.DateFields);
            Assert.NotEmpty(source.Needs);
            Assert.All(source.Measures, m => Assert.NotNull(ReportMeasures.Find(m)));
            Assert.Equal(source.Fields.Count, source.Fields.Select(f => f.Key).Distinct().Count());
            Assert.All(source.Fields, f => Assert.True(f.Values is null || f.Values.Select(v => v.Key).Distinct().Count() == f.Values.Count, f.Key));
        }
    }

    [Fact]
    public void No_source_offers_a_name_an_identifier_typed_text_or_coordinates()
    {
        // D23, "Never offered": names, dates of birth, identifiers, narratives and other typed text, coordinates, a common
        // place name, an apartment or suite. Each field's key and label are checked for the words that would name them.
        string[] forbidden = ["name", "birth", "dob", "ssn", "licen", "plate", "vin", "serial", "narrative", "description", "comment",
            "coordinate", "latitude", "longitude", "place name", "apartment", "suite", "remark"];
        var offered = C.Sources.SelectMany(s => s.Fields).Select(f => (f.Key + " " + f.Label).ToLowerInvariant()).Distinct().ToList();
        foreach (var word in forbidden)
            Assert.DoesNotContain(offered, f => f.Contains(word) && !f.StartsWith("officer ", StringComparison.Ordinal));
        // The exact address is a row-level column only, never a dimension or filter, and needs location.read.
        var address = C.Sources.SelectMany(s => s.Fields).Where(f => f.Key == C.Address).ToList();
        Assert.NotEmpty(address);
        Assert.All(address, f => Assert.Equal(ReportFieldUses.Row, f.Uses));
        Assert.All(address, f => Assert.Contains(Abstractions.Permissions.LocationRead, f.Needs));
    }

    [Fact]
    public void The_fields_that_need_more_than_their_sources_read_say_so()
    {
        static IReadOnlyList<string> Needs(string source, string field) => C.Find(source)!.Field(field)!.Needs;
        Assert.Equal([Abstractions.Permissions.ReportsOfficer], Needs(C.Citations, C.Officer));
        Assert.Equal([Abstractions.Permissions.ReportsOfficer], Needs(C.Cases, C.Investigator));
        Assert.Equal([Abstractions.Permissions.RestrictedJuvenile], Needs(C.Arrests, C.AgeBand));
        Assert.Equal([Abstractions.Permissions.RestrictedJuvenile], Needs(C.Arrests, C.Juvenile));
        Assert.Equal([Abstractions.Permissions.IncidentRead], Needs(C.Arrests, C.LinkedIncident));
        Assert.Equal([Abstractions.Permissions.ArrestRead, Abstractions.Permissions.CitationRead], Needs(C.Incidents, C.Cleared));
        Assert.Equal([Abstractions.Permissions.CaseRead], Needs(C.Offenses, C.CaseStatus));
        Assert.Equal([Abstractions.Permissions.LocationRead], Needs(C.Incidents, C.Zip));
        Assert.Empty(Needs(C.Victims, C.AgeBand)); // a victim's age band is public-safe and needs nothing more
        Assert.True(C.Find(C.Citations)!.Field(C.Officer)!.ByNameOnly);
        Assert.True(C.Find(C.Violations)!.Field(C.DpsCode)!.TexasOnly);
        Assert.Equal([Abstractions.Permissions.IncidentRead, Abstractions.Permissions.CaseRead], C.Find(C.Cases)!.Needs);
    }

    public static TheoryData<string> SourceKeys => new(C.Sources.Select(s => s.Key));

    [Theory]
    [MemberData(nameof(SourceKeys))]
    public void Every_field_of_every_source_has_a_value_on_its_rows(string key)
    {
        // The catalog's metadata and the rows' reader cannot drift: each field reads on a row of its source.
        var source = C.Find(key)!;
        var record = new BuilderRecord
        {
            Fact = SampleFact(key),
            Record = new ReportRecordKey("Incident", Guid.NewGuid(), 1),
            Unit = "unit",
            Incident = "incident:1",
            Person = "person:1",
            Date = new DateOnly(2026, 3, 15),
            Hour = 14,
            LocationId = Guid.NewGuid(),
        };
        var lookups = new BuilderLookups { Today = new DateOnly(2026, 4, 1), StalledAfterDays = 30 };
        foreach (var field in source.Fields)
        {
            var values = BuilderFields.Read(field.Key, record, lookups);
            Assert.True(field.Key == C.CodeGroup || values.Count > 0, $"{key}.{field.Key} read no value.");
            if (field.Values is { } listed && field.Key is not (C.CodeGroup or C.Address))
                Assert.All(values, v => Assert.Contains(listed, l => l.Key == v));
        }
    }

    private static object SampleFact(string source) => source switch
    {
        C.Incidents => new IncidentFact { Status = "Open", ReviewStatus = ReviewStatuses.Approved, AreaZip = "78701" },
        C.Offenses => new OffenseFact
        {
            Status = "Open", OffenseCode = "13A", FbiCategory = NibrsOffenseGroups.Violent, CrimeAgainst = "Person",
            Weapons = "12 40", CriminalActivities = "J",
        },
        C.Victims => new VictimFact
        {
            Status = "Open", OffenseCode = "13A", FbiCategory = NibrsOffenseGroups.Violent, CrimeAgainst = "Person", VictimType = "I",
            AgeBand = ReportAgeBands.From18To24, RelationshipCategory = ReportRelationshipCategories.Stranger,
        },
        C.Arrests => new ArrestFact { Status = "Open", AgeBand = ReportAgeBands.From18To24, MostSeriousNibrsCode = "120" },
        C.ArrestCharges => new ArrestChargeFact { Status = "Open", AgeBand = ReportAgeBands.Unknown, NibrsCode = "90Z" },
        C.Citations => new CitationFact { Status = "Open", AgeBand = ReportAgeBands.Unknown, OfficerKey = "badge:1234", ViolationCount = 2 },
        C.Violations => new ViolationFact { Status = "Open", AgeBand = ReportAgeBands.Unknown },
        C.Cases => new CaseFact { Status = nameof(CaseStatus.Active), OpenedDate = new DateOnly(2026, 1, 1), AssignedDate = new DateOnly(2026, 2, 1) },
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    [Fact]
    public void An_offense_with_two_weapons_is_in_each_category_once()
    {
        var record = new BuilderRecord
        {
            Fact = new OffenseFact { OffenseCode = "13A", Weapons = "11 12 40" },
            Record = new ReportRecordKey("Incident", Guid.NewGuid(), 1), Unit = "u", Date = new DateOnly(2026, 3, 1),
        };
        Assert.Equal(["firearm", "personal"], BuilderFields.Read(C.Weapon, record, new BuilderLookups { Today = default, StalledAfterDays = 30 }));
    }

    // ---- Validation of a definition (D24) --------------------------------------------------------------------------

    [Fact]
    public void A_definition_from_the_catalog_is_valid() => Assert.Empty(Errors(Burglaries));

    public static TheoryData<string, ReportDefinition, string> Refused => new()
    {
        { "an unknown source", Burglaries with { Source = "property" }, "Source" },
        { "an unknown dimension", Burglaries with { Rows = ["officer-name"] }, "Rows" },
        { "a dimension of another source", Burglaries with { Rows = [C.Officer] }, "Rows" },
        { "three dimensions", Burglaries with { Rows = [C.FbiCategory, C.Zip], Columns = C.Status, Grouping = null }, "Rows" },
        { "a measure of another source", Burglaries with { Measures = [ReportMeasures.Arrests] }, "Measures" },
        { "no measure", Burglaries with { Measures = [] }, "Measures" },
        { "seven measures", Burglaries with { Measures = [.. Enumerable.Repeat(ReportMeasures.Offenses, 7)] }, "Measures" },
        { "an unknown date", Burglaries with { DateField = C.ArrestDate }, "DateField" },
        { "a grouping without a period", Burglaries with { Columns = null }, "Grouping" },
        { "an unknown filter field", Burglaries with { Filters = [new ReportFilter("narrative", ["gun"])] }, "Filters[0].Field" },
        { "a field that is no filter", Burglaries with { Filters = [new ReportFilter(C.HundredBlock, ["1200 block of MAIN ST"])] }, "Filters[0].Field" },
        { "a value the field does not take", Burglaries with { Filters = [new ReportFilter(C.FbiCategory, ["Violent", "Scary"])] }, "Filters[0].Values" },
        { "a code that is not Group A", Burglaries with { Filters = [new ReportFilter(C.OffenseCode, ["90Z"])] }, "Filters[0].Values" },
        { "a field filtered twice", Burglaries with { Filters = [new ReportFilter(C.Zip, ["78701"]), new ReportFilter(C.Zip, ["78702"])] }, "Filters" },
        { "a bar chart over two dimensions", Burglaries with { Rows = [C.FbiCategory, C.Zip], Columns = null, Grouping = null, Output = ReportOutput.BarChart }, "Output" },
        { "a line chart with no period", Burglaries with { Columns = null, Grouping = null, Output = ReportOutput.LineChart }, "Output" },
        { "a list of records with dimensions", Burglaries with { Output = ReportOutput.Rows, Measures = [], RowFields = [C.Zip] }, "Output" },
        { "a list of records with no columns", new ReportDefinition { Source = C.Arrests, Output = ReportOutput.Rows }, "RowFields" },
        { "a column no list may show", new ReportDefinition { Source = C.Arrests, Output = ReportOutput.Rows, RowFields = [C.Hour] }, "RowFields" },
        { "columns on a table", Burglaries with { RowFields = [C.Zip] }, "RowFields" },
        { "a sort by neither a dimension nor a measure", Burglaries with { SortBy = C.Zip }, "SortBy" },
        {
            "officers sorted by a count",
            new ReportDefinition { Source = C.Citations, Rows = [C.Officer], Measures = [ReportMeasures.Citations], SortBy = ReportMeasures.Citations, SortDescending = true },
            "SortBy"
        },
        { "a code group dimension with no group named", Burglaries with { Rows = [C.CodeGroup] }, "Filters" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void An_unknown_field_value_or_combination_is_refused(string what, ReportDefinition definition, string property)
    {
        var errors = Validator.Validate(definition).Errors;
        Assert.True(errors.Any(e => e.PropertyName == property), $"{what}: {string.Join("; ", errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}"))}");
    }

    [Fact]
    public void Officers_sort_by_name_and_count_nothing_else_differently()
    {
        var byName = new ReportDefinition
        {
            Source = C.Citations, Rows = [C.Officer], Columns = "period", Grouping = ReportPeriodGrouping.Month,
            Measures = [ReportMeasures.Citations], SortBy = C.Officer, SortDescending = true,
        };
        Assert.Empty(Errors(byName));
        // A measure sort is refused even when the officer is the columns, not the rows (D16).
        Assert.Contains(Errors(new ReportDefinition
        {
            Source = C.Citations, Rows = [C.Court], Columns = C.Officer, Measures = [ReportMeasures.Citations], SortBy = ReportMeasures.Citations,
        }), e => e.StartsWith("SortBy", StringComparison.Ordinal));
    }

    [Fact]
    public void A_list_sent_as_null_is_refused_not_read_as_empty()
    {
        Assert.Contains(Errors(Burglaries with { Filters = null! }), e => e.StartsWith("Filters:", StringComparison.Ordinal));
        Assert.Contains(Errors(Burglaries with { Rows = null! }), e => e.StartsWith("Rows:", StringComparison.Ordinal));
        Assert.Contains(Errors(Burglaries with { Measures = null! }), e => e.StartsWith("Measures:", StringComparison.Ordinal));
        Assert.Contains(Errors(Burglaries with { RowFields = null! }), e => e.StartsWith("RowFields:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(C.CodeGroup, "5D9A0E2B-6D52-4C4E-9B1E-3F0C2A1B7E10", "5d9a0e2b-6d52-4c4e-9b1e-3f0c2a1b7e10")]
    [InlineData(C.Court, " 5D9A0E2B-6D52-4C4E-9B1E-3F0C2A1B7E10 ", "5d9a0e2b-6d52-4c4e-9b1e-3f0c2a1b7e10")]
    [InlineData(C.ViolationCount, "02", "2")]
    [InlineData(C.Officer, "badge:abc|12", "badge:ABC/12")]
    [InlineData(C.ChargeLevel, "f2", "F2")]
    [InlineData(C.ChargeLevel, "felony", "Felony")]
    [InlineData(C.MostSeriousLevel, " MISDEMEANOR ", "Misdemeanor")]
    [InlineData(C.MostSeriousLevel, "m*", "M*")]
    [InlineData(C.Status, "Open", "Open")]
    [InlineData(C.Hour, ReportFieldDefinition.None, ReportFieldDefinition.None)]
    public void A_filter_value_is_matched_as_the_rows_spell_it(string field, string given, string matched) =>
        Assert.Equal([matched], BuilderRuns.Canonical(field, [given]));

    [Fact]
    public void A_citing_officers_key_and_a_charge_level_of_any_state_are_values_a_filter_takes()
    {
        // Officers are keyed as the facts key them (D16): a name record's id, or a badge of up to 50 characters.
        var byOfficer = new ReportDefinition
        {
            Source = C.Citations, Rows = [C.Officer], Measures = [ReportMeasures.Citations],
            Filters = [new ReportFilter(C.Officer, ["name:" + Guid.NewGuid().ToString("D"), "badge:" + new string('7', 50)])],
        };
        Assert.Empty(Errors(byOfficer));
        SavedReports.Checked(byOfficer.ToSaved());

        // A Texas agency's rows hold a DPS level code; every other agency's the level's name.
        var byLevel = new ReportDefinition
        {
            Source = C.ArrestCharges, Rows = [C.ChargeLevel], Measures = [ReportMeasures.ArrestCharges],
            Filters = [new ReportFilter(C.ChargeLevel, ["F1", "ms", "Felony", "misdemeanor"])],
        };
        Assert.Contains(Errors(byLevel), e => e.EndsWith("): ms.", StringComparison.Ordinal));
        Assert.Empty(Errors(byLevel with { Filters = [new ReportFilter(C.ChargeLevel, ["F1", "Felony", "misdemeanor"])] }));
    }

    [Fact]
    public void A_builder_run_takes_only_the_period_and_the_comparison()
    {
        var validator = new BuilderParametersValidator();
        var period = new ReportParameters { From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 3, 31), Comparison = ReportComparison.Both };
        Assert.True(validator.Validate(period).IsValid);
        Assert.False(validator.Validate(period with { Rows = "category" }).IsValid);
        Assert.False(validator.Validate(period with { DateBasis = ReportDateBasis.Entered }).IsValid);
        Assert.False(validator.Validate(period with { Grouping = ReportPeriodGrouping.Week }).IsValid);
        Assert.False(validator.Validate(period with { Areas = ["78701"] }).IsValid);
        Assert.False(validator.Validate(period with { Codes = ["120"] }).IsValid);
        Assert.False(validator.Validate(period with { OwningUnitIds = [Guid.NewGuid()] }).IsValid);
        Assert.False(validator.Validate(new ReportParameters()).IsValid);
    }

    [Fact]
    public void A_builder_reports_export_takes_one_report_and_the_builders_parameters()
    {
        // PR 7b: a saved report or a definition exports with the builder's parameters (the period and the comparison), as a
        // standard report exports with its own; a reference naming two reports, or a standard report's choice, is refused.
        var validator = new ExportReportResultCommandValidator();
        var period = new ReportParameters { Relative = ReportRelativePeriod.YearToDate };
        Assert.DoesNotContain(validator.Validate(new ExportReportResultCommand(new ReportReference(StandardReports.Offenses), ReportFileFormat.Csv, period)).Errors,
            e => e.PropertyName.StartsWith("Report", StringComparison.Ordinal));
        foreach (var builder in new[] { new ReportReference(SavedReportId: Guid.NewGuid()), new ReportReference(Definition: Burglaries) })
        {
            Assert.Empty(validator.Validate(new ExportReportResultCommand(builder, ReportFileFormat.Pdf, period)).Errors);
            Assert.Equal(["Parameters.Rows"], validator.Validate(new ExportReportResultCommand(builder, ReportFileFormat.Pdf, period with { Rows = "zip" }))
                .Errors.Select(e => e.PropertyName).Distinct());
            Assert.Equal(["Parameters"], validator.Validate(new ExportReportResultCommand(builder, ReportFileFormat.Csv)).Errors.Select(e => e.PropertyName).Distinct());
        }
        Assert.Equal(["Report"], validator.Validate(new ExportReportResultCommand(
            new ReportReference(StandardReports.Offenses, Definition: Burglaries), ReportFileFormat.Csv, period)).Errors
            .Select(e => e.PropertyName).Where(n => n == "Report").Distinct());
        Assert.Contains(validator.Validate(new ExportReportResultCommand(new ReportReference(SavedReportId: Guid.Empty), ReportFileFormat.Csv, period)).Errors,
            e => e.PropertyName == "Report.SavedReportId");
    }

    [Fact]
    public void A_definition_is_saved_and_read_back_unchanged()
    {
        var definition = Burglaries with { DateField = C.Entered, SortBy = C.FbiCategory, SortDescending = true };
        Assert.Equal(JsonSerializer.Serialize(definition), JsonSerializer.Serialize(ReportDefinition.FromSaved(definition.ToSaved())));
        Assert.Equal(ReportPeriodGrouping.Month, ReportDefinition.FromSaved((definition with { Grouping = null }).ToSaved()).Grouping);
    }

    // ---- The run's audit row (D30; the spec's Review, PR 2 item 13) --------------------------------------------------

    private static ReportDefinition Largest => new()
    {
        Source = C.ArrestCharges,
        Rows = [C.MostSeriousCategory, C.ChargeCategory],
        Columns = "period",
        Grouping = ReportPeriodGrouping.TwentyEightDays,
        Measures = [ReportMeasures.ArrestCharges],
        DateField = C.ArrestDate,
        // Every value of the filters the limits allow, with every character the values may hold together, over the most
        // fields: the most values carry the most quotes and commas.
        Filters = Enumerable.Range(0, SavedReports.MaxFilters)
            .Select(i => new ReportFilter($"field-{i:00}".PadRight(SavedReports.KeyMaxLength, 'f'),
                Enumerable.Range(0, i < 2 ? 5 : 4).Select(j => $"{i:00}{j}".PadRight(SavedReports.MaxFilterCharacters / SavedReports.MaxFilterValues, 'v')).ToList()))
            .ToList(),
        SortBy = ReportMeasures.ArrestCharges.PadRight(SavedReports.KeyMaxLength, 's'),
        SortDescending = true,
        Output = ReportOutput.Table,
    };

    [Fact]
    public void A_builder_run_keeps_every_filter_on_its_audit_row_even_the_largest()
    {
        var definition = Largest;
        Assert.Equal(SavedReports.MaxFilterValues, definition.Filters.Sum(f => f.Values.Count));
        Assert.Equal(SavedReports.MaxFilterCharacters, definition.Filters.SelectMany(f => f.Values).Sum(v => v.Length));
        Assert.True(SavedReports.MaxFilterCharacters / SavedReports.MaxFilterValues <= SavedReports.FilterValueMaxLength);
        var parameters = new ReportParameters
        {
            From = new DateOnly(2016, 1, 1), To = new DateOnly(2025, 12, 31), Comparison = ReportComparison.Both,
        };

        foreach (var json in new[]
                 {
                     AuditCriteria.Serialize(new RunReportDefinitionQuery(definition, parameters), new NoAuditIdentifierTokenizer()),
                     // A drill-down carries the definition one level deeper, in its reference.
                     AuditCriteria.Serialize(new GetReportCellRowsQuery(new ReportReference(Definition: definition), parameters,
                         new ReportCellReference(ReportMeasures.ArrestCharges, "total", null)), new NoAuditIdentifierTokenizer()),
                     // With the longest row and column keys a drill-down takes: two dimension values, a hundred block's.
                     AuditCriteria.Serialize(new GetReportCellRowsQuery(new ReportReference(Definition: definition), parameters,
                         new ReportCellReference(ReportMeasures.ArrestCharges, new string('r', ReportLimits.MaxCellRowLength),
                             new string('c', ReportLimits.MaxCellColumnLength))), new NoAuditIdentifierTokenizer()),
                     AuditCriteria.Serialize(new GetReportRowsQuery(new ReportReference(Definition: definition), parameters), new NoAuditIdentifierTokenizer()),
                 })
        {
            using var criteria = JsonDocument.Parse(json);
            Assert.False(criteria.RootElement.TryGetProperty("Truncated", out _), json);
            var kept = criteria.RootElement.TryGetProperty("Definition", out var direct)
                ? direct
                : criteria.RootElement.GetProperty("Report").GetProperty("Definition");
            var filters = kept.GetProperty("Filters").EnumerateArray().ToList();
            Assert.Equal(definition.Filters.Count, filters.Count);
            for (var i = 0; i < filters.Count; i++)
            {
                Assert.Equal(definition.Filters[i].Field, filters[i].GetProperty("Field").GetString());
                Assert.Equal(definition.Filters[i].Values, filters[i].GetProperty("Values").EnumerateArray().Select(v => v.GetString()));
            }
            Assert.Equal(definition.Rows, kept.GetProperty("Rows").EnumerateArray().Select(r => r.GetString()));
            Assert.Equal("TwentyEightDays", kept.GetProperty("Grouping").GetString());
        }
    }

    [Fact]
    public void Filter_values_and_cell_keys_are_counted_as_the_audit_row_writes_them()
    {
        // JSON written with the default encoder takes six characters for a letter outside ASCII or an apostrophe.
        Assert.Equal(6, SavedReports.WrittenLength("ñ"));
        Assert.Equal(6, SavedReports.WrittenLength("'"));
        Assert.Equal(5, SavedReports.WrittenLength("78701"));

        // Five cities of sixty letters outside ASCII are 1,800 characters on the audit row: refused, not cut from it.
        var cities = Burglaries with { Filters = [new ReportFilter(C.City, Enumerable.Range(0, 5).Select(i => new string('Ñ', 59) + (char)('A' + i)).ToList())] };
        Assert.Contains(Errors(cities), e => e.StartsWith("Filters:", StringComparison.Ordinal) && e.Contains("six", StringComparison.Ordinal));
        Assert.Throws<Modules.Records.Domain.Common.Exceptions.DomainException>(() => SavedReports.Checked(cities.ToSaved()));
        var cell = new GetReportCellRowsQueryValidator().Validate(new GetReportCellRowsQuery(
            new ReportReference(Definition: Burglaries), new ReportParameters { Relative = ReportRelativePeriod.YearToDate },
            new ReportCellReference(ReportMeasures.Offenses, new string('ñ', 100), null)));
        Assert.Contains(cell.Errors, e => e.PropertyName == "Cell.Row");
    }

    [Theory]
    [InlineData(C.Zip, "78701", true)]
    [InlineData(C.Zip, "78701-1234", true)]
    [InlineData(C.Zip, "787011234", false)]
    [InlineData(C.Zip, "123-45-6789", false)]
    [InlineData(C.Zip, "AUSTIN", false)]
    [InlineData(C.City, "St. Louis", true)]
    [InlineData(C.City, "O'Fallon", true)]
    [InlineData(C.City, "Española", true)]
    [InlineData(C.City, "512-555-0147", false)]
    public void An_area_value_has_the_shape_of_a_zip_code_or_a_city_name(string field, string value, bool accepted) =>
        Assert.Equal(accepted, C.Find(C.Offenses)!.Field(field)!.Accepts(value));

    // No value a filter takes has an SSN's (nine digits) or a phone number's (ten) shape, so a saved report's change row,
    // whose payload keeps its definition, holds none.
    [Theory]
    [InlineData(C.ArrestCharges, C.DpsCode, "13990001", true)]
    [InlineData(C.ArrestCharges, C.DpsCode, "123456789", false)]
    [InlineData(C.ArrestCharges, C.ChargeLevel, ReportFieldDefinition.None, true)]
    [InlineData(C.Arrests, C.MostSeriousLevel, ReportFieldDefinition.None, true)]
    [InlineData(C.Cases, C.Solvability, "4", true)]
    [InlineData(C.Cases, C.Solvability, "123456789", false)]
    [InlineData(C.Violations, C.ViolationCount, "2125550147", false)]
    public void A_coded_or_numeric_value_has_its_own_shape(string source, string field, string value, bool accepted) =>
        Assert.Equal(accepted, C.Find(source)!.Field(field)!.Accepts(value));

    [Fact]
    public void A_dps_code_group_holds_eight_digit_codes()
    {
        var validator = new Modules.Records.Application.Reports.Saved.SaveReportCodeGroupCommandValidator();
        var group = new Modules.Records.Application.Reports.Saved.SaveReportCodeGroupCommand(
            null, null, "Thefts", Modules.Records.Application.Reports.Saved.ReportCodeGroupKind.DpsOffense, ["13990001"]);
        Assert.True(validator.Validate(group).IsValid);
        Assert.False(validator.Validate(group with { Codes = ["123456789"] }).IsValid);
    }

    [Fact]
    public void A_container_costs_the_criteria_no_level_and_nothing_else_changes()
    {
        Assert.True(AuditCriteria.IsContainer(typeof(ReportDefinition)));
        Assert.True(AuditCriteria.IsContainer(typeof(ReportReference)));
        Assert.False(AuditCriteria.IsContainer(typeof(ReportParameters)));
        // A typed value in a kept text is still scrubbed, at any depth.
        var json = AuditCriteria.Serialize(new RunReportDefinitionQuery(
            Burglaries with { Filters = [new ReportFilter(C.Zip, ["123-45-6789"])] },
            new ReportParameters { Relative = ReportRelativePeriod.Last28Days }), new NoAuditIdentifierTokenizer());
        Assert.DoesNotContain("123-45-6789", json);
    }
}

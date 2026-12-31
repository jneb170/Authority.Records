using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;
using M = Modules.Records.Application.Reports.Measures.ReportMeasures;

namespace Modules.Records.Application.Reports.Builder;

/// <summary>
/// A builder definition's evaluation (roadmap 1.28, D22 to D24): the source's rows the reader may open, read once and
/// filtered, turned into the items each measure counts, with each row's dimension values as keys, for the same
/// <see cref="ReportTable"/> the standard reports use. So a figure and its drill-down select the very same items (D1,
/// D19), comparisons follow D4, and the limits are D34's.
/// </summary>
internal static class BuilderEvaluation
{
    /// <summary>The key of the one row of a definition with no row dimension.</summary>
    public const string AllRow = "all";

    /// <summary>Joins the values of a row's two dimensions into its key.</summary>
    public const char KeySeparator = '|';

    /// <summary>What an evaluation gives: the table and what its output says, and the rows it read with their lookups.</summary>
    public sealed record Evaluated(ReportEvaluation Evaluation, IReadOnlyList<BuilderRecord> Records, BuilderLookups Lookups, BuilderLabels Labels);

    public static async Task<Evaluated> EvaluateAsync(BuilderPlan plan, ReportRunContext run, CancellationToken cancellationToken)
    {
        var definition = plan.Definition;
        var records = await BuilderRecords.LoadAsync(plan, run, run.Period.Ranges, cancellationToken);
        var lookups = await LookupsAsync(plan, run, records, cancellationToken);
        var kept = Filtered(plan, records, lookups);

        var columnsAreDimension = definition.Columns is { } c && c != SavedReports.PeriodDimension ? c : null;
        var items = new List<ReportItem>();
        var overlap = false;
        foreach (var (record, source) in kept.Select((r, i) => (r, i)))
        {
            var rows = RowKeys(definition.Rows, record, lookups);
            var columns = columnsAreDimension is null ? [null] : BuilderFields.Read(columnsAreDimension, record, lookups).Cast<string?>().ToList();
            overlap |= rows.Count > 1 || columns.Count > 1;
            foreach (var measure in definition.Measures)
            {
                if (Counted(measure, record, lookups) is not { } counted)
                    continue;
                foreach (var row in rows)
                {
                    foreach (var column in columns)
                        items.Add(new ReportItem(measure, row, column, record.Date, record.Record, counted.Unit, counted.Value, counted.Detail ?? Detail(record), source));
                }
            }
        }

        var labels = await BuilderLabels.LoadAsync(plan, run, lookups, kept, cancellationToken);
        var rowHeadings = RowHeadings(plan, items.Select(i => i.Row), labels);
        var columnHeadings = columnsAreDimension is null
            ? []
            : Ordered(plan.Source.Field(columnsAreDimension)!, items.Select(i => i.Column!).Distinct(StringComparer.Ordinal), labels)
                .Select(k => new ReportHeading(k, labels.Label(columnsAreDimension, k)))
                .ToList();

        var current = kept.Where(r => run.Period.Current.Contains(r.Date)).ToList();
        var captions = CaptionsOf(plan, run, overlap).ToList();
        if (definition.Measures.Contains(M.Arrestees))
        {
            // The measure's own rule, as the standard report says it: an arrest with no linked name is one person.
            var unlinked = current.Where(r => r.Person?.StartsWith("arrest:", StringComparison.Ordinal) == true)
                .Select(r => r.Record.Id).Distinct().Count();
            if (unlinked > 0)
                captions.Add($"{unlinked} of the arrests counted have no linked name; each is counted as one person.");
        }
        return new Evaluated(new ReportEvaluation
        {
            Table = new ReportTable
            {
                Measures = definition.Measures,
                Rows = rowHeadings,
                ColumnKind = definition.Columns switch
                {
                    null => ReportColumnKind.None,
                    SavedReports.PeriodDimension => ReportColumnKind.Period,
                    _ => ReportColumnKind.Categorical,
                },
                Grouping = definition.Grouping ?? ReportPeriodGrouping.Month,
                CategoricalColumns = columnHeadings,
                Items = items,
                HasTotalRow = definition.Rows.Count > 0,
                CountsUnits = true,
            },
            Explained = definition.Measures,
            NotIncluded = plan.NotIncluded,
            Captions = captions,
            RowsOverlap = overlap,
            DateEstimated = current.Where(r => r.DateEstimated).Select(r => r.Record.Id).ToHashSet(),
            WaitingForReview = current.Where(r => r.AwaitingReview).Select(r => r.Record.Id).ToHashSet(),
        }, kept, lookups, labels);
    }

    /// <summary>The rows that pass every filter (D24): a value of the row's field is one of the filter's.</summary>
    public static IReadOnlyList<BuilderRecord> Filtered(BuilderPlan plan, IReadOnlyList<BuilderRecord> records, BuilderLookups lookups)
    {
        if (plan.Definition.Filters.Count == 0)
            return records;
        return records.Where(record => plan.Definition.Filters.All(filter =>
        {
            if (plan.Units(filter.Field) is { } units)
                return BuilderFields.Read(filter.Field, record, lookups)
                    .Any(v => units.Contains(v == ReportFieldDefinition.None ? null : Guid.Parse(v)));
            var wanted = plan.Filter(filter.Field)!;
            return BuilderFields.Read(filter.Field, record, lookups).Any(v => wanted.Contains(v, StringComparer.Ordinal));
        })).ToList();
    }

    /// <summary>A row's keys: one per pair of its dimensions' values (several where a dimension holds several values).</summary>
    private static IReadOnlyList<string> RowKeys(IReadOnlyList<string> dimensions, BuilderRecord record, BuilderLookups lookups)
    {
        IReadOnlyList<string> keys = [string.Empty];
        if (dimensions.Count == 0)
            return [AllRow];
        foreach (var dimension in dimensions)
        {
            var values = BuilderFields.Read(dimension, record, lookups);
            keys = keys.SelectMany(k => values.Select(v => k.Length == 0 ? v : k + KeySeparator + v)).ToList();
        }
        return keys;
    }

    /// <summary>What one row adds to <paramref name="measure"/>: the unit it counts, and the value a median reads; null for nothing.</summary>
    private static (string Unit, decimal? Value, string? Detail)? Counted(string measure, BuilderRecord record, BuilderLookups lookups)
    {
        switch (measure)
        {
            case M.IncidentsDistinct or M.VictimIncidents:
                return (record.Incident!, null, null);
            case M.Arrestees:
                return (record.Person!, null, null);
            case M.CasesMedianAge:
            {
                var fact = (CaseFact)record.Fact;
                var status = Enum.TryParse<CaseStatus>(fact.Status, out var s) ? s : (CaseStatus?)null;
                return CaseAges.Age(fact, status, lookups.Today.DayNumber) is { } age ? (record.Unit, age, $"{age} days") : null;
            }
            case M.CasesMedianFirstActivity:
                return CaseAges.FirstActivity((CaseFact)record.Fact) is { } days ? (record.Unit, days, $"{days} days to first activity") : null;
            default:
                return (record.Unit, null, null);
        }
    }

    /// <summary>What a drill-down row says was counted.</summary>
    private static string? Detail(BuilderRecord record) => record.Fact switch
    {
        OffenseFact o => ReportLabels.OffenseLabel(o.OffenseCode) + (o.Attempted ? " (attempted)" : string.Empty) + (o.Unfounded ? " (unfounded)" : string.Empty),
        VictimFact v => ReportLabels.OffenseLabel(v.OffenseCode) + ", a victim" + (v.Unfounded ? " (unfounded)" : string.Empty),
        CaseFact c => CaseStatuses.Label(c.Status),
        _ => null,
    };

    // ---- Rows, columns and their order ------------------------------------------------------------------------

    private static IReadOnlyList<ReportHeading> RowHeadings(BuilderPlan plan, IEnumerable<string> keys, BuilderLabels labels)
    {
        var definition = plan.Definition;
        var distinct = keys.Distinct(StringComparer.Ordinal).ToList();
        if (definition.Rows.Count == 0)
            return [new ReportHeading(AllRow, "All")];

        var fields = definition.Rows.Select(r => plan.Source.Field(r)!).ToList();
        // A sort by a dimension puts that dimension first; a sort by a measure is applied to the built rows (BuilderRuns).
        var sortedBy = definition.SortBy is { } sort ? definition.Rows.ToList().IndexOf(sort) : -1;
        var primary = Math.Max(0, sortedBy);
        var descending = sortedBy >= 0 && definition.SortDescending;
        var ranks = fields.Select(f => Rank(f, distinct.SelectMany(k => k.Split(KeySeparator)).Distinct(StringComparer.Ordinal), labels)).ToList();

        int RankOf(string key, int part) => ranks[part].TryGetValue(key.Split(KeySeparator)[part], out var rank) ? rank : int.MaxValue;
        var order = Enumerable.Range(0, fields.Count).OrderBy(i => i == primary ? 0 : 1).ToList();
        IOrderedEnumerable<string>? sorted = null;
        foreach (var part in order)
        {
            var reverse = descending && part == primary;
            sorted = sorted is null
                ? reverse ? distinct.OrderByDescending(k => RankOf(k, part)) : distinct.OrderBy(k => RankOf(k, part))
                : reverse ? sorted.ThenByDescending(k => RankOf(k, part)) : sorted.ThenBy(k => RankOf(k, part));
        }
        return sorted!.Select(k => new ReportHeading(k, RowLabel(definition.Rows, k, labels))).ToList();
    }

    private static string RowLabel(IReadOnlyList<string> dimensions, string key, BuilderLabels labels)
    {
        var parts = key.Split(KeySeparator);
        return string.Join(" · ", dimensions.Select((d, i) => labels.Label(d, parts[i])));
    }

    /// <summary>The values of a dimension in its own order (D24): a fixed list as listed, others by their labels, "none" last.</summary>
    private static IEnumerable<string> Ordered(ReportFieldDefinition field, IEnumerable<string> keys, BuilderLabels labels)
    {
        var ranks = Rank(field, keys.ToList(), labels);
        return ranks.OrderBy(r => r.Value).Select(r => r.Key);
    }

    private static Dictionary<string, int> Rank(ReportFieldDefinition field, IEnumerable<string> keys, BuilderLabels labels)
    {
        var list = keys.ToList();
        if (field.Values is { } values)
        {
            var listed = values.Select((v, i) => (v.Key, i)).ToDictionary(x => x.Key, x => x.i, StringComparer.Ordinal);
            return list.ToDictionary(k => k, k => listed.TryGetValue(k, out var i) ? i : values.Count, StringComparer.Ordinal);
        }
        static bool Special(string key) => key is ReportFieldDefinition.None or ReportLabels.UnreadableLocation or ReportLabels.NoArea;
        var numeric = field.Key is C.Solvability or C.ViolationCount;
        return list
            .OrderBy(k => Special(k) ? 1 : 0)
            .ThenBy(k => numeric && int.TryParse(k, out var n) ? n : 0)
            .ThenBy(k => labels.Label(field.Key, k), StringComparer.OrdinalIgnoreCase)
            .ThenBy(k => k, StringComparer.Ordinal)
            .Select((k, i) => (k, i))
            .ToDictionary(x => x.k, x => x.i, StringComparer.Ordinal);
    }

    // ---- What the output says ------------------------------------------------------------------------------

    internal static IReadOnlyList<string> CaptionsOf(BuilderPlan plan, ReportRunContext run, bool overlap)
    {
        var used = plan.FieldsUsed;
        var captions = new List<string>();
        if (used.Contains(C.Officer))
        {
            // D16: whatever the definition, officer counts carry the agency's caption, and Texas's for a Texas agency.
            captions.Add("Citation counts are not a quota or a measure of officer performance.");
            if (run.Settings.State.TrafficCitationQuotaCaption is { } law)
                captions.Add(law);
        }
        if (used.Contains(C.Investigator))
            captions.Add("Caseload is not comparable across case types: twelve homicides and twelve bicycle thefts are not equal work.");
        if (BuilderRecords.Unfounded(plan) is not false && plan.Source.Key is C.Offenses or C.Victims)
            captions.Add("Unfounded offenses are included, as the filter asks, and each is labelled unfounded.");
        if (used.Contains(C.FamilyViolence))
            captions.Add(ReportLabels.FamilyViolenceRule(run.Settings.State));
        if (overlap)
            captions.Add("A record with several values of a dimension is in each of their rows or columns, so they add up to more than the total; the total counts each once.");
        foreach (var group in plan.CodeGroups)
            captions.Add($"Code group \"{group.Name}\" ({(group.Kind == ReportCodeGroupKinds.Nibrs ? "NIBRS codes" : "DPS offense codes")}): {string.Join(", ", group.Codes.Order(StringComparer.Ordinal))}.");
        return captions;
    }

    // ---- What a run reads beside the facts ---------------------------------------------------------------------

    internal static async Task<BuilderLookups> LookupsAsync(BuilderPlan plan, ReportRunContext run, IReadOnlyList<BuilderRecord> records, CancellationToken cancellationToken)
    {
        var used = plan.FieldsUsed;
        var db = run.Db;
        var access = run.Access;

        IReadOnlySet<Guid> unreadable = new HashSet<Guid>();
        if (used.Overlaps([C.Zip, C.City, C.HundredBlock, C.Address]))
            unreadable = await ReportLabels.UnreadableLocationsAsync(run, records.Select(r => r.LocationId), cancellationToken);

        var incidents = used.Contains(C.Cleared) || used.Contains(C.CaseStatus)
            ? records.Select(r => r.Fact).OfType<IncidentFactColumns>().Select(f => f.IncidentId).Distinct().ToList()
            : [];
        var clearance = new Dictionary<Guid, string>();
        if (used.Contains(C.Cleared) && incidents.Count > 0)
        {
            // D7, D11: cleared by arrest for this reader only through an arrest or citation they may open.
            foreach (var id in await db.ClearanceFacts.AsNoTracking().WhereVisibleTo(db, access)
                         .Where(c => incidents.Contains(c.IncidentId)).Select(c => c.IncidentId).Distinct().ToListAsync(cancellationToken))
                clearance[id] = "arrest";
        }
        var cases = new Dictionary<Guid, string>();
        if (used.Contains(C.CaseStatus) && incidents.Count > 0)
        {
            foreach (var row in await db.CaseFacts.AsNoTracking().WhereVisibleTo(db, access)
                         .Where(c => incidents.Contains(c.IncidentId)).Select(c => new { c.IncidentId, c.Status }).ToListAsync(cancellationToken))
                cases[row.IncidentId] = row.Status;
        }

        var arrests = records.Select(r => r.Fact).OfType<ArrestFactColumns>().Select(a => a.ArrestId).Distinct().ToList();
        IReadOnlySet<Guid> juvenile = used.Contains(C.Juvenile) ? await FactRows.JuvenileAsync(run, arrests, cancellationToken) : new HashSet<Guid>();
        var linked = new HashSet<Guid>();
        if (used.Contains(C.LinkedIncident) && arrests.Count > 0)
        {
            // D23: "linked to an incident" through the incidents the reader may open, never one they may not.
            var visible = db.Incidents.WhereVisibleTo(access).Select(i => i.Id);
            linked = (await db.IncidentArrestLinks.AsNoTracking()
                .Where(l => arrests.Contains(l.ArrestId) && visible.Contains(l.IncidentId))
                .Select(l => l.ArrestId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        }

        var needing = new HashSet<Guid>();
        if (used.Contains(C.NeedsCorrection))
        {
            var citations = records.Select(r => r.Fact).OfType<CitationFactColumns>().Select(c => c.CitationId).Distinct().ToList();
            var issuedNeeding = CitationIssueReadiness.IssuedNeedingCorrection(db);
            needing = (await issuedNeeding.Where(id => citations.Contains(id)).ToListAsync(cancellationToken)).ToHashSet();
        }

        var statutes = new Dictionary<Guid, string>();
        if (used.Contains(C.Statute))
        {
            var charges = records.Select(r => r.ChargeId).OfType<Guid>().Distinct().ToList();
            foreach (var charge in await db.Charges.AsNoTracking().IgnoreQueryFilters()
                         .Where(c => charges.Contains(c.Id) && c.JurisdictionId == run.JurisdictionId)
                         .Select(c => new { c.Id, c.StatuteCitation }).ToListAsync(cancellationToken))
            {
                if (!string.IsNullOrWhiteSpace(charge.StatuteCitation))
                    statutes[charge.Id] = charge.StatuteCitation.Trim().Replace(KeySeparator, '/');
            }
        }

        return new BuilderLookups
        {
            UnreadableLocations = unreadable,
            ClearanceByIncident = clearance,
            CaseByIncident = cases,
            Juvenile = juvenile,
            LinkedToIncident = linked,
            NeedingCorrection = needing,
            Statutes = statutes,
            CodeGroups = plan.CodeGroups,
            Today = run.Period.Today,
            StalledAfterDays = run.Settings.CaseStalledAfterDays,
        };
    }
}

/// <summary>
/// The labels of the dimension values and row-level columns a run shows, read when it runs (D16: an officer as printed on
/// the latest citation counted; a unit, a charge, a court by their current names).
/// </summary>
internal sealed class BuilderLabels
{
    private readonly Dictionary<(string Field, string Key), string> _labels = new();

    public string Label(string field, string key)
    {
        if (_labels.TryGetValue((field, key), out var label))
            return label;
        var definition = ReportFieldCatalog.Sources.SelectMany(s => s.Fields).FirstOrDefault(f => f.Key == field);
        if (definition?.Values?.FirstOrDefault(v => v.Key == key) is { } value)
            return value.Label;
        return key switch
        {
            ReportLabels.NoLocation when field is C.Zip or C.City or C.HundredBlock or C.Address => "No location",
            ReportLabels.UnreadableLocation => "Location not readable",
            ReportLabels.NoArea => field switch
            {
                C.Zip => "No ZIP code recorded",
                C.City => "No city recorded",
                _ => "No block recorded",
            },
            ReportFieldDefinition.None => field switch
            {
                C.OwningUnit or C.AssignedUnit => "No unit",
                C.MostSeriousCharge => "Most serious charge not decided",
                C.Investigator => "No investigator assigned",
                C.Court => "No court recorded",
                _ => "Not recorded",
            },
            _ when field is C.OffenseCode or C.NibrsCode or C.MostSeriousNibrsCode or C.NibrsArrestOffense => ReportLabels.OffenseLabel(key),
            _ => key,
        };
    }

    public static async Task<BuilderLabels> LoadAsync(
        BuilderPlan plan, ReportRunContext run, BuilderLookups lookups, IReadOnlyList<BuilderRecord> records, CancellationToken cancellationToken)
    {
        var labels = new BuilderLabels();
        var shown = plan.Definition.Rows.Append(plan.Definition.Columns).Concat(plan.RowFields).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var db = run.Db;

        HashSet<Guid> Ids(string field) => records.SelectMany(r => BuilderFields.Read(field, r, lookups))
            .Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>().ToHashSet();

        foreach (var field in shown.Intersect([C.OwningUnit, C.AssignedUnit]))
        {
            var ids = Ids(field);
            foreach (var unit in await db.OrgUnits.AsNoTracking().Where(u => u.AgencyId == run.AgencyId && ids.Contains(u.Id))
                         .Select(u => new { u.Id, u.Name }).ToListAsync(cancellationToken))
                labels._labels[(field, unit.Id.ToString("D"))] = unit.Name;
        }
        foreach (var field in shown.Intersect([C.MostSeriousCharge, C.Charge]))
        {
            foreach (var (id, label) in await StandardReportEvaluators.ChargeLabelsAsync(run, Ids(field).Select(i => (Guid?)i), cancellationToken))
                labels._labels[(field, id.ToString("D"))] = label;
        }
        if (shown.Contains(C.Court))
        {
            var ids = Ids(C.Court);
            foreach (var court in await db.PicklistItems.AsNoTracking().Where(p => p.JurisdictionId == run.JurisdictionId && ids.Contains(p.Id))
                         .Select(p => new { p.Id, p.Label }).ToListAsync(cancellationToken))
                labels._labels[(C.Court, court.Id.ToString("D"))] = court.Label;
        }
        if (shown.Contains(C.Officer))
        {
            var citations = records.Select(r => r.Fact).OfType<CitationFactColumns>().Select(c => c.CitationId);
            foreach (var (key, label) in await StandardReportEvaluators.OfficerLabelsAsync(run, citations, cancellationToken))
                labels._labels[(C.Officer, key.Replace(BuilderEvaluation.KeySeparator, '/'))] = label;
        }
        if (shown.Contains(C.Investigator))
        {
            var ids = Ids(C.Investigator).ToList();
            var names = await ReportPeople.InvestigatorNamesAsync(run.Users, ids, run.JurisdictionId, cancellationToken);
            foreach (var id in ids)
                labels._labels[(C.Investigator, id.ToString("D"))] = names.TryGetValue(id, out var name) ? name : "A former user";
        }
        foreach (var group in plan.CodeGroups)
            labels._labels[(C.CodeGroup, group.Id.ToString("D"))] = group.Name;
        return labels;
    }

    /// <summary>
    /// The exact addresses of <paramref name="locations"/> (D23: internal row-level output only, with <c>location.read</c>):
    /// the street line (an intersection's two streets), city and ZIP code, never the apartment or suite, a place's name or
    /// description, or the coordinates: a place with no street shows its city and ZIP code alone.
    /// </summary>
    public async Task LoadAddressesAsync(ReportRunContext run, IReadOnlyCollection<Guid> locations, CancellationToken cancellationToken)
    {
        if (locations.Count == 0)
            return;
        var rows = await run.Db.Locations.AsNoTracking().Where(l => locations.Contains(l.Id))
            .Select(l => new
            {
                l.Id, l.StreetNumber, l.PreDirectionId, l.StreetAddress, l.StreetTypeId, l.PostDirectionId,
                l.CrossPreDirectionId, l.CrossStreetName, l.CrossStreetTypeId, l.CrossPostDirectionId, l.City, l.Zip,
            })
            .ToListAsync(cancellationToken);
        var picklistIds = rows.SelectMany(l => new[]
            {
                l.PreDirectionId, l.StreetTypeId, l.PostDirectionId, l.CrossPreDirectionId, l.CrossStreetTypeId, l.CrossPostDirectionId,
            }).OfType<Guid>().Distinct().ToList();
        var picklist = picklistIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await run.Db.PicklistItems.AsNoTracking().Where(p => p.JurisdictionId == run.JurisdictionId && picklistIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
        string? Of(Guid? id) => id is { } value && picklist.TryGetValue(value, out var label) ? label : null;
        foreach (var l in rows)
        {
            var street = LocationAddressFormatter.Intersection(
                LocationAddressFormatter.StreetLine(l.StreetNumber, Of(l.PreDirectionId), l.StreetAddress, Of(l.StreetTypeId), Of(l.PostDirectionId)),
                LocationAddressFormatter.StreetLine(null, Of(l.CrossPreDirectionId), l.CrossStreetName, Of(l.CrossStreetTypeId), Of(l.CrossPostDirectionId)));
            var cityZip = string.Join(' ', new[] { l.City, l.Zip }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
            _labels[(C.Address, l.Id.ToString("D"))] = string.Join(", ", new[] { street, cityZip }.Where(p => p.Length > 0));
        }
    }
}

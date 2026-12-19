using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using static Modules.Records.Application.Reports.Standard.ReportLabels;
using M = Modules.Records.Application.Reports.Measures.ReportMeasures;

namespace Modules.Records.Application.Reports.Standard;

/// <summary>
/// The standard reports' evaluations (D14 to D18): each reads its fact rows through <see cref="FactRows"/> and turns them
/// into the items its measures count. The same evaluation serves the figures and their drill-down, so a cell's drill-down
/// lists exactly the rows it counted (D19).
/// </summary>
internal static class StandardReportEvaluators
{
    public static Task<ReportEvaluation> EvaluateAsync(
        StandardReportDefinition report, ReportChoices choices, ReportRunContext run, CancellationToken cancellationToken) => report.Key switch
    {
        StandardReports.Offenses => OffensesAsync(choices, run, cancellationToken),
        StandardReports.ArrestsByCharge => ArrestsAsync(choices, run, cancellationToken),
        StandardReports.CitationsByOfficer => CitationsAsync(choices, run, cancellationToken),
        StandardReports.CaseWorkload => CasesAsync(choices, run, cancellationToken),
        StandardReports.Clearance => ClearanceAsync(choices, run, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(report), report.Key, "Not a standard report with figures."),
    };

    // ---------------------------------------------------------------------------------------------
    // Offenses by period and area (D18)
    // ---------------------------------------------------------------------------------------------

    private static async Task<ReportEvaluation> OffensesAsync(ReportChoices choices, ReportRunContext run, CancellationToken cancellationToken)
    {
        var basis = choices.DateBasis ?? ReportDateBasis.Occurred;
        var ranges = run.Period.Ranges;
        var measure = choices.Measure;
        IReadOnlyList<string> measures = measure == M.Offenses && choices.Split == ReportDimensions.AttemptedCompleted
            ? [M.OffensesCompleted, M.OffensesAttempted]
            : [measure];

        var offenses = measure is M.Victims ? [] : await FactRows.OffensesAsync(run, ranges, basis, cancellationToken);
        var victims = measure is M.Victims or M.OffensesNibrsConvention ? await FactRows.VictimsAsync(run, ranges, basis, cancellationToken) : [];
        var unreadable = UsesArea(choices)
            ? await UnreadableLocationsAsync(run, offenses.Select(o => o.LocationId).Concat(victims.Select(v => v.LocationId)), cancellationToken)
            : new HashSet<Guid>();

        string Dimension(string dimension, string code, string category, string crimeAgainst, bool familyViolence, Guid? location, string? zip, string? city) => dimension switch
        {
            ReportDimensions.Category => category,
            ReportDimensions.Code => code,
            ReportDimensions.CrimeAgainst => crimeAgainst,
            ReportDimensions.FamilyViolence => IsFamilyViolenceOffense(familyViolence, code) ? ReportDimensions.FamilyViolence : "other",
            ReportDimensions.Zip => AreaKey(location, zip, unreadable),
            ReportDimensions.City => AreaKey(location, city, unreadable),
            _ => string.Empty,
        };
        string? Column(OffenseRow o) => choices.Columns is ReportDimensions.Zip or ReportDimensions.City
            ? Dimension(choices.Columns, o.OffenseCode, o.FbiCategory, o.CrimeAgainst, o.FamilyViolence, o.LocationId, o.AreaZip, o.AreaCity)
            : null;
        string? VictimColumn(VictimRow v) => choices.Columns is ReportDimensions.Zip or ReportDimensions.City
            ? Dimension(choices.Columns, v.OffenseCode, v.FbiCategory, v.CrimeAgainst, v.FamilyViolence, v.LocationId, v.AreaZip, v.AreaCity)
            : null;

        var items = new List<ReportItem>();
        foreach (var o in offenses.Where(o => IsGroupA(o.OffenseCode)))
        {
            var row = Dimension(choices.Rows, o.OffenseCode, o.FbiCategory, o.CrimeAgainst, o.FamilyViolence, o.LocationId, o.AreaZip, o.AreaCity);
            var record = Incident(o.IncidentId, o.RecordNumber);
            var incident = "incident:" + o.IncidentId;
            var detail = OffenseLabel(o.OffenseCode) + (o.Attempted ? " (attempted)" : string.Empty);
            void Add(string key) => items.Add(new ReportItem(key, row, Column(o), o.Date, record, incident + ":" + o.OffenseCode, Detail: detail));
            switch (measure)
            {
                case M.Offenses when measures.Count == 2:
                    Add(o.Attempted ? M.OffensesAttempted : M.OffensesCompleted);
                    break;
                case M.Offenses:
                    Add(M.Offenses);
                    break;
                case M.IncidentsDistinct:
                    items.Add(new ReportItem(M.IncidentsDistinct, row, Column(o), o.Date, record, incident, Detail: detail));
                    break;
                case M.OffensesNibrsConvention when o.CrimeAgainst != "Person":
                    Add(M.OffensesNibrsConvention);
                    break;
            }
        }
        foreach (var v in victims.Where(v => IsGroupA(v.OffenseCode)))
        {
            if (measure == M.OffensesNibrsConvention && v.CrimeAgainst != "Person")
                continue;
            var row = Dimension(choices.Rows, v.OffenseCode, v.FbiCategory, v.CrimeAgainst, v.FamilyViolence, v.LocationId, v.AreaZip, v.AreaCity);
            items.Add(new ReportItem(measure == M.Victims ? M.Victims : M.OffensesNibrsConvention, row, VictimColumn(v), v.Date,
                Incident(v.IncidentId, v.RecordNumber), $"victim:{v.VictimId}:{v.OffenseCode}", Detail: OffenseLabel(v.OffenseCode) + ", a victim"));
        }

        var rowKeys = items.Select(i => i.Row).ToList();
        var rows = choices.Rows switch
        {
            ReportDimensions.Category => Categories,
            ReportDimensions.Code => rowKeys.Distinct().Order(StringComparer.Ordinal).Select(k => new ReportHeading(k, OffenseLabel(k))).ToList(),
            ReportDimensions.CrimeAgainst => rowKeys.Distinct().Order(StringComparer.Ordinal).Select(k => new ReportHeading(k, CrimeAgainstLabel(k))).ToList(),
            ReportDimensions.FamilyViolence =>
            [
                new ReportHeading(ReportDimensions.FamilyViolence, "Family violence"),
                new ReportHeading("other", "Not family violence"),
            ],
            _ => Areas(rowKeys, choices.Rows),
        };

        var current = items.Where(i => run.Period.Current.Contains(i.Date!.Value)).ToList();
        var incidentsCounted = current.Select(i => i.Record.Id).ToHashSet();
        var captions = new List<string>();
        if (choices.Rows == ReportDimensions.FamilyViolence)
            captions.Add(FamilyViolenceRule(run.Settings.State));
        var estimated = basis == ReportDateBasis.Occurred
            ? offenses.Where(o => o.OccurredEstimated && incidentsCounted.Contains(o.IncidentId)).Select(o => o.IncidentId)
                .Concat(victims.Where(v => v.OccurredEstimated && incidentsCounted.Contains(v.IncidentId)).Select(v => v.IncidentId)).ToHashSet()
            : [];
        var waiting = offenses.Where(o => o.AwaitingReview && incidentsCounted.Contains(o.IncidentId)).Select(o => o.IncidentId)
            .Concat(victims.Where(v => v.AwaitingReview && incidentsCounted.Contains(v.IncidentId)).Select(v => v.IncidentId)).ToHashSet();

        return new ReportEvaluation
        {
            Table = new ReportTable
            {
                Measures = measures,
                Rows = rows,
                ColumnKind = ColumnKindOf(choices.Columns),
                Grouping = choices.Grouping ?? ReportPeriodGrouping.Month,
                CategoricalColumns = choices.Columns is ReportDimensions.Zip or ReportDimensions.City
                    ? Areas(items.Select(i => i.Column!), choices.Columns)
                    : [],
                Items = items,
            },
            Explained = measures,
            Captions = captions,
            // An incident with offenses in two categories is in both rows; a victim of two offenses too.
            RowsOverlap = measure == M.IncidentsDistinct && choices.Rows is not (ReportDimensions.Zip or ReportDimensions.City),
            DateEstimated = estimated,
            WaitingForReview = waiting,
        };
    }

    // ---------------------------------------------------------------------------------------------
    // Arrests by charge (D8)
    // ---------------------------------------------------------------------------------------------

    private static async Task<ReportEvaluation> ArrestsAsync(ReportChoices choices, ReportRunContext run, CancellationToken cancellationToken)
    {
        var measure = choices.Measure;
        var ranges = run.Period.Ranges;
        var rowsRead = measure == M.ArrestCharges
            ? await FactRows.ArrestChargesAsync(run, ranges, cancellationToken)
            : await FactRows.ArrestsAsync(run, ranges, cancellationToken);
        var split = choices.Split == ReportDimensions.JuvenileAdult;
        var juvenile = split ? await FactRows.JuvenileAsync(run, rowsRead.Select(r => r.ArrestId).Distinct().ToList(), cancellationToken) : new HashSet<Guid>();
        var unreadable = UsesArea(choices)
            ? await UnreadableLocationsAsync(run, rowsRead.Select(r => r.LocationId), cancellationToken)
            : new HashSet<Guid>();

        string Row(ArrestRow a) => choices.Rows switch
        {
            ReportDimensions.Charge => a.ChargeId?.ToString("D") ?? NotRecorded,
            ReportDimensions.Level => a.Level ?? NotRecorded,
            ReportDimensions.NibrsCategory => a.NibrsCode is not { } code ? NotRecorded
                : IsGroupA(code) ? NibrsOffenseGroups.CategoryOf(code)
                : "group-b",
            _ => a.NibrsArrestOffenseCode ?? NotRecorded,
        };
        string? Column(ArrestRow a) => choices.Columns switch
        {
            ReportDimensions.Zip => AreaKey(a.LocationId, a.AreaZip, unreadable),
            ReportDimensions.City => AreaKey(a.LocationId, a.AreaCity, unreadable),
            _ => null,
        };

        // Every row names its charge in the drill-down, whatever the rows are.
        var chargeLabels = await ChargeLabelsAsync(run, rowsRead.Select(r => r.ChargeId), cancellationToken);
        string ChargeText(Guid? id) => id is { } c && chargeLabels.TryGetValue(c, out var label) ? label : "Most serious charge not decided";

        var items = new List<ReportItem>();
        foreach (var a in rowsRead)
        {
            var record = Arrest(a.ArrestId, a.RecordNumber);
            var key = measure switch
            {
                M.ArrestCharges => M.ArrestCharges,
                M.Arrestees => M.Arrestees,
                _ when split => juvenile.Contains(a.ArrestId) ? M.ArrestsJuvenile : M.ArrestsAdult,
                _ => M.Arrests,
            };
            var unit = measure switch
            {
                M.ArrestCharges => $"charge:{a.ArrestId}:{a.ChargeId}",
                M.Arrestees => a.PersonNameId is { } person ? "person:" + person : "arrest:" + a.ArrestId,
                _ => "arrest:" + a.ArrestId,
            };
            items.Add(new ReportItem(key, Row(a), Column(a), a.Date, record, unit, Detail: ChargeText(a.ChargeId)));
        }

        var rowKeys = items.Select(i => i.Row).ToList();
        var rows = choices.Rows switch
        {
            ReportDimensions.Charge => ByLabel(rowKeys, k => Guid.TryParse(k, out var id) ? ChargeText(id) : k,
                measure == M.ArrestCharges ? "Charge not recorded" : "Most serious charge not decided"),
            ReportDimensions.Level => ByLabel(rowKeys, k => k, "Level not recorded"),
            ReportDimensions.NibrsCategory => [.. Categories, new ReportHeading("group-b", "Group B offenses"), new ReportHeading(NotRecorded, "No NIBRS code")],
            _ => ByLabel(rowKeys, OffenseLabel, "No NIBRS arrest offense recorded"),
        };
        IReadOnlyList<string> measures = measure == M.Arrests && split ? [M.ArrestsAdult, M.ArrestsJuvenile] : [measure];

        var captions = new List<string>();
        if (measure == M.ArrestCharges)
            captions.Add("An arrest with three charges counts three times.");
        if (measure == M.Arrestees)
        {
            var unlinked = items.Where(i => i.Date is { } d && run.Period.Current.Contains(d) && i.Unit.StartsWith("arrest:", StringComparison.Ordinal)).Count();
            if (unlinked > 0)
                captions.Add($"{unlinked} of the arrests counted have no linked name; each is counted as one person.");
        }

        return new ReportEvaluation
        {
            Table = new ReportTable
            {
                Measures = measures,
                Rows = rows,
                ColumnKind = ColumnKindOf(choices.Columns),
                Grouping = choices.Grouping ?? ReportPeriodGrouping.Month,
                CategoricalColumns = choices.Columns is ReportDimensions.Zip or ReportDimensions.City
                    ? Areas(items.Select(i => i.Column!), choices.Columns)
                    : [],
                Items = items,
            },
            Explained = measures,
            Captions = captions,
            // A person arrested twice under two charges is in both rows.
            RowsOverlap = measure == M.Arrestees,
        };
    }

    internal static async Task<IReadOnlyDictionary<Guid, string>> ChargeLabelsAsync(ReportRunContext run, IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        if (wanted.Count == 0)
            return new Dictionary<Guid, string>();
        var charges = await run.Db.Charges.AsNoTracking().IgnoreQueryFilters()
            .Where(c => wanted.Contains(c.Id) && c.JurisdictionId == run.JurisdictionId)
            .Select(c => new { c.Id, c.OffenseName, c.StatuteCitation })
            .ToListAsync(cancellationToken);
        return charges.ToDictionary(c => c.Id, c => DTOs.ChargeLabels.Named(c.OffenseName, c.StatuteCitation));
    }

    // ---------------------------------------------------------------------------------------------
    // Citations by officer (D16)
    // ---------------------------------------------------------------------------------------------

    private static async Task<ReportEvaluation> CitationsAsync(ReportChoices choices, ReportRunContext run, CancellationToken cancellationToken)
    {
        var ranges = run.Period.Ranges;
        var citations = await FactRows.CitationsAsync(run, ranges, cancellationToken);
        var violations = await FactRows.ViolationsAsync(run, ranges, cancellationToken);

        var items = new List<ReportItem>();
        foreach (var c in citations)
            items.Add(new ReportItem(M.Citations, c.OfficerKey ?? NotRecorded, null, c.Date, Citation(c.CitationId, c.RecordNumber), "citation:" + c.CitationId));
        foreach (var v in violations)
            items.Add(new ReportItem(M.Violations, v.OfficerKey ?? NotRecorded, null, v.Date, Citation(v.CitationId, v.RecordNumber), $"violation:{v.CitationId}:{v.ChargeId}"));

        var labels = await OfficerLabelsAsync(run, citations.Select(c => c.CitationId).Concat(violations.Select(v => v.CitationId)), cancellationToken);
        // D16: sorted by the officer's label, never by count; no rank, no "top N", no target.
        var rows = ByLabel(items.Select(i => i.Row), key => labels.TryGetValue(key, out var label) ? label : key, "Not recorded");

        var captions = new List<string> { "Citation counts are not a quota or a measure of officer performance." };
        if (run.Settings.State.TrafficCitationQuotaCaption is { } law)
            captions.Add(law);

        return new ReportEvaluation
        {
            Table = new ReportTable
            {
                Measures = [M.Citations, M.Violations],
                Rows = rows,
                ColumnKind = ColumnKindOf(choices.Columns),
                Grouping = choices.Grouping ?? ReportPeriodGrouping.Month,
                Items = items,
            },
            Explained = [M.Citations, M.Violations],
            Captions = captions,
        };
    }

    /// <summary>
    /// Each officer key's label, read when the report runs (D16): the officer as printed on the latest of the citations
    /// counted that carries the key, with the badge or identifier. The typed name is never the key, so two spellings
    /// under one badge are one row, labelled by the latest.
    /// </summary>
    internal static Task<IReadOnlyDictionary<string, string>> OfficerLabelsAsync(
        ReportRunContext run, IEnumerable<Guid> citationIds, CancellationToken cancellationToken) =>
        OfficerLabelsAsync(run.Db, citationIds, cancellationToken);

    /// <inheritdoc cref="OfficerLabelsAsync(ReportRunContext, IEnumerable{Guid}, CancellationToken)"/>
    internal static async Task<IReadOnlyDictionary<string, string>> OfficerLabelsAsync(
        IApplicationDbContext db, IEnumerable<Guid> citationIds, CancellationToken cancellationToken)
    {
        var ids = citationIds.Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<string, string>();
        var profiles = await db.CitationOfficerProfiles.AsNoTracking()
            .Where(p => ids.Contains(p.CitationId))
            .Join(db.Citations.AsNoTracking(), p => p.CitationId, c => c.Id,
                (p, c) => new { p.SourceNameId, p.BadgeOrIdentifier, p.OfficerName, c.RecordNumber })
            .ToListAsync(cancellationToken);
        return profiles
            .Select(p => (Key: ReportFactBuilder.OfficerKey(p.SourceNameId, p.BadgeOrIdentifier), p.OfficerName, p.BadgeOrIdentifier, p.RecordNumber))
            .Where(p => p.Key is not null)
            .GroupBy(p => p.Key!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g =>
            {
                var latest = g.MaxBy(p => p.RecordNumber);
                var name = string.IsNullOrWhiteSpace(latest.OfficerName) ? "Officer" : latest.OfficerName.Trim();
                return string.IsNullOrWhiteSpace(latest.BadgeOrIdentifier) ? name : $"{name} ({latest.BadgeOrIdentifier.Trim()})";
            }, StringComparer.Ordinal);
    }

    // ---------------------------------------------------------------------------------------------
    // Case workload and aging (D9, D17)
    // ---------------------------------------------------------------------------------------------

    private static readonly IReadOnlyList<(string Key, string Label, int From, int To)> AgeBands =
    [
        ("0-30", "0 to 30 days", 0, 30),
        ("31-60", "31 to 60 days", 31, 60),
        ("61-90", "61 to 90 days", 61, 90),
        ("91-180", "91 to 180 days", 91, 180),
        ("181+", "Over 180 days", 181, int.MaxValue),
    ];

    private static readonly IReadOnlyList<CaseStatus> OpenStatuses =
        [CaseStatus.Unassigned, CaseStatus.Active, CaseStatus.PendingLab, CaseStatus.PendingWarrant, CaseStatus.PendingProsecution];

    private static async Task<ReportEvaluation> CasesAsync(ReportChoices choices, ReportRunContext run, CancellationToken cancellationToken)
    {
        var ranges = run.Period.Ranges;
        var cases = await FactRows.CasesAsync(run, choices.Columns switch
        {
            ReportDimensions.Disposition => FactRows.CasesClosedIn(ranges),
            ReportDimensions.Summary => FactRows.CasesForSummary(ranges),
            _ => FactRows.CasesNotClosed(),
        }, cancellationToken);
        var today = run.Period.Today.DayNumber;
        var stalledAfter = run.Settings.CaseStalledAfterDays;
        bool InRanges(DateOnly? date) => date is { } d && ranges.Any(r => r.Contains(d));

        string Row(CaseFact c) => choices.Rows == ReportDimensions.Investigator
            ? c.InvestigatorUserId?.ToString("D") ?? NotRecorded
            : c.AssignedUnitId?.ToString("D") ?? NotRecorded;

        var items = new List<ReportItem>();
        foreach (var c in cases)
        {
            var record = Case(c.CaseId, c.IncidentRecordNumber);
            var unit = "case:" + c.CaseId;
            var row = Row(c);
            var open = Enum.TryParse<CaseStatus>(c.Status, out var status) && CaseStatuses.IsOpen(status);
            var since = (c.AssignedDate ?? c.OpenedDate).DayNumber;
            var age = Math.Max(0, today - since);
            void Add(string measure, string? column, DateOnly? date, decimal? value = null, string? detail = null) =>
                items.Add(new ReportItem(measure, row, column, date, record, unit, value, detail ?? CaseStatuses.Label(c.Status)));

            switch (choices.Columns)
            {
                case ReportDimensions.Status when open:
                    Add(M.CasesOpen, c.Status, null);
                    break;
                case ReportDimensions.AgeBand when open:
                    Add(M.CasesOpen, AgeBands.First(b => age >= b.From && age <= b.To).Key, null, age, $"{age} days");
                    break;
                case ReportDimensions.Disposition when c.ClosedDate is { } closed && InRanges(closed):
                    Add(M.CasesClosed, c.Disposition ?? NotRecorded, closed, detail: CaseDispositions.Label(c.Disposition));
                    break;
                case ReportDimensions.Summary:
                    if (open)
                    {
                        Add(M.CasesOpen, null, null);
                        Add(M.CasesAge, null, null, age, $"{age} days");
                        // By the Cases list's rule (CaseListMapper.QuietSince): a case being worked (not unassigned), quiet since
                        // the later of its last activity and its assignment, for the setting's days or more. A case handed over
                        // yesterday is not stalled because the previous investigator went quiet. The facts keep dates, so the
                        // days are whole days of the agency's calendar, where the list counts from the moment.
                        if (CaseStatuses.IsWorking(status))
                        {
                            var start = (c.AssignedDate ?? c.OpenedDate).DayNumber;
                            var quietSince = c.LastActivityDate is { } last && last.DayNumber > start ? last.DayNumber : start;
                            if (today - quietSince >= stalledAfter)
                                Add(M.CasesStalled, null, null, today - quietSince, $"No activity for {today - quietSince} days");
                        }
                    }
                    else if (status == CaseStatus.Suspended)
                    {
                        var suspended = Math.Max(0, today - c.StatusChangedDate.DayNumber);
                        Add(M.CasesSuspended, null, null);
                        Add(M.CasesSuspendedAge, null, null, suspended, $"Suspended for {suspended} days");
                    }
                    if (InRanges(c.OpenedDate))
                        Add(M.CasesOpened, null, c.OpenedDate);
                    if (c.ClosedDate is { } closedOn && InRanges(closedOn))
                        Add(M.CasesClosed, null, closedOn, detail: CaseDispositions.Label(c.Disposition));
                    if (c.AssignedDate is { } assigned && InRanges(assigned))
                    {
                        if (c.FirstActivityDate is { } first)
                        {
                            var days = first.DayNumber - assigned.DayNumber;
                            Add(M.CasesFirstActivity, null, assigned, days, $"{days} days to first activity");
                            Add(M.CasesFirstActivityP90, null, assigned, days, $"{days} days to first activity");
                        }
                        else
                        {
                            Add(M.CasesFirstActivityNone, null, assigned);
                        }
                    }
                    break;
            }
        }

        IReadOnlyList<string> measures = choices.Columns switch
        {
            ReportDimensions.Disposition => [M.CasesClosed],
            ReportDimensions.Summary =>
            [
                M.CasesOpen, M.CasesStalled, M.CasesAge, M.CasesSuspended, M.CasesSuspendedAge, M.CasesOpened, M.CasesClosed,
                M.CasesFirstActivity, M.CasesFirstActivityP90, M.CasesFirstActivityNone,
            ],
            _ => [M.CasesOpen],
        };
        IReadOnlyList<ReportHeading> columns = choices.Columns switch
        {
            ReportDimensions.Status => OpenStatuses.Select(s => new ReportHeading(s.ToString(), CaseStatuses.Label(s))).ToList(),
            ReportDimensions.AgeBand => AgeBands.Select(b => new ReportHeading(b.Key, b.Label)).ToList(),
            ReportDimensions.Disposition => CaseDispositions.Closing.Select(d => new ReportHeading(d.Code, d.Label))
                .Concat(items.Select(i => i.Column).OfType<string>()
                    .Where(k => CaseDispositions.Closing.All(d => d.Code != k))
                    .Distinct(StringComparer.Ordinal)
                    .Select(k => new ReportHeading(k, k == NotRecorded ? "No disposition recorded" : CaseDispositions.Label(k))))
                .ToList(),
            _ => [],
        };

        var rowKeys = items.Select(i => i.Row).ToList();
        IReadOnlyDictionary<string, string> rowLabels;
        var captions = new List<string>();
        if (choices.Rows == ReportDimensions.Investigator)
        {
            var ids = rowKeys.Where(k => k != NotRecorded).Distinct().Select(Guid.Parse).ToList();
            var names = await run.Users.GetNamesInJurisdictionAsync(ids, run.JurisdictionId, cancellationToken);
            rowLabels = ids.ToDictionary(id => id.ToString("D"), id => names.TryGetValue(id, out var name) ? name : "A former user");
            captions.Add("Caseload is not comparable across case types: twelve homicides and twelve bicycle thefts are not equal work.");
        }
        else
        {
            var ids = rowKeys.Where(k => k != NotRecorded).Distinct().Select(Guid.Parse).ToList();
            var units = await run.Db.OrgUnits.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.Name }).ToListAsync(cancellationToken);
            rowLabels = units.ToDictionary(u => u.Id.ToString("D"), u => u.Name);
        }
        var rows = ByLabel(rowKeys, k => rowLabels.TryGetValue(k, out var label) ? label : k,
            choices.Rows == ReportDimensions.Investigator ? "No investigator assigned" : "No unit assigned");
        if (choices.Columns is ReportDimensions.Status or ReportDimensions.AgeBand)
            captions.Add("Suspended cases are not open cases: the summary counts them, and ages them from their suspension.");

        return new ReportEvaluation
        {
            Table = new ReportTable
            {
                Measures = measures,
                Rows = rows,
                ColumnKind = columns.Count == 0 ? ReportColumnKind.None : ReportColumnKind.Categorical,
                CategoricalColumns = columns,
                Items = items,
            },
            Explained = measures,
            Captions = captions,
        };
    }

    // ---------------------------------------------------------------------------------------------
    // Clearance rates (D7)
    // ---------------------------------------------------------------------------------------------

    private static async Task<ReportEvaluation> ClearanceAsync(ReportChoices choices, ReportRunContext run, CancellationToken cancellationToken)
    {
        var ranges = run.Period.Ranges;
        var today = run.Period.Today;
        // D11: clearance by arrest is read through arrests and citations; without both reads that share, the totals and the
        // rates are withheld, and exceptional clearance is still shown.
        var throughArrests = run.Access.CanReadArrests && run.Access.CanReadCitations;
        var juvenileShown = throughArrests && run.Access.Qualifies.HasFlag(RecordRestrictions.Juvenile);

        var offenses = FactRows.Offenses(run);
        var occurred = await FactRows.ReadAsync(
            FactRows.ProjectOffenses(offenses.Where(FactRows.InRanges<OffenseFact>(f => f.OccurredDay, ranges)), ReportDateBasis.Occurred), cancellationToken);
        var exceptional = await FactRows.ReadAsync(
            FactRows.ProjectOffenses(offenses.Where(FactRows.InNullableRanges<OffenseFact>(f => f.ExceptionalClearanceDay, ranges)), ReportDateBasis.Occurred), cancellationToken);
        var firstClearances = run.Db.ClearanceFacts.AsNoTracking().WhereVisibleTo(run.Db, run.Access)
            .GroupBy(c => c.IncidentId)
            .Select(g => new FirstClearance { IncidentId = g.Key, Day = g.Min(c => c.ClearedDay) });
        IReadOnlyList<OffenseRow> clearedByArrest = [];
        if (throughArrests)
        {
            var clearedInRanges = firstClearances.Where(FactRows.InRanges<FirstClearance>(f => f.Day, ranges)).Select(f => f.IncidentId);
            clearedByArrest = await FactRows.ReadAsync(
                FactRows.ProjectOffenses(offenses.Where(f => clearedInRanges.Contains(f.IncidentId)), ReportDateBasis.Occurred), cancellationToken);
        }
        var rowsRead = occurred.Concat(exceptional).Concat(clearedByArrest)
            .Where(o => IsGroupA(o.OffenseCode))
            .DistinctBy(o => (o.IncidentId, o.OffenseCode))
            .ToList();
        if (rowsRead.Count > ReportLimits.MaxRowsRead)
            throw new ReportTooLargeException($"This report would count more than {ReportLimits.MaxRowsRead:N0} rows. Narrow the period or the filters.");

        var incidentIds = rowsRead.Select(o => o.IncidentId).Distinct().ToList();
        var firstByIncident = new Dictionary<Guid, DateOnly>();
        var allUnder18 = new HashSet<Guid>();
        if (throughArrests && incidentIds.Count > 0)
        {
            foreach (var first in await firstClearances.Where(f => incidentIds.Contains(f.IncidentId)).ToListAsync(cancellationToken))
                firstByIncident[first.IncidentId] = DateOnly.FromDayNumber(first.Day);
            if (juvenileShown)
                allUnder18 = await UnderEighteenAsync(run, incidentIds, cancellationToken);
        }

        string Row(OffenseRow o) => choices.Rows == ReportDimensions.Code ? o.OffenseCode : o.FbiCategory;
        var items = new List<ReportItem>();
        foreach (var o in rowsRead)
        {
            var row = Row(o);
            var record = Incident(o.IncidentId, o.RecordNumber);
            var unit = $"incident:{o.IncidentId}:{o.OffenseCode}";
            var detail = OffenseLabel(o.OffenseCode);
            void Add(string measure, DateOnly date, string? note = null) =>
                items.Add(new ReportItem(measure, row, null, date, record, unit, Detail: note is null ? detail : $"{detail}, {note}"));

            Add(M.Offenses, o.Date, "occurred " + Day(o.Date));
            DateOnly? cleared = null;
            if (firstByIncident.TryGetValue(o.IncidentId, out var byArrest))
            {
                cleared = byArrest;
                Add(M.ClearancesByArrest, byArrest, "cleared by arrest " + Day(byArrest));
                Add(M.Clearances, byArrest, "cleared by arrest " + Day(byArrest));
                if (allUnder18.Contains(o.IncidentId))
                    Add(M.ClearancesJuvenile, byArrest, "cleared by the arrest of persons under 18 on " + Day(byArrest));
            }
            else if (o.ExceptionalClearanceDate is { } byException)
            {
                cleared = byException;
                Add(M.ClearancesExceptional, byException, "cleared exceptionally " + Day(byException));
                Add(M.Clearances, byException, "cleared exceptionally " + Day(byException));
            }
            if (cleared is { } on && on <= today)
                Add(M.ClearancesCohort, o.Date, "occurred " + Day(o.Date) + ", cleared " + Day(on));
        }

        // D2, D3: of the incidents whose offenses occurring in the period are counted, those dated by their reported (else
        // entered) date and those waiting for review again.
        var occurredNow = rowsRead.Where(o => run.Period.Current.Contains(o.Date)).ToList();
        var estimatedIncidents = occurredNow.Where(o => o.OccurredEstimated).Select(o => o.IncidentId).ToHashSet();
        var waitingIncidents = occurredNow.Where(o => o.AwaitingReview).Select(o => o.IncidentId).ToHashSet();

        IReadOnlyList<string> measures = throughArrests
            ? [M.Offenses, M.ClearancesByArrest, M.ClearancesExceptional, M.Clearances, M.ClearancesRate, M.ClearancesCohort, M.ClearancesCohortRate,
                .. juvenileShown ? new[] { M.ClearancesJuvenile } : []]
            : [M.Offenses, M.ClearancesExceptional];
        var notIncluded = new List<ReportWithheld>();
        if (!throughArrests)
            notIncluded.Add(new ReportWithheld("Clearance by arrest, total clearances and clearance rates",
                $"needs {Permissions.ArrestRead} and {Permissions.CitationRead}"));
        else if (!juvenileShown)
            notIncluded.Add(Withheld("Clearances by the arrest of persons under 18", Permissions.RestrictedJuvenile));

        var rows = choices.Rows == ReportDimensions.Code
            ? items.Select(i => i.Row).Distinct().Order(StringComparer.Ordinal).Select(k => new ReportHeading(k, OffenseLabel(k))).ToList()
            : Categories;
        var captions = new List<string>
        {
            "Clearance by arrest and exceptional clearance are shown apart. NIBRS clears incidents, so every offense on a cleared incident counts as cleared.",
            "The FBI's rate divides offenses cleared in the period by offenses occurring in it; it mixes periods, so it can pass 100%.",
            $"The rate for offenses occurring in the period counts those cleared by {Day(today)}.",
        };
        if (juvenileShown)
            captions.Add("Clearances by the arrest of persons under 18 use the FBI's age, not the agency's adult age.");

        return new ReportEvaluation
        {
            Table = new ReportTable
            {
                Measures = measures,
                Rows = rows,
                ColumnKind = ColumnKindOf(choices.Columns),
                Grouping = choices.Grouping ?? ReportPeriodGrouping.Year,
                Items = items,
            },
            Explained = measures,
            NotIncluded = notIncluded,
            Captions = captions,
            DateEstimated = estimatedIncidents,
            WaitingForReview = waitingIncidents,
        };
    }

    /// <summary>The incidents among <paramref name="incidentIds"/> every record of whose visible clearance was of a person under 18 at the time.</summary>
    private static async Task<HashSet<Guid>> UnderEighteenAsync(ReportRunContext run, IReadOnlyList<Guid> incidentIds, CancellationToken cancellationToken)
    {
        string[] under18 = [ReportAgeBands.Under10, ReportAgeBands.From10To17];
        var clearances = run.Db.ClearanceFacts.AsNoTracking().WhereVisibleTo(run.Db, run.Access).Where(c => incidentIds.Contains(c.IncidentId));
        var arrests = await clearances.Where(c => c.SourceType == ReportFactRecordTypes.Arrest)
            .Join(run.Db.ArrestFacts.AsNoTracking(), c => c.SourceId, a => a.ArrestId, (c, a) => new { c.IncidentId, a.AgeBand })
            .ToListAsync(cancellationToken);
        var citations = await clearances.Where(c => c.SourceType == ReportFactRecordTypes.Citation)
            .Join(run.Db.CitationFacts.AsNoTracking(), c => c.SourceId, f => f.CitationId, (c, f) => new { c.IncidentId, f.AgeBand })
            .ToListAsync(cancellationToken);
        return arrests.Concat(citations)
            .GroupBy(x => x.IncidentId)
            .Where(g => g.All(x => under18.Contains(x.AgeBand)))
            .Select(g => g.Key)
            .ToHashSet();
    }

    private sealed class FirstClearance
    {
        public Guid IncidentId { get; init; }
        public int Day { get; init; }
    }

    // ---------------------------------------------------------------------------------------------

    private static bool UsesArea(ReportChoices choices) =>
        choices.Rows is ReportDimensions.Zip or ReportDimensions.City || choices.Columns is ReportDimensions.Zip or ReportDimensions.City;

    private static ReportColumnKind ColumnKindOf(string columns) => columns switch
    {
        ReportDimensions.Period => ReportColumnKind.Period,
        ReportDimensions.Zip or ReportDimensions.City => ReportColumnKind.Categorical,
        _ => ReportColumnKind.None,
    };
}

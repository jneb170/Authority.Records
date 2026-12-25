using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Reports.Public;

/// <summary>
/// Builds a table of public statistics (roadmap 1.21, D37, D41, D43) for one complete calendar period.
/// <para>
/// <b>What it counts (D37, the owner's ruling on question 6).</b> What the agency's NIBRS submission counts: every reportable
/// record of the agency, whatever the preparer could open, read through <c>ReadToDecide</c> with deleted rows excluded, and
/// semi-joined against the restriction rows. Sealed, nondisclosure-restricted and Internal records are counted unless the
/// agency chose to leave them out (<c>PublicStatisticsRestrictedRecords</c>), and then every table says its figures differ
/// from the submission's. A record carrying a restriction the public rules do not know refuses the table. No record is named
/// or shown: this is the rule book's named exception to "values read to decide are never shown", limited to aggregates.
/// </para>
/// <para>
/// <b>Small numbers (D43).</b> Agency-only offenses (sexual, family violence, hate crime, a child victim) are left out of
/// every area, and the area table counts only the incidents the media blotter places (the owner's ruling of 6 December,
/// ruling 1); demographic tables are agency-wide, for a year, one demographic at a time, with every figure under the
/// small-number rules (<see cref="PublicSuppressionRules"/>), the figures an earlier issue of the same table and period
/// suppressed still withheld, a total the year's victim tables share withheld in all of them or in none, and the year's
/// arrests, which the arrests table prints, never relied on to protect a figure (ruling 3).
/// </para>
/// </summary>
internal static class PublicStatistics
{
    private const string NoneKey = "none";
    private const string TotalKey = "total";
    private const string GroupB = "GroupB";

    private static readonly (string Key, string Label)[] Categories =
    [
        (NibrsOffenseGroups.Violent, "Violent crime"),
        (NibrsOffenseGroups.Property, "Property crime"),
        (NibrsOffenseGroups.Other, "Other Group A offenses"),
    ];

    /// <summary>The label an area table gives a category: what it leaves out, said where the figures are (D43).</summary>
    private const string AreaExclusion = ", excluding sexual, family violence, hate crime and child-victim offenses";

    public static async Task<PublicTableContent> BuildAsync(
        IApplicationDbContext db, ReportSettings settings, ReportPrinter printer, PublicTableDefinition table, string period, DateOnly from,
        DateOnly to, DateTime asOfUtc, PublicEarlierIssues earlier, CancellationToken cancellationToken)
    {
        var adultAge = printer.AdultCriminalAge;
        var read = new PublicRead(db, settings.PublicStatisticsCountRestricted);
        var minimum = settings.PublicMinimumCellCount;
        var months = Months(from, to);
        var areas = await PublicAreas.ReadAsync(db, settings, cancellationToken);

        (IReadOnlyList<PublicHeading> Columns, IReadOnlyList<PublicTableRow> Rows, PublicTableRow? Total, int Records) built = table.Key switch
        {
            PublicTables.OffensesByMonth => await OffensesByMonthAsync(read, from, to, months, cancellationToken),
            PublicTables.OffensesByArea => await OffensesByAreaAsync(read, printer, settings, areas, from, to, cancellationToken),
            PublicTables.ArrestsByMonth => await ArrestsByMonthAsync(read, from, to, months, cancellationToken),
            PublicTables.ClearancesByCategory => await ClearancesAsync(read, from, to, cancellationToken),
            PublicTables.VictimsBySex or PublicTables.VictimsByRace or PublicTables.VictimsByEthnicity or PublicTables.VictimsByAge =>
                await VictimsAsync(read, table.Key, from, to, minimum, earlier, cancellationToken),
            PublicTables.ArrestsBySex or PublicTables.ArrestsByRace or PublicTables.ArrestsByEthnicity or PublicTables.ArrestsByAge =>
                await ArrestDemographicsAsync(read, table.Key, adultAge, from, to, minimum, earlier, cancellationToken),
            _ => throw new ArgumentException($"'{table.Key}' is not a public table.", nameof(table)),
        };

        var periodLabel = PublicOutputs.PeriodLabel(period, from);
        var notes = new List<string>
        {
            $"Preliminary as of {AgencyTime(asOfUtc, settings.TimeZone)}: figures change as reports are investigated, reclassified, unfounded or removed.",
        };
        if (table.Demographic)
            notes.Add($"A figure from 1 to {minimum - 1} prints as \"fewer than {minimum}\", and other figures, or the total, are withheld where " +
                      "they, the total, an earlier issue or another table of the year could give that figure back, even to a reader who knows " +
                      $"these rules. Every figure of a line prints as withheld when its total is under {minimum}, when a figure could still be " +
                      "given back, and for a few fixed shapes of line, so that a line withheld for its own figures cannot be told from them.");
        notes.Add(table.Key == PublicTables.OffensesByArea
            // The owner's ruling of 6 December (ruling 1): the area table counts only what the media blotter shows by place.
            ? "These figures count only the reports the media blotter shows with a place, so they are smaller than the agency's NIBRS " +
              "submission. The table of offenses by category and month gives the offense totals the agency submits."
            : settings.PublicStatisticsCountRestricted
                ? "These figures count every report the agency submits to NIBRS for the period, so they agree with the agency's NIBRS submission."
                : "These figures leave out sealed, nondisclosure-restricted and internal records, so they differ from the agency's NIBRS submission.");

        return new PublicTableContent(table.Key, $"{table.Title}, {periodLabel}", period, from, to, table.Unit, table.RowHeading,
            built.Columns, built.Rows, built.Total, settings.BlotterMarking?.Trim() ?? "", notes, PublicTables.CountingBy(table, areas), minimum, built.Records);
    }

    // ---------------------------------------------------------------------------------------------
    // What public statistics read (D37)
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The agency's records as the NIBRS submission counts them: read to decide, deleted rows excluded, less the records the
    /// public rules do not count. Ids only: nothing here is shown.
    /// </summary>
    private sealed class PublicRead(IApplicationDbContext db, bool countRestricted)
    {
        public IApplicationDbContext Db { get; } = db;
        public Guid AgencyId { get; } = db.Access.AgencyId;

        private readonly int _notCounted = PublicOutputRestrictions.NotCountedInStatistics(countRestricted);

        private IQueryable<Guid> NotCounted => Db.RestrictedRecords.Where(r => (r.Restrictions & _notCounted) != 0).Select(r => r.RecordId);

        private IQueryable<Guid> Unclassified
        {
            get
            {
                var unknown = PublicOutputRestrictions.Unknown;
                return Db.RestrictedRecords.Where(r => (r.Restrictions & unknown) != 0).Select(r => r.RecordId);
            }
        }

        public IQueryable<Guid> Incidents
        {
            get
            {
                var notCounted = NotCounted;
                return Db.Incidents.ReadToDecide(Db.Access).Where(i => !i.IsDeleted && !notCounted.Contains(i.Id)).Select(i => i.Id);
            }
        }

        public IQueryable<Guid> Arrests
        {
            get
            {
                var notCounted = NotCounted;
                return Db.Arrests.ReadToDecide(Db.Access).Where(a => !a.IsDeleted && !notCounted.Contains(a.Id)).Select(a => a.Id);
            }
        }

        public IQueryable<Guid> Citations
        {
            get
            {
                var notCounted = NotCounted;
                return Db.Citations.ReadToDecide(Db.Access).Where(c => !c.IsDeleted && !notCounted.Contains(c.Id)).Select(c => c.Id);
            }
        }

        /// <summary>Refuses when a record about to be counted carries a restriction the public rules do not know (D37).</summary>
        public async Task RefuseUnclassifiedAsync(IQueryable<Guid> counted, CancellationToken cancellationToken)
        {
            var unclassified = Unclassified;
            if (await counted.AnyAsync(id => unclassified.Contains(id), cancellationToken))
                throw new UnclassifiedRestrictionException();
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Offenses
    // ---------------------------------------------------------------------------------------------

    private sealed record OffenseItem(Guid IncidentId, string OffenseCode, string FbiCategory, int Month, string? Zip, bool FamilyViolence, bool Bias,
        int? ExceptionalClearanceDay);

    private static async Task<IReadOnlyList<OffenseItem>> OffensesAsync(PublicRead read, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var incidents = read.Incidents;
        var (start, end) = (from.DayNumber, to.DayNumber);
        var agencyId = read.AgencyId;
        var query = read.Db.OffenseFacts.AsNoTracking()
            .Where(f => f.AgencyId == agencyId && !f.Unfounded && f.OccurredDay >= start && f.OccurredDay <= end && incidents.Contains(f.IncidentId));
        await read.RefuseUnclassifiedAsync(query.Select(f => f.IncidentId), cancellationToken);
        return await Limited(query.Select(f => new OffenseItem(
            f.IncidentId, f.OffenseCode, f.FbiCategory, f.OccurredYear * 100 + f.OccurredMonth, f.AreaZip, f.FamilyViolence, f.BiasMotivation,
            f.ExceptionalClearanceDay)), cancellationToken);
    }

    private static async Task<(IReadOnlyList<PublicHeading>, IReadOnlyList<PublicTableRow>, PublicTableRow?, int)> OffensesByMonthAsync(
        PublicRead read, DateOnly from, DateOnly to, IReadOnlyList<(int Key, string Label)> months, CancellationToken cancellationToken)
    {
        var offenses = (await OffensesAsync(read, from, to, cancellationToken)).Where(o => IsGroupA(o.OffenseCode)).ToList();
        var columns = MonthColumns(months);
        var rows = Categories.Select(c => Row(c.Key, c.Label, columns, column => offenses.Count(o => o.FbiCategory == c.Key && InColumn(o.Month, column))))
            .ToList();
        var total = Row(TotalKey, "All Group A offenses", columns, column => offenses.Count(o => InColumn(o.Month, column)));
        return (columns, rows, total, offenses.Select(o => o.IncidentId).Distinct().Count());
    }

    private static async Task<(IReadOnlyList<PublicHeading>, IReadOnlyList<PublicTableRow>, PublicTableRow?, int)> OffensesByAreaAsync(
        PublicRead read, ReportPrinter printer, ReportSettings settings, PublicAreas areas, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var adultAge = printer.AdultCriminalAge;
        var all = (await OffensesAsync(read, from, to, cancellationToken)).Where(o => IsGroupA(o.OffenseCode)).ToList();

        // D43: an offense that is sexual (the fixed sensitive codes and the agency's additions), family violence, a hate crime
        // or has a victim under the child age is given only agency-wide, so every area leaves it out.
        var childAge = Math.Max(settings.State.ChildVictimAge, adultAge);
        var incidentIds = all.Select(o => o.IncidentId).Distinct().ToList();
        var agencyId = read.AgencyId;
        // The victim segments themselves, read to decide, so a range is judged by its youngest age ("1620" may be 16), as
        // the blotter judges it; the facts band a range by its middle.
        var childVictims = (await read.Db.Incidents.AsNoTracking().ReadToDecide(read.Db.Access)
                .Where(i => i.AgencyId == agencyId && incidentIds.Contains(i.Id))
                .Select(i => new { i.Id, Victims = i.Victims.Select(v => new { v.VictimType, v.Age, v.OffenseCodes }).ToList() })
                .ToListAsync(cancellationToken))
            .SelectMany(i => i.Victims
                .Where(v => NibrsCodes.PersonVictimTypes.Contains(v.VictimType)
                            && ExportJuveniles.ReportedAgeUnder(v.Age, childAge))
                .SelectMany(v => v.OffenseCodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Select(code => (i.Id, code)))
            .ToHashSet();
        // And a person in the Victim role who was a child by a known date of birth or an estimated age, as 1.19's protections
        // find one: every offense of that incident (an involvement is the incident's, not one offense's).
        var childIncidents = await ChildVictimIncidentsAsync(read.Db, incidentIds, childAge, settings.TimeZone, cancellationToken);
        var sensitive = settings.SensitiveOffenses;
        var outsideAgencyOnly = all.Where(o => !sensitive.Contains(o.OffenseCode) && !o.FamilyViolence && !o.Bias
                                      && !childVictims.Contains((o.IncidentId, o.OffenseCode)) && !childIncidents.Contains(o.IncidentId))
            .ToList();

        // The owner's ruling of 6 December (ruling 1): only the incidents the media blotter places, as it decides them, so the
        // period's blotters less this table give back nothing they left out, dropped, reduced or printed without a place. It
        // takes in D43's agency-only offenses (every one reduces its rows), which are still left out above, offense by offense.
        var placed = await MediaBlotter.PlacedIncidentsAsync(read.Db, printer, settings, areas,
            outsideAgencyOnly.Select(o => o.IncidentId).Distinct().ToList(), cancellationToken);
        var offenses = outsideAgencyOnly.Where(o => placed.Contains(o.IncidentId)).ToList();

        var areaOf = await areas.OfAsync(read.Db, offenses.Select(o => o.IncidentId).Distinct().ToList(), cancellationToken);
        var columns = areas.InOrder(offenses.Select(o => areaOf(o.IncidentId, o.Zip)).OfType<string>())
            .Select(a => new PublicHeading(a, areas.Label(a)))
            .Append(new PublicHeading(NoneKey, areas.NoneLabel))
            .Append(new PublicHeading(TotalKey, "Total"))
            .ToList();
        bool InArea(OffenseItem o, string column) => column == TotalKey || (areaOf(o.IncidentId, o.Zip) ?? NoneKey) == column;
        // Incidents, as the blotter shows them: one in each category of its offenses, and once in the total.
        int Incidents(Func<OffenseItem, bool> match) => offenses.Where(match).Select(o => o.IncidentId).Distinct().Count();
        var rows = Categories.Select(c => Row(c.Key, c.Label + AreaExclusion, columns,
                column => Incidents(o => o.FbiCategory == c.Key && InArea(o, column))))
            .ToList();
        var total = Row(TotalKey, "All incidents shown by place" + AreaExclusion, columns, column => Incidents(o => InArea(o, column)));
        return (columns, rows, total, offenses.Select(o => o.IncidentId).Distinct().Count());
    }

    private static async Task<(IReadOnlyList<PublicHeading>, IReadOnlyList<PublicTableRow>, PublicTableRow?, int)> ClearancesAsync(
        PublicRead read, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var (start, end) = (from.DayNumber, to.DayNumber);
        var agencyId = read.AgencyId;
        var incidents = read.Incidents;
        var arrests = read.Arrests;
        var citations = read.Citations;

        // D7: an incident is cleared by arrest at its earliest clearance by a record the public rules count.
        var clearances = read.Db.ClearanceFacts.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && incidents.Contains(c.IncidentId)
                        && ((c.SourceType == ReportFactRecordTypes.Arrest && arrests.Contains(c.SourceId))
                            || (c.SourceType == ReportFactRecordTypes.Citation && citations.Contains(c.SourceId))));
        await read.RefuseUnclassifiedAsync(clearances.Select(c => c.SourceId), cancellationToken);
        var firstByIncident = await clearances.GroupBy(c => c.IncidentId)
            .Select(g => new { IncidentId = g.Key, Day = g.Min(c => c.ClearedDay) })
            .ToDictionaryAsync(f => f.IncidentId, f => f.Day, cancellationToken);
        var clearedByArrest = firstByIncident.Where(f => f.Value >= start && f.Value <= end).Select(f => f.Key).ToList();

        var occurred = (await OffensesAsync(read, from, to, cancellationToken)).Where(o => IsGroupA(o.OffenseCode)).ToList();
        var offensesQuery = read.Db.OffenseFacts.AsNoTracking()
            .Where(f => f.AgencyId == agencyId && !f.Unfounded && incidents.Contains(f.IncidentId)
                        && (clearedByArrest.Contains(f.IncidentId)
                            || (f.ExceptionalClearanceDay >= start && f.ExceptionalClearanceDay <= end)));
        await read.RefuseUnclassifiedAsync(offensesQuery.Select(f => f.IncidentId), cancellationToken);
        var cleared = (await Limited(offensesQuery.Select(f => new { f.IncidentId, f.OffenseCode, f.FbiCategory, f.ExceptionalClearanceDay }), cancellationToken))
            .Where(o => IsGroupA(o.OffenseCode))
            .ToList();

        IReadOnlyList<PublicHeading> columns =
        [
            new("offenses", "Offenses in the period"),
            new("by-arrest", "Cleared by arrest or citation"),
            new("exceptional", "Cleared by exceptional means"),
        ];
        int Count(string category, string column) => column switch
        {
            "offenses" => occurred.Count(o => category == TotalKey || o.FbiCategory == category),
            "by-arrest" => cleared.Count(o => (category == TotalKey || o.FbiCategory == category) && firstByIncident.TryGetValue(o.IncidentId, out var d) && d >= start && d <= end),
            // Exceptional where no arrest or citation cleared it (D7's "else"), as the standard clearance report counts it.
            _ => cleared.Count(o => (category == TotalKey || o.FbiCategory == category) && !firstByIncident.ContainsKey(o.IncidentId)
                                    && o.ExceptionalClearanceDay >= start && o.ExceptionalClearanceDay <= end),
        };
        var rows = Categories.Select(c => Row(c.Key, c.Label, columns, column => Count(c.Key, column))).ToList();
        var total = Row(TotalKey, "All Group A offenses", columns, column => Count(TotalKey, column));
        return (columns, rows, total, occurred.Select(o => o.IncidentId).Concat(cleared.Select(o => o.IncidentId)).Distinct().Count());
    }

    // ---------------------------------------------------------------------------------------------
    // Arrests, as apprehensions (D37: one person on one day, as NibrsApprehensions groups them)
    // ---------------------------------------------------------------------------------------------

    private sealed record ApprehensionRecord(Guid Id, bool IsArrest, Guid? PersonNameId, DateOnly Date, DateTime? AtUtc, IReadOnlyList<string> Codes,
        string? Sex, string? Race, string? Ethnicity);

    private sealed record Apprehension(IReadOnlyList<ApprehensionRecord> Records, string Category)
    {
        /// <summary>The record that speaks for it: an arrest before a citation, the earliest first (NIBRS's primary record).</summary>
        public ApprehensionRecord Primary => Records.OrderBy(r => r.IsArrest ? 0 : 1).ThenBy(r => r.AtUtc ?? DateTime.MaxValue).ThenBy(r => r.Id).First();

        public int Month => Primary.Date.Year * 100 + Primary.Date.Month;
    }

    private static async Task<IReadOnlyList<Apprehension>> ApprehensionsAsync(PublicRead read, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var (start, end) = (from.DayNumber, to.DayNumber);
        var agencyId = read.AgencyId;
        var arrestIds = read.Arrests;
        var citationIds = read.Citations;
        var arrestQuery = read.Db.ArrestFacts.AsNoTracking()
            .Where(f => f.AgencyId == agencyId && f.ArrestDay >= start && f.ArrestDay <= end && arrestIds.Contains(f.ArrestId)
                        && (f.ArrestType == null || f.ArrestType != NibrsArrestTypes.OtherAgency));
        var citationQuery = read.Db.CitationFacts.AsNoTracking()
            .Where(f => f.AgencyId == agencyId && f.IssueDay >= start && f.IssueDay <= end && citationIds.Contains(f.CitationId));
        await read.RefuseUnclassifiedAsync(arrestQuery.Select(f => f.ArrestId), cancellationToken);
        await read.RefuseUnclassifiedAsync(citationQuery.Select(f => f.CitationId), cancellationToken);

        var arrests = await Limited(arrestQuery.Select(f => new
        {
            f.ArrestId, f.PersonNameId, f.ArrestDate, f.ArrestedAtUtc, f.NibrsArrestOffenseCode, f.MostSeriousNibrsCode, f.Sex, f.Race, f.Ethnicity,
        }), cancellationToken);
        var citations = await Limited(citationQuery.Select(f => new { f.CitationId, f.PersonNameId, f.IssueDate, f.IssuedAtUtc, f.Sex, f.Race, f.Ethnicity }),
            cancellationToken);
        var ids = citations.Select(c => c.CitationId).ToList();
        var violations = (await read.Db.ViolationFacts.AsNoTracking()
                .Where(v => ids.Contains(v.CitationId) && v.NibrsCode != null)
                .Select(v => new { v.CitationId, v.NibrsCode })
                .ToListAsync(cancellationToken))
            .ToLookup(v => v.CitationId, v => v.NibrsCode!);

        var records = arrests.Select(a => new ApprehensionRecord(a.ArrestId, true, a.PersonNameId, a.ArrestDate, a.ArrestedAtUtc,
                new[] { a.NibrsArrestOffenseCode ?? a.MostSeriousNibrsCode }.OfType<string>().ToList(), a.Sex, a.Race, a.Ethnicity))
            .Concat(citations.Select(c => new ApprehensionRecord(c.CitationId, false, c.PersonNameId, c.IssueDate, c.IssuedAtUtc,
                violations[c.CitationId].Distinct().ToList(), c.Sex, c.Race, c.Ethnicity)))
            .ToList();
        var grouped = records.Where(r => r.PersonNameId is not null).GroupBy(r => (r.PersonNameId, r.Date)).Select(g => g.ToList())
            .Concat(records.Where(r => r.PersonNameId is null).Select(r => new List<ApprehensionRecord> { r }));
        // NIBRS reports an apprehension only for an offense it reports: one with no Group A or B code is not counted.
        return grouped.Select(g => (Records: g, Category: CategoryOf(g.SelectMany(r => r.Codes))))
            .Where(a => a.Category is not null)
            .Select(a => new Apprehension(a.Records, a.Category!))
            .ToList();
    }

    private static readonly (string Key, string Label)[] ArrestCategories =
    [
        .. Categories,
        (GroupB, "Group B offenses"),
    ];

    private static async Task<(IReadOnlyList<PublicHeading>, IReadOnlyList<PublicTableRow>, PublicTableRow?, int)> ArrestsByMonthAsync(
        PublicRead read, DateOnly from, DateOnly to, IReadOnlyList<(int Key, string Label)> months, CancellationToken cancellationToken)
    {
        var apprehensions = await ApprehensionsAsync(read, from, to, cancellationToken);
        var columns = MonthColumns(months);
        var rows = ArrestCategories.Select(c => Row(c.Key, c.Label, columns, column => apprehensions.Count(a => a.Category == c.Key && InColumn(a.Month, column))))
            .ToList();
        var total = Row(TotalKey, "All arrests", columns, column => apprehensions.Count(a => InColumn(a.Month, column)));
        return (columns, rows, total, apprehensions.Sum(a => a.Records.Count));
    }

    private static async Task<(IReadOnlyList<PublicHeading>, IReadOnlyList<PublicTableRow>, PublicTableRow?, int)> ArrestDemographicsAsync(
        PublicRead read, string table, int adultAge, DateOnly from, DateOnly to, int minimum,
        PublicEarlierIssues earlier, CancellationToken cancellationToken)
    {
        var apprehensions = await ApprehensionsAsync(read, from, to, cancellationToken);
        IReadOnlyList<(string Key, string Label)> values;
        Func<Apprehension, string> valueOf;
        if (table == PublicTables.ArrestsByAge)
        {
            // D43: juvenile arrests only as an agency total for a year. Juvenile is the record's Juvenile restriction (1.3), read
            // to decide, as the internal reports split arrests (Review, PR 4, item 4).
            var ids = apprehensions.SelectMany(a => a.Records.Select(r => r.Id)).ToList();
            var juvenileFlag = (int)RecordRestrictions.Juvenile;
            var juvenile = (await read.Db.RestrictedRecords.AsNoTracking()
                    .Where(r => ids.Contains(r.RecordId) && (r.Restrictions & juvenileFlag) != 0)
                    .Select(r => r.RecordId)
                    .ToListAsync(cancellationToken))
                .ToHashSet();
            // Or by the age the arrest's or citation's NIBRS segment gives (DE 47), as the blotter reads it.
            var arrestIds = apprehensions.SelectMany(a => a.Records.Where(r => r.IsArrest).Select(r => r.Id)).ToList();
            var citationIds = apprehensions.SelectMany(a => a.Records.Where(r => !r.IsArrest).Select(r => r.Id)).ToList();
            var access = read.Db.Access;
            var segmentAges = (await read.Db.Arrests.AsNoTracking().ReadToDecide(access).Where(x => arrestIds.Contains(x.Id))
                    .Select(x => new { x.Id, x.NibrsAge }).ToListAsync(cancellationToken))
                .Concat(await read.Db.Citations.AsNoTracking().ReadToDecide(access).Where(x => citationIds.Contains(x.Id))
                    .Select(x => new { x.Id, x.NibrsAge }).ToListAsync(cancellationToken));
            juvenile.UnionWith(segmentAges.Where(x => ExportJuveniles.ReportedAgeUnder(x.NibrsAge, adultAge)).Select(x => x.Id));
            values = [("juvenile", $"Juveniles (under {adultAge} at the time)"), ("adult", "Adults, or age not known")];
            valueOf = a => a.Records.Any(r => juvenile.Contains(r.Id)) ? "juvenile" : "adult";
        }
        else
        {
            var list = table switch
            {
                PublicTables.ArrestsBySex => NibrsCodes.Sex,
                PublicTables.ArrestsByRace => NibrsCodes.Race,
                _ => NibrsCodes.Ethnicity,
            };
            values = CodeRows(list);
            valueOf = a => Code(table switch
            {
                PublicTables.ArrestsBySex => a.Primary.Sex,
                PublicTables.ArrestsByRace => a.Primary.Race,
                _ => a.Primary.Ethnicity,
            }, list);
        }
        var counts = values.Select(v => apprehensions.Count(a => valueOf(a) == v.Key)).ToList();
        // The owner's ruling of 6 December (ruling 3): the year's apprehensions are printed by the arrests table, so this
        // table never withholds its total to protect a figure.
        var (demographic, total) = DemographicRows(values, counts, minimum, earlier, "All arrests", SharedTotal.PrintedByAnotherTable);
        return (CountColumn("Arrests"), demographic, total, apprehensions.Sum(a => a.Records.Count));
    }

    // ---------------------------------------------------------------------------------------------
    // Victims
    // ---------------------------------------------------------------------------------------------

    private static async Task<(IReadOnlyList<PublicHeading>, IReadOnlyList<PublicTableRow>, PublicTableRow?, int)> VictimsAsync(
        PublicRead read, string table, DateOnly from, DateOnly to, int minimum,
        PublicEarlierIssues earlier, CancellationToken cancellationToken)
    {
        var (start, end) = (from.DayNumber, to.DayNumber);
        var agencyId = read.AgencyId;
        var incidents = read.Incidents;
        var query = read.Db.VictimFacts.AsNoTracking()
            .Where(v => v.AgencyId == agencyId && !v.Unfounded && v.OccurredDay >= start && v.OccurredDay <= end
                        && (v.VictimType == "I" || v.VictimType == "L") && incidents.Contains(v.IncidentId));
        await read.RefuseUnclassifiedAsync(query.Select(v => v.IncidentId), cancellationToken);
        var rows = (await Limited(query.Select(v => new { v.VictimId, v.IncidentId, v.OffenseCode, v.Sex, v.Race, v.Ethnicity, v.AgeBand }), cancellationToken))
            .Where(v => IsGroupA(v.OffenseCode))
            .GroupBy(v => v.VictimId)
            .Select(g => g.First())
            .ToList();

        // Every victim table of the year counts these same victims, so prints the same total (the owner's ruling of 6 December,
        // ruling 3): each one's figures are worked out here, and the total is withheld in all of them when any needs it withheld.
        (IReadOnlyList<(string Key, string Label)> Values, IReadOnlyList<int> Counts) Figures(string key)
        {
            if (key == PublicTables.VictimsByAge)
            {
                IReadOnlyList<(string Key, string Label)> bands = ReportAgeBands.All.Select(b => (b, b == ReportAgeBands.Unknown ? "Age not known" : AgeLabel(b))).ToList();
                return (bands, bands.Select(v => rows.Count(r => (r.AgeBand is { Length: > 0 } band && ReportAgeBands.All.Contains(band) ? band : ReportAgeBands.Unknown) == v.Key)).ToList());
            }
            var list = key switch
            {
                PublicTables.VictimsBySex => NibrsCodes.Sex,
                PublicTables.VictimsByRace => NibrsCodes.Race,
                _ => NibrsCodes.Ethnicity,
            };
            var codes = CodeRows(list);
            return (codes, codes.Select(v => rows.Count(r => Code(key switch
            {
                PublicTables.VictimsBySex => r.Sex,
                PublicTables.VictimsByRace => r.Race,
                _ => r.Ethnicity,
            }, list) == v.Key)).ToList());
        }

        var (values, counts) = Figures(table);
        var shared = SharedTotal.Of(table, rows.Count, minimum, earlier, key =>
        {
            var (keyValues, keyCounts) = Figures(key);
            return (keyValues.Select(v => v.Key).ToList(), keyCounts);
        });
        var (demographic, total) = DemographicRows(values, counts, minimum, earlier, "All victims", shared);
        return (CountColumn("Victims"), demographic, total, rows.Select(r => r.IncidentId).Distinct().Count());
    }

    // ---------------------------------------------------------------------------------------------
    // Shapes
    // ---------------------------------------------------------------------------------------------

    private const string CountKey = "count";

    private static IReadOnlyList<PublicHeading> CountColumn(string unit) => [new(CountKey, unit)];

    /// <summary>
    /// The incidents with a person in the Victim role who was under <paramref name="childAge"/> (D43), by every known date of
    /// birth (the name record and the incident's copy of the person) at the occurrence or the involvement, or by the youngest
    /// age estimated on the involvement. Read to decide; nothing is shown.
    /// </summary>
    private static async Task<HashSet<Guid>> ChildVictimIncidentsAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> incidentIds, int childAge, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
            return [];
        var involvements = await db.NameInvolvements.AsNoTracking().ReadToDecide(db.Access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && incidentIds.Contains(x.OwnerId))
            .Select(x => new
            {
                x.OwnerId, x.NameId, x.RoleId, x.InvolvedOn, Born = x.Snapshot != null ? x.Snapshot.DateOfBirth : null,
                x.EstimatedAgeLow, x.EstimatedAgeHigh,
            })
            .ToListAsync(cancellationToken);
        if (involvements.Count == 0)
            return [];
        var roleIds = involvements.Select(x => x.RoleId).Distinct().ToList();
        var victimRoles = (await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(p => roleIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Value })
                .ToListAsync(cancellationToken))
            .Where(p => string.Equals(p.Value, "Victim", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Id)
            .ToHashSet();
        var victims = involvements.Where(x => victimRoles.Contains(x.RoleId)).ToList();
        if (victims.Count == 0)
            return [];
        var facts = new LinkedRecordFacts(db);
        await facts.LoadAsync(victims.Select(v => (Guid?)v.NameId).Distinct(), victims.Select(v => (Guid?)v.OwnerId).Distinct(), cancellationToken);
        return victims
            .Where(v => ExportContext.WasJuvenile([facts.BirthOf(v.NameId), v.Born], [facts.OccurredOn(v.OwnerId, zone), v.InvolvedOn], childAge)
                        || (v.EstimatedAgeLow ?? v.EstimatedAgeHigh) is { } youngest && youngest < childAge)
            .Select(v => v.OwnerId)
            .ToHashSet();
    }

    /// <summary>
    /// What the owner's ruling of 6 December (ruling 3) asks of a demographic table's total, which other tables of the year
    /// print too: whether it is printed by another table (so it is known, and withholding it here hides nothing), or must be
    /// withheld here because another table of the year withholds it, now or in an earlier issue.
    /// </summary>
    private sealed record SharedTotal(bool PrintedElsewhere, bool WithholdTogether)
    {
        public static readonly SharedTotal PrintedByAnotherTable = new(true, false);

        /// <summary>
        /// For <paramref name="table"/> with this <paramref name="sum"/>: printed elsewhere when another table of its group printed
        /// this total in an earlier issue (or always, for a total <see cref="PublicTables.TotalPrintedByAnotherTable"/>);
        /// otherwise, unless this table printed it before, withheld together when any table of the group withheld its total in
        /// an earlier issue, or would withhold it now (each worked out from the same records, with its own earlier issues).
        /// </summary>
        public static SharedTotal Of(
            string table, int sum, int minimum, PublicEarlierIssues earlier, Func<string, (IReadOnlyList<string> Keys, IReadOnlyList<int> Counts)> figures)
        {
            if (PublicTables.TotalPrintedByAnotherTable(table))
                return PrintedByAnotherTable;
            var group = PublicTables.SharedTotalGroup(table);
            PublicEarlierIssues EarlierOf(string key) => key == table ? earlier : earlier.Of(key);
            if (group.Any(key => key != table && EarlierOf(key).PrintedAs(TotalKey, CountKey, sum)))
                return PrintedByAnotherTable;
            if (earlier.PrintedAs(TotalKey, CountKey, sum))
                return new SharedTotal(false, false);
            var together = group.Any(key => EarlierOf(key).WasWithheld(TotalKey, CountKey))
                           || group.Any(key => figures(key) is var (keys, counts)
                                               && DemographicLine(keys, counts, minimum, EarlierOf(key)).WithholdTotal);
            return new SharedTotal(false, together);
        }
    }

    /// <summary>One demographic line's figures under the small-number rules, across issues too (D43), and whether its total is withheld.</summary>
    private static (IReadOnlyList<PublicSuppression> Cells, bool WithholdTotal) DemographicLine(
        IReadOnlyList<string> keys, IReadOnlyList<int> counts, int minimum, PublicEarlierIssues earlier)
    {
        var withheldBefore = Enumerable.Range(0, counts.Count).Where(i => earlier.WasWithheld(keys[i], CountKey)).ToHashSet();
        return PublicSuppressionRules.Line(counts, minimum,
            new PublicLineHistory(withheldBefore, (i, value) => earlier.PrintedAs(keys[i], CountKey, value)));
    }

    /// <summary>
    /// One demographic, one column, and its total: every figure under the small-number rules, across issues too (D43). The
    /// total is withheld when the rules withhold the line whole (its total under the minimum, or a figure they cannot keep
    /// from a reader who knows them); when an earlier issue withheld it; and when another table of the year withholds the
    /// same total (ruling 3), with a figure withheld too so this table's figures do not add up to it.
    /// </summary>
    private static (IReadOnlyList<PublicTableRow> Rows, PublicTableRow Total) DemographicRows(
        IReadOnlyList<(string Key, string Label)> values, IReadOnlyList<int> counts, int minimum, PublicEarlierIssues earlier,
        string totalLabel, SharedTotal shared)
    {
        var (shown, withholdTotal) = DemographicLine(values.Select(v => v.Key).ToList(), counts, minimum, earlier);
        var sum = counts.Sum();
        // Withheld in every table of the year that prints it, or in none (ruling 3). The rules protect every line as if its
        // total were known, since another table may print it; a total another table prints is still withheld where the
        // line's rules or an earlier issue would withhold it, in case that other table is never issued, but needs no figure
        // withheld to hide it.
        var withheldTotal = withholdTotal || earlier.WasWithheld(TotalKey, CountKey) || shared.WithholdTogether;
        if (withheldTotal && !shared.PrintedElsewhere)
        {
            var known = Enumerable.Range(0, counts.Count).Where(i => earlier.PrintedAs(values[i].Key, CountKey, counts[i])).ToHashSet();
            shown = PublicSuppressionRules.HideTotal(shown, known);
        }
        var rows = values.Select((v, i) => new PublicTableRow(v.Key, v.Label, [new PublicTableCell(CountKey, counts[i], shown[i])])).ToList();
        var totalShown = withheldTotal
            ? (sum >= 1 && sum < minimum ? PublicSuppression.Small : PublicSuppression.Complementary)
            : PublicSuppression.None;
        return (rows, new PublicTableRow(TotalKey, totalLabel, [new PublicTableCell(CountKey, sum, totalShown)]));
    }

    /// <summary>A code list's values as rows, then "Not recorded" for none.</summary>
    private static IReadOnlyList<(string Key, string Label)> CodeRows(NibrsCodeList list) =>
        [.. list.Codes.Select(c => (c.Code, c.Meaning)), (NoneKey, "Not recorded")];

    private static string Code(string? value, NibrsCodeList list) => list.Contains(value) ? value! : NoneKey;

    private static string AgeLabel(string band) => band switch
    {
        ReportAgeBands.Under10 => "Under 10",
        ReportAgeBands.From65 => "65 and over",
        _ => band.Replace("-", " to ", StringComparison.Ordinal),
    };

    private static PublicTableRow Row(string key, string label, IReadOnlyList<PublicHeading> columns, Func<string, int> count) =>
        new(key, label, columns.Select(c => new PublicTableCell(c.Key, count(c.Key), PublicSuppression.None)).ToList());

    private static IReadOnlyList<(int Key, string Label)> Months(DateOnly from, DateOnly to)
    {
        var months = new List<(int, string)>();
        for (var m = new DateOnly(from.Year, from.Month, 1); m <= to; m = m.AddMonths(1))
            months.Add((m.Year * 100 + m.Month, m.ToString("MMMM yyyy", CultureInfo.InvariantCulture)));
        return months;
    }

    private static IReadOnlyList<PublicHeading> MonthColumns(IReadOnlyList<(int Key, string Label)> months) =>
        months.Count == 1
            ? [new PublicHeading(months[0].Key.ToString(CultureInfo.InvariantCulture), months[0].Label)]
            : [.. months.Select(m => new PublicHeading(m.Key.ToString(CultureInfo.InvariantCulture), m.Label)), new PublicHeading(TotalKey, "Total")];

    private static bool InColumn(int month, string column) =>
        column == TotalKey || month.ToString(CultureInfo.InvariantCulture) == column;

    private static bool IsGroupA(string code) => NibrsOffenses.Find(code)?.Group == NibrsOffenseGroup.GroupA;

    /// <summary>The most serious kind among an apprehension's codes: violent, property, other Group A, Group B; null for none NIBRS reports.</summary>
    private static string? CategoryOf(IEnumerable<string> codes)
    {
        var known = codes.Select(NibrsOffenses.Find).OfType<NibrsOffense>().ToList();
        var groupA = known.Where(o => o.Group == NibrsOffenseGroup.GroupA).Select(o => NibrsOffenseGroups.CategoryOf(o.Code)).ToList();
        foreach (var category in new[] { NibrsOffenseGroups.Violent, NibrsOffenseGroups.Property, NibrsOffenseGroups.Other })
            if (groupA.Contains(category))
                return category;
        return known.Any(o => o.Group == NibrsOffenseGroup.GroupB) ? GroupB : null;
    }

    /// <summary>Reads at most <see cref="ReportLimits.MaxRowsRead"/> rows, refusing more (D34), never cutting.</summary>
    private static async Task<IReadOnlyList<T>> Limited<T>(IQueryable<T> query, CancellationToken cancellationToken)
    {
        var rows = await query.Take(ReportLimits.MaxRowsRead + 1).ToListAsync(cancellationToken);
        return rows.Count > ReportLimits.MaxRowsRead
            ? throw new ReportTooLargeException(string.Create(CultureInfo.InvariantCulture,
                $"This table would count more than {ReportLimits.MaxRowsRead:N0} rows. Choose a shorter period."))
            : rows;
    }

    private static string AgencyTime(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).ToString("MM/dd/yyyy h:mm tt", CultureInfo.InvariantCulture);
}

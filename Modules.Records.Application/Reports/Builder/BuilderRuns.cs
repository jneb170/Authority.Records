using System.Globalization;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;

namespace Modules.Records.Application.Reports.Builder;

/// <summary>What the reader is, as a builder plan checks them: their access, permissions, agency and place in it.</summary>
internal sealed record BuilderReader(
    IApplicationDbContext Db, RecordAccess Access, ICurrentUserContext User, IAgencyModules Modules, IUserOrganization Organization,
    Guid AgencyId, Guid JurisdictionId, Guid UserId, StateProfile State)
{
    /// <summary>The reader of the request: the tenant's agency and user, and the agency's state (D44).</summary>
    public static async Task<BuilderReader> CreateAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization,
        CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var settings = await ReportSettings.ReadAsync(db, agencyId, cancellationToken);
        return new BuilderReader(db, db.Access, user, modules, organization, agencyId, tenant.GetJurisdictionId(), tenant.GetUserId(), settings.State);
    }

    /// <summary>Whether the reader holds <paramref name="permission"/> as the lists apply it (the read, the module).</summary>
    public bool Holds(string permission) => permission switch
    {
        Permissions.IncidentRead => Access.CanReadIncidents,
        Permissions.ArrestRead => Access.CanReadArrests,
        Permissions.CitationRead => Access.CanReadCitations,
        Permissions.CaseRead => Access.CanReadIncidents && Access.CanReadCases,
        Permissions.LocationRead => Access.CanReadLocations,
        Permissions.RestrictedJuvenile => Access.Qualifies.HasFlag(RecordRestrictions.Juvenile),
        _ => User.HasPermission(permission),
    };

    /// <summary>Refuses, naming <paramref name="permission"/> (D25: "This report needs reports.officer").</summary>
    public void Require(string permission)
    {
        if (!Holds(permission))
            throw ReportRefusal.Needs(Modules, AgencyId, permission,
                heldNarrower: ReportRunContext.RestrictedHeldNarrower(User, permission));
    }
}

/// <summary>A builder definition and where it came from: sent with the request, or a saved report the reader may run.</summary>
internal sealed record BuilderDefinition(ReportDefinition Definition, SavedReport? Saved)
{
    public bool IsInline => Saved is null;
}

/// <summary>
/// One run of a builder definition (roadmap 1.28): which definition (a saved report the reader may run, or one sent with
/// the request), the reader's permissions for it (D25), the agency's (D44), the plan, the evaluation, and the result.
/// Reads that run past the timeout are refused with <c>report-too-large</c> (D34).
/// </summary>
internal static class BuilderRuns
{
    /// <summary>The definition a reference names: a saved report the reader may run (else not found), or the one it carries.</summary>
    public static async Task<BuilderDefinition> ResolveAsync(ReportReference reference, BuilderReader reader, CancellationToken cancellationToken)
    {
        if (reference.SavedReportId is { } id)
        {
            var saved = await SavedReportAccess.FindRunnableAsync(reader, id, cancellationToken);
            var definition = ReportDefinition.FromSaved(saved.Definition);
            // The catalog is fixed in code; a definition saved before a field changed is checked again, not run half-read.
            var checks = new ReportDefinitionValidator().Validate(definition);
            if (!checks.IsValid)
                throw new ValidationException(checks.Errors.Select(e => new ValidationFailure("Definition." + e.PropertyName, e.ErrorMessage)));
            return new BuilderDefinition(definition, saved);
        }
        return new BuilderDefinition(reference.Definition!, null);
    }

    /// <summary>Evaluates a builder definition for the reader, under their own permissions and visibility (D10, D25).</summary>
    public static Task<(BuilderPlan Plan, ReportRunContext Run, BuilderEvaluation.Evaluated Evaluated)> EvaluateAsync(
        BuilderDefinition definition, ReportParameters parameters, BuilderReader reader, ITenantProvider tenant, IUserLookupService users,
        CancellationToken cancellationToken) =>
        StandardReportRuns.Guarded(async () =>
        {
            // The definition's permissions first: a refusal names what is missing before the readiness answer (D34).
            var plan = await PlanAsync(definition, reader, cancellationToken);
            var run = await ReportRunContext.CreateAsync(reader.Db, tenant, reader.User, reader.Modules, users, parameters, DateTime.UtcNow, cancellationToken);
            var evaluated = await BuilderEvaluation.EvaluateAsync(plan, run, cancellationToken);
            return (plan, run, evaluated);
        });

    /// <summary>
    /// Checks a definition against the reader and resolves it (D23, D25, D44):
    /// <list type="bullet">
    /// <item>the source's reads, and <c>reports.build</c> for a definition sent with the request (running one not saved is
    /// building);</item>
    /// <item>each dimension's and filter's permissions: refused, naming the permission, rather than run without a filter
    /// the author chose;</item>
    /// <item>each row-level column's permissions: left out and named (D11);</item>
    /// <item>a Texas field for a Texas agency only;</item>
    /// <item>the units of a unit filter, the agency's, with those beneath them; the code groups it names, as the reader may
    /// use them (a saved report's, as its author chose them).</item>
    /// </list>
    /// </summary>
    public static async Task<BuilderPlan> PlanAsync(BuilderDefinition resolved, BuilderReader reader, CancellationToken cancellationToken)
    {
        var definition = resolved.Definition;
        var source = C.Find(definition.Source) ?? throw new ValidationException([new ValidationFailure("Definition.Source", "Choose a source.")]);
        foreach (var permission in source.Needs)
            reader.Require(permission);
        if (resolved.IsInline)
            reader.Require(Permissions.ReportsBuild);

        var failures = new List<ValidationFailure>();
        var used = definition.Rows.Append(definition.Columns).Concat(definition.Filters.Select(f => f.Field)).OfType<string>()
            .Where(f => f != SavedReports.PeriodDimension).Distinct(StringComparer.Ordinal).Select(source.Field).OfType<ReportFieldDefinition>().ToList();
        foreach (var field in used)
        {
            foreach (var permission in field.Needs)
                reader.Require(permission);
        }
        foreach (var field in used.Concat(definition.RowFields.Select(source.Field).OfType<ReportFieldDefinition>()).Where(f => f.TexasOnly).Distinct())
        {
            if (!reader.State.HasDpsOffenseCodeList)
                failures.Add(new ValidationFailure("Definition", $"{field.Label} is offered only to an agency whose state keeps the DPS offense code list."));
        }

        var notIncluded = new List<ReportWithheld>();
        var rowFields = new List<string>();
        foreach (var key in definition.RowFields)
        {
            var field = source.Field(key)!;
            if (field.Needs.FirstOrDefault(p => !reader.Holds(p)) is { } missing)
                notIncluded.Add(ReportLabels.Withheld($"The column {field.Label.ToLowerInvariant()}", missing));
            else if (!field.TexasOnly || reader.State.HasDpsOffenseCodeList)
                rowFields.Add(key);
        }

        var filters = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var units = new Dictionary<string, BuilderUnits>(StringComparer.Ordinal);
        IReadOnlyList<BuilderCodeGroup> groups = [];
        for (var i = 0; i < definition.Filters.Count; i++)
        {
            var filter = definition.Filters[i];
            var at = $"Definition.Filters[{i}].Values";
            switch (filter.Field)
            {
                case C.Zip:
                    filters[filter.Field] = filter.Values.Select(AreaKeys.Zip).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
                    break;
                case C.City:
                    filters[filter.Field] = filter.Values.Select(AreaKeys.City).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
                    break;
                case C.OwningUnit or C.AssignedUnit:
                {
                    var ids = filter.Values.Where(v => v != ReportFieldDefinition.None).Select(Guid.Parse).ToList();
                    var expanded = await ReportRunContext.UnitsAsync(reader.Db, reader.AgencyId, ids, at, cancellationToken);
                    units[filter.Field] = new BuilderUnits(expanded ?? new HashSet<Guid>(), filter.Values.Contains(ReportFieldDefinition.None));
                    filters[filter.Field] = filter.Values;
                    break;
                }
                case C.CodeGroup:
                    groups = await CodeGroupsAsync(filter.Values, source, resolved, reader, at, failures, cancellationToken);
                    filters[filter.Field] = Canonical(filter.Field, filter.Values);
                    break;
                case C.ChargeLevel or C.MostSeriousLevel:
                {
                    // Outside Texas a charge's level is "Felony" or "Misdemeanor" (its rows never hold a DPS level code),
                    // so a Texas level is refused rather than counted as nothing (D24).
                    var levels = Canonical(filter.Field, filter.Values);
                    if (!reader.State.HasTexasOffenseLevels
                        && levels.Where(l => l != ReportFieldDefinition.None && OffenseLevels.TryFromDpsCode(l, out _)).ToList() is { Count: > 0 } texas)
                        failures.Add(new ValidationFailure(at, $"{string.Join(", ", texas)}: a Texas offense level. Outside Texas a charge's level is Felony or Misdemeanor."));
                    filters[filter.Field] = levels;
                    break;
                }
                default:
                    filters[filter.Field] = Canonical(filter.Field, filter.Values);
                    break;
            }
        }
        if (failures.Count > 0)
            throw new ValidationException(failures);

        return new BuilderPlan
        {
            Source = source,
            Definition = definition,
            DateField = source.DateField(definition.DateField)!,
            Filters = filters,
            UnitFilters = units,
            CodeGroups = groups,
            RowFields = rowFields,
            NotIncluded = notIncluded,
            SavedReportId = resolved.Saved?.Id,
            SavedReportVersion = resolved.Saved is { } saved ? (int)Math.Min(saved.Version, int.MaxValue) : null,
            SavedReportName = resolved.Saved?.Name,
        };
    }

    /// <summary>
    /// A filter's values as the facts and <see cref="BuilderFields"/> spell them, each once. The validator accepts an open
    /// value in any spelling its check takes (a NIBRS code in lower case or with spaces, an id in upper case, a number
    /// with leading zeros, a badge in lower case), while the rows are matched exactly; so each is written as the rows hold it.
    /// </summary>
    internal static IReadOnlyList<string> Canonical(string field, IReadOnlyList<string> values) =>
        values.Select(v => Canonical(field, v)).Distinct(StringComparer.Ordinal).ToList();

    private static string Canonical(string field, string value)
    {
        var text = value.Trim();
        if (text == ReportFieldDefinition.None)
            return text;
        switch (field)
        {
            case C.OffenseCode or C.NibrsCode or C.NibrsArrestOffense or C.MostSeriousNibrsCode:
                return NibrsOffenses.Find(text)?.Code ?? text;
            case C.Court or C.Charge or C.MostSeriousCharge or C.Investigator or C.CodeGroup:
                return Guid.TryParse(text, out var id) ? id.ToString("D") : text;
            case C.Solvability or C.ViolationCount:
                return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                    ? number.ToString(CultureInfo.InvariantCulture)
                    : text;
            case C.Officer when text.StartsWith("name:", StringComparison.Ordinal) && Guid.TryParse(text[5..], out var name):
                return "name:" + name.ToString("D");
            case C.ChargeLevel or C.MostSeriousLevel:
                return ReportFieldDefinition.ChargeLevelKey(text) ?? text;
            case C.DpsCode:
                return text.ToUpperInvariant();
            case C.Officer when text.StartsWith("badge:", StringComparison.Ordinal):
                return "badge:" + text[6..].Trim().ToUpperInvariant().Replace(BuilderEvaluation.KeySeparator, '/');
            default:
                return value;
        }
    }

    /// <summary>
    /// The code groups a filter names (D26), each of a kind the source's codes can match: NIBRS groups for offenses and
    /// victims, NIBRS or (in Texas) DPS groups for charges. A definition sent with the request may use only groups the
    /// reader may use; a saved report's are the ones its author chose, as long as they still exist.
    /// </summary>
    private static async Task<IReadOnlyList<BuilderCodeGroup>> CodeGroupsAsync(
        IReadOnlyList<string> values, ReportSourceDefinition source, BuilderDefinition resolved, BuilderReader reader, string at,
        List<ValidationFailure> failures, CancellationToken cancellationToken)
    {
        var ids = values.Select(Guid.Parse).ToList();
        var found = await reader.Db.ReportCodeGroups.AsNoTracking().Where(g => ids.Contains(g.Id)).ToListAsync(cancellationToken);
        var organization = reader.Organization.For(reader.AgencyId, reader.UserId);
        var usable = found.Where(g => !resolved.IsInline || SavedReportAccess.MayUse(g.OwnerUserId, g.Sharing, g.SharedUnits, reader.UserId, organization)).ToList();
        if (usable.Count != ids.Distinct().Count())
        {
            failures.Add(new ValidationFailure(at, resolved.IsInline
                ? "A code group named is not one you may use, or no longer exists."
                : "A code group this report uses no longer exists. Its owner can change the report."));
            return [];
        }
        var kinds = source.Key is C.Offenses or C.Victims
            ? [ReportCodeGroupKinds.Nibrs]
            : reader.State.HasDpsOffenseCodeList ? ReportCodeGroupKinds.All : new[] { ReportCodeGroupKinds.Nibrs };
        foreach (var group in usable.Where(g => !kinds.Contains(g.Kind)))
            failures.Add(new ValidationFailure(at, $"The code group \"{group.Name}\" lists codes {source.Label.ToLowerInvariant()} cannot be matched by."));
        return usable.Select(g => new BuilderCodeGroup(g.Id, g.Name, g.Kind, g.CodeList.ToHashSet(StringComparer.Ordinal))).ToList();
    }

    /// <summary>The run's result: its cells, totals, comparisons and what it states about them, sorted as the definition asks.</summary>
    public static ReportResult Result(BuilderPlan plan, ReportRunContext run, ReportEvaluation evaluation)
    {
        var definition = plan.Definition;
        var (columns, rows, total) = evaluation.Table.Build(run.Period, run.Settings);
        if (definition.SortBy is { } sortBy && definition.Measures.Contains(sortBy, StringComparer.Ordinal))
        {
            // D24: by a measure, its figure for the whole period; ties by the rows' own order. Officers never (validated).
            decimal? Figure(ReportRow row) => row.Cells.FirstOrDefault(c => c.Measure == sortBy && c.Column is null or ReportTable.TotalColumn)?.Value;
            var order = rows.Select((r, i) => (r, i));
            rows = (definition.SortDescending
                    ? order.OrderByDescending(x => Figure(x.r) ?? decimal.MinValue).ThenBy(x => x.i)
                    : order.OrderBy(x => Figure(x.r) ?? decimal.MinValue).ThenBy(x => x.i))
                .Select(x => x.r).ToList();
        }

        var counted = StandardReportRuns.Counted(evaluation.Table.Items, evaluation.Table.Measures, run.Period);
        var metadata = StandardReportRuns.Metadata(run, null!, 0, Title(plan), evaluation, null, counted) with
        {
            DefinitionKey = null,
            DefinitionVersion = plan.SavedReportVersion,
            SavedReportId = plan.SavedReportId,
            HowCounted = evaluation.Explained
                .Select(m => new ReportCountingNote(m, ReportMeasures.Get(m).HowCountedDatedBy(plan.DateField.Describes)))
                .ToList(),
            Rows = definition.Rows.Count == 0 ? null : string.Join(",", definition.Rows),
            Columns = definition.Columns ?? Standard.ReportDimensions.None,
            DateBasis = plan.DateField.Key switch
            {
                C.Occurred => ReportDateBasis.Occurred,
                C.Entered => ReportDateBasis.Entered,
                C.Approved => ReportDateBasis.Approved,
                _ => null,
            },
        };
        return new ReportResult
        {
            Metadata = metadata,
            Measures = evaluation.Table.Measures.Select(StandardReportRuns.Column).ToList(),
            Columns = columns,
            Rows = rows,
            Total = total,
        };
    }

    private static string Title(BuilderPlan plan) => plan.SavedReportName ?? $"Custom report: {plan.Source.Label}";
}

/// <summary>
/// Who may run, see and change a saved report or code group (D25, D26): its owner; with <see cref="ReportSharings.Agency"/>,
/// everyone in the agency who may run reports; with <see cref="ReportSharings.Units"/>, members of the listed units and the
/// units beneath them. Another agency's, a deleted one, and one not shared with the reader are not found, never refused.
/// </summary>
internal static class SavedReportAccess
{
    public static bool MayUse(Guid ownerUserId, string sharing, IReadOnlyList<Guid> units, Guid userId, UserOrganization organization) =>
        ownerUserId == userId
        || sharing == ReportSharings.Agency
        || (sharing == ReportSharings.Units && units.Any(organization.UnitsAndAncestors.Contains));

    /// <summary>The saved report <paramref name="id"/> if the reader may run it; else "Saved report not found." (404).</summary>
    public static async Task<SavedReport> FindRunnableAsync(BuilderReader reader, Guid id, CancellationToken cancellationToken)
    {
        var report = await reader.Db.SavedReports.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (report is null || !MayUse(report.OwnerUserId, report.Sharing, report.SharedUnits, reader.UserId, reader.Organization.For(reader.AgencyId, reader.UserId)))
            throw new InvalidOperationException("Saved report not found.");
        return report;
    }
}

using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// The officers a custom report's officer filter may choose (roadmap 1.28, spec Review "PR 8", item 4): the officers
/// printed on the issued citations the reader may open (D16). Scoped as officer figures are (<see cref="ReportPeople"/>):
/// <see cref="Permissions.ReportsOfficer"/>, the citations source's read and, for the whole list,
/// <see cref="Permissions.ReportsBuild"/>, each refused naming it; only the records the reader may open (D10). With
/// <paramref name="Keys"/>, only those officers: a saved report's filter named for a reader who runs it without building
/// (the owner's ruling of 6 December 2026 on #496). Audited as a List naming, for each officer listed, their name record,
/// or for an officer known only by a badge the citation their label is read from.
/// </summary>
/// <param name="Keys">
/// The officer filter's values to name, as a saved definition holds them (spelt as the filter matches them,
/// <see cref="BuilderRuns.Canonical(string, IReadOnlyList{string})"/>), or null for every officer, which needs
/// <see cref="Permissions.ReportsBuild"/>. Personnel identifiers, so the audit row says only that they were given: it
/// names each officer listed.
/// </param>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.List)]
public sealed record GetReportOfficersQuery([property: AuditRedact(AuditMask.Omit)] IReadOnlyList<string>? Keys = null)
    : IRequest<IReadOnlyList<ReportFilterPersonDto>>;

/// <summary>
/// The investigators a custom report's investigator filter may choose (roadmap 1.28, spec Review "PR 8", item 4): the
/// investigators of the cases the reader may open (D17). Scoped as investigator figures are (<see cref="ReportPeople"/>):
/// <see cref="Permissions.ReportsOfficer"/>, the cases source's reads and, for the whole list,
/// <see cref="Permissions.ReportsBuild"/>, each refused naming it; only the cases the reader may open (D10). With
/// <paramref name="Keys"/>, only those investigators, as <see cref="GetReportOfficersQuery"/>. Audited as a List naming
/// each investigator listed by their user.
/// </summary>
/// <param name="Keys">The investigator filter's values (user ids) to name, or null for every investigator (<see cref="Permissions.ReportsBuild"/>).</param>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.List)]
public sealed record GetReportInvestigatorsQuery([property: AuditRedact(AuditMask.Omit)] IReadOnlyList<string>? Keys = null)
    : IRequest<IReadOnlyList<ReportFilterPersonDto>>;

/// <summary>
/// The keys asked about, when any are: as many as one definition's filters hold (<see cref="SavedReports.MaxFilterValues"/>),
/// each no longer than a filter's value (<see cref="SavedReports.FilterValueMaxLength"/>).
/// </summary>
public sealed class GetReportOfficersValidator : AbstractValidator<GetReportOfficersQuery>
{
    public GetReportOfficersValidator()
    {
        RuleFor(q => q.Keys).Must(ReportPeopleKeys.CountAllowed).WithMessage(ReportPeopleKeys.CountMessage);
        RuleForEach(q => q.Keys).Must(ReportPeopleKeys.ValueAllowed).WithMessage(ReportPeopleKeys.ValueMessage);
    }
}

/// <inheritdoc cref="GetReportOfficersValidator"/>
public sealed class GetReportInvestigatorsValidator : AbstractValidator<GetReportInvestigatorsQuery>
{
    public GetReportInvestigatorsValidator()
    {
        RuleFor(q => q.Keys).Must(ReportPeopleKeys.CountAllowed).WithMessage(ReportPeopleKeys.CountMessage);
        RuleForEach(q => q.Keys).Must(ReportPeopleKeys.ValueAllowed).WithMessage(ReportPeopleKeys.ValueMessage);
    }
}

internal static class ReportPeopleKeys
{
    public static readonly string CountMessage = $"Ask about 1 to {SavedReports.MaxFilterValues} values.";
    public static readonly string ValueMessage = $"Each value is 1 to {SavedReports.FilterValueMaxLength} characters.";

    public static bool CountAllowed(IReadOnlyList<string>? keys) => keys is null || keys.Count is > 0 and <= SavedReports.MaxFilterValues;

    public static bool ValueAllowed(string? key) => !string.IsNullOrWhiteSpace(key) && key.Length <= SavedReports.FilterValueMaxLength;
}

/// <summary>
/// One value of the officer or investigator filter, sorted by its label and never by a count (D16): <c>key</c> is the
/// filter's value (an officer's <c>name:</c> and name record id, else <c>badge:</c> and the badge upper-cased; an
/// investigator's user id) and <c>label</c> what a run labels it (the officer as printed on the latest of the reader's
/// citations that carry the key, with the badge; the investigator's name, "User without a name" where that name is an
/// email, or "A former user"). The filter's <c>none</c> ("Not recorded", "No investigator assigned") is not listed: every
/// reader may choose it.
/// </summary>
public sealed record ReportFilterPersonDto(string Key, string Label) : IAuditSubject
{
    /// <summary>The record its audit row names (roadmap 1.4); internal, so it is never serialized.</summary>
    internal AuditSubject Subject { get; init; }

    public AuditSubject GetAuditSubject() => Subject;
}

/// <summary>
/// What the two lists share. Each is read only as an officer or investigator figure may be (D16, D17, D27, D29):
/// <list type="bullet">
/// <item><see cref="Permissions.ReportsOfficer"/> first, since every such figure needs it, then, for the whole list,
/// <see cref="Permissions.ReportsBuild"/>, since only a definition being built takes a filter's values, then the source's
/// reads and the field's, as the catalog offers the field (D23); a reader without one is refused, naming it
/// (<c>report-needs-permission</c>, or <c>module-switched-off</c>), and gets nothing;</item>
/// <item>with keys, no <see cref="Permissions.ReportsBuild"/> (the owner's ruling of 6 December 2026 on #496): a reader who
/// runs a saved report without building sees the names its filter holds, and only those. The same reader sees every one
/// of these names already, in the standard report on the same records (D16's citations by officer, the case workload
/// by investigator), which needs the same permissions; the keys only narrow what is listed;</item>
/// <item>only the keys on the records the reader may open, through the facts' semi-join on each type's visible set (D10):
/// an officer or investigator known only from records restricted from the reader, or from another agency's, is not
/// listed, so a list says no more than the reader's own runs would;</item>
/// <item>agency-wide under that visibility, as officer rows are until 1.3's scopes (D29);</item>
/// <item><c>report-facts-building</c> until the facts are first built: an empty list must never read as "none", and
/// <c>report-too-large</c> for a read that runs past a run's time limit (D34).</item>
/// </list>
/// </summary>
internal static class ReportPeople
{
    public static async Task<BuilderReader> ReaderAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization,
        string sourceKey, string fieldKey, bool whole, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        reader.Require(Permissions.ReportsOfficer);
        if (whole)
            reader.Require(Permissions.ReportsBuild);
        var source = C.Find(sourceKey) ?? throw new InvalidOperationException($"The catalog has no source {sourceKey}.");
        var field = source.Fields.Single(f => f.Key == fieldKey);
        foreach (var permission in source.Needs.Concat(field.Needs).Distinct(StringComparer.Ordinal))
            reader.Require(permission);
        await ReportFactsReadiness.EnsureReadableAsync(db, reader.AgencyId, cancellationToken);
        // As a run (D34): its reads are bounded in time, and one that runs past it is report-too-large, never a 500.
        db.SetCommandTimeout(TimeSpan.FromSeconds(ReportLimits.TimeoutSeconds));
        return reader;
    }

    /// <summary>
    /// The investigators' names as a report tells them. An account whose name is an email has no name to tell, but it is
    /// somebody to be found, not "A former user": it is <see cref="OrganizationDtos.UserWithoutName"/>. An id left out of
    /// the answer is the caller's "A former user".
    /// </summary>
    public static async Task<Dictionary<Guid, string>> InvestigatorNamesAsync(
        IUserLookupService users, IEnumerable<Guid> ids, Guid jurisdictionId, CancellationToken cancellationToken) =>
        (await users.GetNamesAsHeldAsync(ids, jurisdictionId, cancellationToken))
            .ToDictionary(n => n.Key, n => AccountNames.NameButNoEmail(n.Value) ?? OrganizationDtos.UserWithoutName);

    /// <summary>
    /// The values in label order, no two read alike, so a choice never stands for another unseen: where labels are shared,
    /// <paramref name="told"/> may say what tells the values apart (an officer on a name record, or by badge only), and
    /// any still shared are numbered.
    /// </summary>
    public static IReadOnlyList<ReportFilterPersonDto> Distinguished(IEnumerable<ReportFilterPersonDto> values, Func<ReportFilterPersonDto, string?>? told = null)
    {
        static List<ReportFilterPersonDto> Sorted(IEnumerable<ReportFilterPersonDto> list) =>
            list.OrderBy(v => v.Label, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.Key, StringComparer.Ordinal).ToList();
        static bool Shared(IReadOnlyList<ReportFilterPersonDto> list, ReportFilterPersonDto v) =>
            list.Count(o => string.Equals(o.Label, v.Label, StringComparison.OrdinalIgnoreCase)) > 1;

        var list = Sorted(values);
        if (told is not null)
            list = Sorted(list.Select(v => Shared(list, v) && told(v) is { } words ? v with { Label = $"{v.Label}, {words}" } : v));
        var numbered = list.GroupBy(v => v.Label, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.Count() == 1 ? [.. g] : g.Select((v, i) => v with { Label = $"{v.Label} ({i + 1})" }));
        return Sorted(numbered);
    }

    /// <summary>
    /// The values listed: every one for the whole list, else only those whose key is asked about, spelt as the filter
    /// matches them. Labels are the whole list's, so a value reads as the builder's checklist shows it.
    /// </summary>
    public static IReadOnlyList<ReportFilterPersonDto> Only(IReadOnlyList<ReportFilterPersonDto> values, string field, IReadOnlyList<string>? keys)
    {
        if (keys is null)
            return values;
        var asked = BuilderRuns.Canonical(field, keys).ToHashSet(StringComparer.Ordinal);
        return values.Where(v => asked.Contains(v.Key)).ToList();
    }
}

public sealed class GetReportOfficersHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserOrganization organization) : IRequestHandler<GetReportOfficersQuery, IReadOnlyList<ReportFilterPersonDto>>
{
    /// <summary>
    /// Each officer key on the issued citations the reader may open (D10), labelled as a run labels it (D16): the officer as
    /// printed on the latest of those citations that carries the key. The key is spelt as the builder's filter matches it.
    /// </summary>
    public async Task<IReadOnlyList<ReportFilterPersonDto>> Handle(GetReportOfficersQuery request, CancellationToken cancellationToken)
    {
        var reader = await ReportPeople.ReaderAsync(db, tenant, user, modules, organization, C.Citations, C.Officer, request.Keys is null, cancellationToken);
        return ReportPeople.Only(await StandardReportRuns.Guarded(() => ReadAsync(reader, cancellationToken)), C.Officer, request.Keys);
    }

    private async Task<IReadOnlyList<ReportFilterPersonDto>> ReadAsync(BuilderReader reader, CancellationToken cancellationToken)
    {
        var visible = db.CitationFacts.AsNoTracking().WhereCitationVisibleTo(db, reader.Access).Where(f => f.OfficerKey != null);
        var latest = await visible
            .GroupBy(f => f.OfficerKey!)
            .Select(g => new { Key = g.Key, RecordNumber = g.Max(f => f.RecordNumber) })
            .ToListAsync(cancellationToken);
        if (latest.Count == 0)
            return [];

        var numbers = latest.Select(l => l.RecordNumber).Distinct().ToList();
        var citations = await visible.Where(f => numbers.Contains(f.RecordNumber))
            .Select(f => new { f.RecordNumber, f.CitationId })
            .ToListAsync(cancellationToken);
        var citationOf = citations.GroupBy(c => c.RecordNumber).ToDictionary(g => g.Key, g => g.First().CitationId);
        var labels = await StandardReportEvaluators.OfficerLabelsAsync(db, citations.Select(c => c.CitationId), cancellationToken);

        // Two fact keys that differ only by the separator ("badge:12|3", "badge:12/3") are one filter value: the latest
        // citation's label stands for it, so the newest come first into the grouping.
        var officers = latest
            .OrderByDescending(l => l.RecordNumber)
            .Select(l => new ReportFilterPersonDto(
                l.Key.Replace(BuilderEvaluation.KeySeparator, '/'),
                labels.TryGetValue(l.Key, out var label) ? label : Unlabelled(l.Key))
            {
                Subject = NameRecordOf(l.Key) is { } nameId
                    ? AuditSubject.ById(AuditSubjects.Name, nameId)
                    : citationOf.TryGetValue(l.RecordNumber, out var citation)
                        ? new AuditSubject(AuditSubjects.Citation, citation, l.RecordNumber)
                        : AuditSubject.ByNumber(AuditSubjects.Citation, l.RecordNumber),
            })
            .GroupBy(o => o.Key, StringComparer.Ordinal)
            .Select(g => g.First());
        // One officer on a name record on some citations and by badge alone on others has two keys and the same label.
        return ReportPeople.Distinguished(officers, o => o.Key.StartsWith("badge:", StringComparison.Ordinal) ? "by badge only" : "on a name record");
    }

    private static Guid? NameRecordOf(string key) =>
        key.StartsWith("name:", StringComparison.Ordinal) && Guid.TryParseExact(key[5..], "D", out var id) ? id : null;

    /// <summary>
    /// An officer key whose citation's profile no longer gives it (the officer was changed since the facts were written, and
    /// the facts are being refreshed): the badge where the key is one, else a plain word, never the name record's id.
    /// </summary>
    private static string Unlabelled(string key) =>
        key.StartsWith("badge:", StringComparison.Ordinal) ? $"Officer ({key[6..].Replace(BuilderEvaluation.KeySeparator, '/')})" : "Officer";
}

public sealed class GetReportInvestigatorsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserOrganization organization,
    IUserLookupService users) : IRequestHandler<GetReportInvestigatorsQuery, IReadOnlyList<ReportFilterPersonDto>>
{
    /// <summary>
    /// The label of an investigator who is no longer a named user in the jurisdiction, as a run labels them. One with an email
    /// for a name is not this (<see cref="ReportPeople.InvestigatorNamesAsync"/>).
    /// </summary>
    public const string FormerUser = "A former user";

    /// <summary>
    /// Each investigator of the cases the reader may open (D10, by the case list's rule), by name as a run labels them (D17).
    /// </summary>
    public async Task<IReadOnlyList<ReportFilterPersonDto>> Handle(GetReportInvestigatorsQuery request, CancellationToken cancellationToken)
    {
        var reader = await ReportPeople.ReaderAsync(db, tenant, user, modules, organization, C.Cases, C.Investigator, request.Keys is null, cancellationToken);
        return ReportPeople.Only(await StandardReportRuns.Guarded(() => ReadAsync(reader, cancellationToken)), C.Investigator, request.Keys);
    }

    private async Task<IReadOnlyList<ReportFilterPersonDto>> ReadAsync(BuilderReader reader, CancellationToken cancellationToken)
    {
        var ids = await db.CaseFacts.AsNoTracking().WhereVisibleTo(db, reader.Access)
            .Where(f => f.InvestigatorUserId != null)
            .Select(f => f.InvestigatorUserId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (ids.Count == 0)
            return [];

        var names = await ReportPeople.InvestigatorNamesAsync(users, ids, reader.JurisdictionId, cancellationToken);
        // Two users of one name, or several former users, are numbered (ReportPeople.Distinguished).
        return ReportPeople.Distinguished(ids.Select(id => new ReportFilterPersonDto(id.ToString("D"), names.GetValueOrDefault(id, FormerUser))
        {
            Subject = AuditSubject.ById(AuditSubjects.User, id),
        }));
    }
}

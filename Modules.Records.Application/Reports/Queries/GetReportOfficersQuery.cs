using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// The officers and investigators a custom report may filter on (roadmap 1.28, spec Review "PR 8", item 4): the builder's
/// officer filter (the officer printed on a citation, D16) and investigator filter (a case's investigator, D17) choose from
/// this. It is scoped as the officer figures are:
/// <list type="bullet">
/// <item>it needs <see cref="Permissions.ReportsOfficer"/>, which every officer or investigator figure needs (D16, D17,
/// D27), and <see cref="Permissions.ReportsBuild"/>, since only a definition being built takes a filter's values (D27);
/// a reader without either is refused, naming it, and gets nothing;</item>
/// <item>it lists only the keys of the records the reader may open (D10): the officers on the issued citations, and the
/// investigators of the cases, that the reader's own runs would count. An officer whose only citations are restricted
/// from the reader is not listed, so the list says no more than a run would;</item>
/// <item>each list needs its source's read, as the catalog's fields do (D23): officers the citations source's, investigators
/// the cases source's. A reader without it gets that list empty.</item>
/// </list>
/// Until 1.3's scopes, officer rows cover every officer in the agency for a holder (D29), and so does this list. Audited as
/// a List naming each officer's name record and each investigator's user account (badge-only officers have no record).
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.List)]
public sealed record GetReportOfficersQuery : IRequest<ReportOfficersDto>;

/// <summary>
/// The values the builder's officer and investigator filters may take, each sorted by its label and never by a count
/// (D16). A filter's "Not recorded" or "No investigator assigned" (<c>none</c>) is not listed: every reader may choose it.
/// </summary>
/// <param name="Officers">
/// The officers printed on the issued citations the reader may open: <c>key</c> is the officer filter's value (<c>name:</c>
/// and the officer's name record id, else <c>badge:</c> and the badge or identifier upper-cased), <c>label</c> the officer
/// as printed on the latest of those citations, with the badge (D16).
/// </param>
/// <param name="Investigators">
/// The investigators of the cases the reader may open: <c>key</c> is the investigator filter's value (the user id),
/// <c>label</c> the user's name, or "A former user" for one no longer in the jurisdiction.
/// </param>
public sealed record ReportOfficersDto(IReadOnlyList<ReportOfficerDto> Officers, IReadOnlyList<ReportOfficerDto> Investigators)
    : IAuditSubjects
{
    /// <summary>
    /// Who the answer names, for its audit row (roadmap 1.4): each officer by their name record and each investigator by
    /// their user account. An officer known only by a badge has no record to name.
    /// </summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Officers.Select(o => o.Key.StartsWith(OfficerNamePrefix, StringComparison.Ordinal)
                             && Guid.TryParseExact(o.Key[OfficerNamePrefix.Length..], "D", out var nameId)
                ? AuditSubject.ById(AuditSubjects.Name, nameId)
                : (AuditSubject?)null)
            .OfType<AuditSubject>()
            .Concat(Investigators.Select(i => Guid.TryParseExact(i.Key, "D", out var userId)
                    ? AuditSubject.ById(AuditSubjects.User, userId)
                    : (AuditSubject?)null)
                .OfType<AuditSubject>());

    private const string OfficerNamePrefix = "name:";
}

/// <summary>One value of the officer or investigator filter: the key a filter names, and the label a person reads.</summary>
public sealed record ReportOfficerDto(string Key, string Label);

public sealed class GetReportOfficersHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserOrganization organization,
    IUserLookupService users) : IRequestHandler<GetReportOfficersQuery, ReportOfficersDto>
{
    /// <summary>The label of an investigator who is no longer a named user in the jurisdiction, as a run labels them.</summary>
    public const string FormerUser = "A former user";

    public async Task<ReportOfficersDto> Handle(GetReportOfficersQuery request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        // The restricted permission first: a reader without it is told so whatever else they hold.
        reader.Require(Permissions.ReportsOfficer);
        reader.Require(Permissions.ReportsBuild);
        // As every report: an empty table must never read as "no officers" (D34).
        await ReportFactsReadiness.EnsureReadableAsync(db, reader.AgencyId, cancellationToken);

        var officers = Offered(reader, C.Citations, C.Officer)
            ? await OfficersAsync(reader, cancellationToken)
            : [];
        var investigators = Offered(reader, C.Cases, C.Investigator)
            ? await InvestigatorsAsync(reader, cancellationToken)
            : [];
        return new ReportOfficersDto(officers, investigators);
    }

    /// <summary>Whether the reader may use <paramref name="fieldKey"/> of <paramref name="sourceKey"/>, as the catalog offers it (D23).</summary>
    private static bool Offered(BuilderReader reader, string sourceKey, string fieldKey) =>
        C.Find(sourceKey) is { } source
        && source.Fields.FirstOrDefault(f => f.Key == fieldKey) is { } field
        && source.Needs.All(reader.Holds)
        && field.Needs.All(reader.Holds);

    /// <summary>
    /// Each officer key on the issued citations the reader may open (D10), labelled as a run labels it (D16): the officer as
    /// printed on the latest of those citations that carries the key. The key is spelt as the builder's filter matches it.
    /// </summary>
    private async Task<IReadOnlyList<ReportOfficerDto>> OfficersAsync(BuilderReader reader, CancellationToken cancellationToken)
    {
        var visible = db.CitationFacts.AsNoTracking().WhereCitationVisibleTo(db, reader.Access).Where(f => f.OfficerKey != null);
        var latest = await visible
            .GroupBy(f => f.OfficerKey!)
            .Select(g => new { Key = g.Key, RecordNumber = g.Max(f => f.RecordNumber) })
            .ToListAsync(cancellationToken);
        if (latest.Count == 0)
            return [];

        var numbers = latest.Select(l => l.RecordNumber).Distinct().ToList();
        var citations = await visible.Where(f => numbers.Contains(f.RecordNumber)).Select(f => f.CitationId).ToListAsync(cancellationToken);
        var labels = await StandardReportEvaluators.OfficerLabelsAsync(db, citations, cancellationToken);

        // Two fact keys that differ only by the separator ("badge:12|3", "badge:12/3") are one filter value: the latest
        // citation's label stands for it, so the newest come first into the grouping.
        return latest
            .OrderByDescending(l => l.RecordNumber)
            .Select(l => new ReportOfficerDto(
                l.Key.Replace(BuilderEvaluation.KeySeparator, '/'),
                labels.TryGetValue(l.Key, out var label) ? label : Unlabelled(l.Key)))
            .GroupBy(o => o.Key, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(o => o.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(o => o.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// An officer key whose citation's profile no longer gives it (the officer was changed since the facts were written, and
    /// the facts are being refreshed): the badge where the key is one, else a plain word, never the name record's id.
    /// </summary>
    private static string Unlabelled(string key) =>
        key.StartsWith("badge:", StringComparison.Ordinal) ? $"Officer ({key[6..].Replace(BuilderEvaluation.KeySeparator, '/')})" : "Officer";

    /// <summary>
    /// Each investigator of the cases the reader may open (D10, by the case list's rule), by name as a run labels them (D17).
    /// Several former users are numbered, so no two choices read the same.
    /// </summary>
    private async Task<IReadOnlyList<ReportOfficerDto>> InvestigatorsAsync(BuilderReader reader, CancellationToken cancellationToken)
    {
        var ids = await db.CaseFacts.AsNoTracking().WhereVisibleTo(db, reader.Access)
            .Where(f => f.InvestigatorUserId != null)
            .Select(f => f.InvestigatorUserId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (ids.Count == 0)
            return [];

        var names = await users.GetNamesInJurisdictionAsync(ids, reader.JurisdictionId, cancellationToken);
        var named = ids.Where(names.ContainsKey)
            .Select(id => new ReportOfficerDto(id.ToString("D"), names[id]))
            .OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Key, StringComparer.Ordinal);
        var former = ids.Where(id => !names.ContainsKey(id)).Order().ToList();
        return
        [
            .. named,
            .. former.Select((id, i) => new ReportOfficerDto(id.ToString("D"), former.Count == 1 ? FormerUser : $"{FormerUser} ({i + 1})")),
        ];
    }
}

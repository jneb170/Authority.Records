using System.Text.Json.Serialization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Reports.Saved;

/// <summary>Who a saved report or code group is shared with besides its owner (D25).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportSharing>))]
public enum ReportSharing
{
    /// <summary>Only the owner (the default).</summary>
    Private,

    /// <summary>Members of the listed units and the units beneath them.</summary>
    Units,

    /// <summary>Every holder of <c>reports.run</c> in the agency.</summary>
    Agency,
}

/// <summary>
/// A saved report as its readers see it (D25): its definition, owner, sharing and last change, with <c>version</c> for the
/// next change (<c>expectedVersion</c>), and what the reader may do with it.
/// </summary>
/// <param name="Definition">
/// The definition as this reader may read it: a filter on a field whose permission they lack (D23; an officer's or an
/// investigator's, which need <c>reports.officer</c>) keeps its field and loses its values, so a sharee who may not run it
/// does not learn whom it is about. <paramref name="NotIncluded"/> names each such filter and the permission it needs.
/// </param>
/// <param name="MayChange">
/// The reader owns it, may build, may read its whole definition and holds every permission it uses: offer to edit it and
/// share it. False while <paramref name="NotIncluded"/> withholds part of it, or a save would refuse the reader a
/// permission (an owner whose role changed). Such an owner is offered less than the server allows: it still takes their
/// share, and <paramref name="MayUnshareOrDelete"/> offers to make the report private or delete it.
/// </param>
/// <param name="MayUnshareOrDelete">The reader may unshare or delete it: its owner, or a holder of <c>admin.config</c>.</param>
/// <param name="NotIncluded">What the definition withholds from this reader, and why (D11's wording): empty for most.</param>
public sealed record SavedReportDto(
    Guid Id,
    string Name,
    string? Description,
    ReportDefinition Definition,
    Guid OwnerUserId,
    bool IsMine,
    ReportSharing Sharing,
    IReadOnlyList<Guid> SharedUnitIds,
    DateTime LastChangedUtc,
    Guid Version,
    bool MayChange,
    bool MayUnshareOrDelete,
    IReadOnlyList<ReportWithheld> NotIncluded);

/// <summary>A saved report in a list: what the reports list shows of it (its owner, last change and sharing).</summary>
public sealed record SavedReportSummaryDto(
    Guid Id, string Name, string? Description, string Source, ReportOutput Output, Guid OwnerUserId, bool IsMine,
    ReportSharing Sharing, DateTime LastChangedUtc, Guid Version);

/// <summary>
/// The saved reports a reader may run, in the reports list's groups: their own, and those shared with one of their units or
/// with the agency. <paramref name="Others"/> holds the agency's other reports for a holder of <c>admin.config</c>, who may
/// unshare or delete any (for staff who leave), and is empty for everyone else.
/// </summary>
public sealed record SavedReportsDto(
    IReadOnlyList<SavedReportSummaryDto> Mine, IReadOnlyList<SavedReportSummaryDto> SharedWithMe, IReadOnlyList<SavedReportSummaryDto> Others);

// ---- Commands ------------------------------------------------------------------------------------------------------

/// <summary>
/// Saves a custom report (D25): with no <paramref name="Id"/>, a new private report owned by the reader (also "Save as",
/// a copy of a report they may run); with one, a change by its owner, at <paramref name="ExpectedVersion"/>. The definition
/// is checked against the catalog and against the author: a field they may not use, a code group they may not use, or a
/// Texas field outside Texas is refused, so nobody saves a report they could not run. Its event is the change's audit row
/// (D31), which names the report, never a record.
/// </summary>
/// <param name="Name">Typed text others will read (1 to 100 characters): the screen asks the author not to name a person.</param>
/// <param name="Description">Typed text, at most 500 characters.</param>
[RequiresPermission(Permissions.ReportsBuild)]
[Audited(AuditKind.Change, Subject = AuditSubjects.SavedReport, SubjectKey = nameof(Id))]
public sealed record SaveReportCommand(
    Guid? Id,
    Guid? ExpectedVersion,
    [property: AuditRedact(AuditMask.FreeText)] string Name,
    [property: AuditRedact(AuditMask.FreeText)] string? Description,
    ReportDefinition Definition) : IRequest<SavedReportDto>;

public sealed class SaveReportCommandValidator : AbstractValidator<SaveReportCommand>
{
    public SaveReportCommandValidator()
    {
        RuleFor(c => c.Id).NotEqual(Guid.Empty).When(c => c.Id is not null);
        RuleFor(c => c.ExpectedVersion).NotNull().When(c => c.Id is not null).WithMessage("Send the report's version as you read it.");
        RuleFor(c => c.Name).NotEmpty().MaximumLength(SavedReports.NameMaxLength);
        RuleFor(c => c.Description).MaximumLength(SavedReports.DescriptionMaxLength);
        RuleFor(c => c.Definition).NotNull().SetValidator(new ReportDefinitionValidator());
    }
}

/// <summary>
/// Shares a saved report (D25): privately, with units (their members and the units beneath them), or with the agency. Its
/// owner shares it; a holder of <c>admin.config</c> may only unshare it (make it private).
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Change, Subject = AuditSubjects.SavedReport, SubjectKey = nameof(Id))]
public sealed record ShareReportCommand(Guid Id, Guid? ExpectedVersion, ReportSharing Sharing, IReadOnlyList<Guid> UnitIds) : IRequest<SavedReportDto>;

public sealed class ShareReportCommandValidator : AbstractValidator<ShareReportCommand>
{
    public ShareReportCommandValidator()
    {
        RuleFor(c => c.Id).NotEmpty();
        RuleFor(c => c.ExpectedVersion).NotNull().WithMessage("Send the report's version as you read it.");
        SharingRules.Add(this, c => c.Sharing, c => c.UnitIds);
    }
}

/// <summary>Deletes a saved report (soft: it no longer runs). Its owner, or a holder of <c>admin.config</c> (D25).</summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Change, Subject = AuditSubjects.SavedReport, SubjectKey = nameof(Id))]
public sealed record DeleteReportCommand(Guid Id, Guid? ExpectedVersion) : IRequest;

public sealed class DeleteReportCommandValidator : AbstractValidator<DeleteReportCommand>
{
    public DeleteReportCommandValidator()
    {
        RuleFor(c => c.Id).NotEmpty();
        RuleFor(c => c.ExpectedVersion).NotNull().WithMessage("Send the report's version as you read it.");
    }
}

// ---- Queries -------------------------------------------------------------------------------------------------------

/// <summary>The reports list's saved reports (D25): mine and shared with me. A definition holds no records: a Reference read.</summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Reference)]
public sealed record GetSavedReportsQuery : IRequest<SavedReportsDto>;

/// <summary>One saved report the reader may run (or, for <c>admin.config</c>, any of the agency's); else not found.</summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Reference)]
public sealed record GetSavedReportQuery(Guid Id) : IRequest<SavedReportDto>;

// ---- Handlers ------------------------------------------------------------------------------------------------------

public sealed class SaveReportHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization)
    : IRequestHandler<SaveReportCommand, SavedReportDto>
{
    public async Task<SavedReportDto> Handle(SaveReportCommand request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        reader.Require(Permissions.ReportsRun); // D27: building is checked with running.
        // The author may run what they save: the same checks as a run of it (D25).
        await BuilderRuns.PlanAsync(new BuilderDefinition(request.Definition, null), reader, cancellationToken);

        var definition = request.Definition.ToSaved();
        SavedReport report;
        if (request.Id is { } id)
        {
            report = await SavedReportChanges.FindAsync(db, reader, id, cancellationToken);
            if (report.OwnerUserId != reader.UserId)
                throw new UnauthorizedAccessException("Only the report's owner changes it. Save a copy to change it yourself.");
            report.EnsureVersion(request.ExpectedVersion);
            report.Update(request.Name, request.Description, definition);
        }
        else
        {
            report = SavedReport.Create(reader.JurisdictionId, reader.AgencyId, reader.UserId, request.Name, request.Description, definition);
            db.SavedReports.Add(report);
        }
        await db.SaveChangesAsync(cancellationToken);
        return SavedReportChanges.ToDto(report, reader);
    }
}

public sealed class ShareReportHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization)
    : IRequestHandler<ShareReportCommand, SavedReportDto>
{
    public async Task<SavedReportDto> Handle(ShareReportCommand request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var report = await SavedReportChanges.FindAsync(db, reader, request.Id, cancellationToken);
        var byOwner = SavedReportChanges.RequireShare(report.OwnerUserId, request.Sharing, reader, "report");
        await SharingRules.EnsureAgencyUnitsAsync(db, reader.AgencyId, request.UnitIds, cancellationToken);
        report.EnsureVersion(request.ExpectedVersion);
        report.Share(request.Sharing.ToString(), request.UnitIds, byOwner);
        await db.SaveChangesAsync(cancellationToken);
        return SavedReportChanges.ToDto(report, reader);
    }
}

public sealed class DeleteReportHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization)
    : IRequestHandler<DeleteReportCommand>
{
    public async Task Handle(DeleteReportCommand request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var report = await SavedReportChanges.FindAsync(db, reader, request.Id, cancellationToken);
        var byOwner = SavedReportChanges.RequireDelete(report.OwnerUserId, reader, "report");
        report.EnsureVersion(request.ExpectedVersion);
        report.Delete(byOwner);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class GetSavedReportsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization)
    : IRequestHandler<GetSavedReportsQuery, SavedReportsDto>
{
    public async Task<SavedReportsDto> Handle(GetSavedReportsQuery request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var place = organization.For(reader.AgencyId, reader.UserId);
        var admin = reader.Holds(Permissions.AdminConfig);
        // The agency's reports (the query filters hold the agency and leave out deleted ones), few enough to sort here.
        var all = await db.SavedReports.AsNoTracking().OrderBy(r => r.Name).ToListAsync(cancellationToken);
        SavedReportSummaryDto Summary(SavedReport r) => new(
            r.Id, r.Name, r.Description, r.Source, ReportDefinition.FromSaved(r.Definition).Output, r.OwnerUserId, r.OwnerUserId == reader.UserId,
            Enum.Parse<ReportSharing>(r.Sharing), r.ModifiedAt ?? r.CreatedAt, r.ContentVersion);
        var mine = all.Where(r => r.OwnerUserId == reader.UserId).ToList();
        var shared = all.Where(r => r.OwnerUserId != reader.UserId && SavedReportAccess.MayUse(r.OwnerUserId, r.Sharing, r.SharedUnits, reader.UserId, place)).ToList();
        var others = admin ? all.Except(mine).Except(shared).ToList() : [];
        return new SavedReportsDto(mine.Select(Summary).ToList(), shared.Select(Summary).ToList(), others.Select(Summary).ToList());
    }
}

public sealed class GetSavedReportHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization)
    : IRequestHandler<GetSavedReportQuery, SavedReportDto>
{
    public async Task<SavedReportDto> Handle(GetSavedReportQuery request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var report = await SavedReportChanges.FindAsync(db, reader, request.Id, cancellationToken);
        return SavedReportChanges.ToDto(report, reader);
    }
}

/// <summary>What saved reports and code groups share: finding one, who may change it, and how it reads.</summary>
internal static class SavedReportChanges
{
    /// <summary>
    /// The agency's saved report <paramref name="id"/>, tracked, if the reader may run it or holds <c>admin.config</c>;
    /// else "Saved report not found." (404), whether it is another agency's, deleted, or simply not shared with them.
    /// </summary>
    public static async Task<SavedReport> FindAsync(IApplicationDbContext db, BuilderReader reader, Guid id, CancellationToken cancellationToken)
    {
        var report = await db.SavedReports.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (report is null || !(reader.Holds(Permissions.AdminConfig)
                                || SavedReportAccess.MayUse(report.OwnerUserId, report.Sharing, report.SharedUnits, reader.UserId, reader.Organization.For(reader.AgencyId, reader.UserId))))
            throw new InvalidOperationException("Saved report not found.");
        return report;
    }

    /// <summary>
    /// Who may share (D25): the owner, who must hold <c>reports.build</c>; anyone else only to unshare, with
    /// <c>admin.config</c>. Returns whether it is the owner.
    /// </summary>
    public static bool RequireShare(Guid ownerUserId, ReportSharing sharing, BuilderReader reader, string what)
    {
        if (ownerUserId == reader.UserId)
        {
            reader.Require(Permissions.ReportsBuild);
            return true;
        }
        if (sharing != ReportSharing.Private || !reader.Holds(Permissions.AdminConfig))
            throw new UnauthorizedAccessException($"Only the {what}'s owner shares it; an administrator may only make it private.");
        return false;
    }

    /// <summary>Who may delete (D25): the owner with <c>reports.build</c>, or a holder of <c>admin.config</c>.</summary>
    public static bool RequireDelete(Guid ownerUserId, BuilderReader reader, string what)
    {
        if (ownerUserId == reader.UserId)
        {
            reader.Require(Permissions.ReportsBuild);
            return true;
        }
        if (!reader.Holds(Permissions.AdminConfig))
            throw new UnauthorizedAccessException($"Only the {what}'s owner or an administrator deletes it.");
        return false;
    }

    public static SavedReportDto ToDto(SavedReport report, BuilderReader reader)
    {
        var mine = report.OwnerUserId == reader.UserId;
        var saved = ReportDefinition.FromSaved(report.Definition);
        var (definition, notIncluded) = AsReadBy(saved, reader);
        return new SavedReportDto(
            report.Id, report.Name, report.Description, definition, report.OwnerUserId, mine,
            Enum.Parse<ReportSharing>(report.Sharing), report.SharedUnits, report.ModifiedAt ?? report.CreatedAt, report.ContentVersion,
            MayChange: mine && reader.Holds(Permissions.ReportsBuild) && notIncluded.Count == 0 && MayUse(saved, reader),
            MayUnshareOrDelete: (mine && reader.Holds(Permissions.ReportsBuild)) || reader.Holds(Permissions.AdminConfig),
            notIncluded);
    }

    /// <summary>
    /// The definition as <paramref name="reader"/> may read it (D23, D25): the values of a filter on a field whose permission
    /// they lack are withheld and named, whoever they are (a sharee, an administrator, or the owner since a role change). An
    /// officer filter's values are name record ids or badges and an investigator filter's user ids: personnel information
    /// behind <c>reports.officer</c>, which a run by such a reader refuses anyway. The field stays, so the reader sees what
    /// the report filters on and why it will not run for them.
    /// </summary>
    /// <remarks>
    /// A filter on a field the catalog no longer has (the catalog is fixed in code, and a report saved before a field
    /// changed is checked again when it runs) keeps no values either: what it held cannot be judged, so it is not shown.
    /// </remarks>
    internal static (ReportDefinition Definition, IReadOnlyList<ReportWithheld> NotIncluded) AsReadBy(ReportDefinition definition, BuilderReader reader)
    {
        var source = ReportFieldCatalog.Find(definition.Source);
        var notIncluded = new List<ReportWithheld>();
        var filters = definition.Filters.Select(filter =>
        {
            if (source?.Field(filter.Field) is not { } field)
            {
                if (filter.Values.Count == 0)
                    return filter;
                notIncluded.Add(new ReportWithheld($"The values of the filter \"{filter.Field}\"", "a field this report can no longer use"));
                return filter with { Values = [] };
            }
            if (field.Needs.FirstOrDefault(p => !reader.Holds(p)) is not { } missing)
                return filter;
            notIncluded.Add(Standard.ReportLabels.Withheld($"The values of the filter \"{field.Label}\"", missing));
            return filter with { Values = [] };
        }).ToList();
        return notIncluded.Count == 0 ? (definition, []) : (definition with { Filters = filters }, notIncluded);
    }

    /// <summary>
    /// Whether the reader holds every permission a save of the definition checks (<see cref="BuilderRuns.PlanAsync"/>: the
    /// source's reads and each dimension's and filter's), so <c>mayChange</c> never offers a save the server refuses
    /// for a permission (a row-level column they lack is left out of a run, not refused).
    /// </summary>
    private static bool MayUse(ReportDefinition definition, BuilderReader reader)
    {
        if (ReportFieldCatalog.Find(definition.Source) is not { } source)
            return false;
        var used = definition.Rows.Append(definition.Columns).Concat(definition.Filters.Select(f => f.Field)).OfType<string>()
            .Where(f => f != SavedReports.PeriodDimension).Select(source.Field);
        return source.Needs.All(reader.Holds) && used.All(field => field is not null && field.Needs.All(reader.Holds));
    }
}

/// <summary>The sharing rules a request checks before its handler: a choice, and units only (and some) for units.</summary>
internal static class SharingRules
{
    public static void Add<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, ReportSharing>> sharing,
        System.Linq.Expressions.Expression<Func<T, IReadOnlyList<Guid>>> units)
    {
        var sharingOf = sharing.Compile();
        validator.RuleFor(sharing).IsInEnum();
        validator.RuleFor(units)
            .Must((c, u) => sharingOf(c) == ReportSharing.Units ? u is { Count: > 0 } : u is null or { Count: 0 })
            .WithMessage("Name the units only when sharing with units, and at least one.")
            .Must(u => u is null || u.Count <= SavedReports.MaxSharedUnits)
            .WithMessage($"Share with at most {SavedReports.MaxSharedUnits} units.");
        validator.RuleForEach(Elements(units)).NotEqual(Guid.Empty)
            .OverridePropertyName(units.Body is System.Linq.Expressions.MemberExpression member ? member.Member.Name : "UnitIds");
    }

    private static System.Linq.Expressions.Expression<Func<T, IEnumerable<Guid>>> Elements<T>(
        System.Linq.Expressions.Expression<Func<T, IReadOnlyList<Guid>>> units) =>
        System.Linq.Expressions.Expression.Lambda<Func<T, IEnumerable<Guid>>>(
            System.Linq.Expressions.Expression.Coalesce(units.Body, System.Linq.Expressions.Expression.Constant(Array.Empty<Guid>(), typeof(IReadOnlyList<Guid>))),
            units.Parameters);

    /// <summary>Units named for sharing are the agency's (else a validation error, as a run's unit filter is).</summary>
    public static async Task EnsureAgencyUnitsAsync(IApplicationDbContext db, Guid agencyId, IReadOnlyList<Guid>? units, CancellationToken cancellationToken)
    {
        if (units is { Count: > 0 })
            await ReportRunContext.UnitsAsync(db, agencyId, units, "UnitIds", cancellationToken);
    }
}

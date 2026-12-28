using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Copies;

/// <summary>
/// Issues a decided release copy (roadmap 1.19, D19 to D21). The elements are built again with the issuer's
/// permissions and the protections read again; the copy is refused if anything is undecided, unreadable to the
/// issuer, changed since it was decided, newly protected, or a juvenile now makes the report unreleasable. The copy
/// is drawn here, before the save, and stored as issued; the output log row, the copy, its file and the request's
/// entry are saved together. With the agency's default separation, nobody who prepared the copy may issue it.
/// </summary>
[RequiresPermission(Permissions.ReleaseIssue)]
[Audited(AuditKind.Print, Subject = AuditSubjects.ReleaseCopy, SubjectKey = nameof(Id))]
public sealed record IssueReleaseCopyCommand(Guid Id, Guid? ExpectedVersion) : IRequest<IssuedReleaseCopyDto>;

/// <summary>An issued copy: its output number, the SHA-256 of the stored file, and what it included and withheld.</summary>
public sealed record IssuedReleaseCopyDto(Guid Id, string OutputNumber, string Sha256, int Included, int Withheld, string Version);

/// <summary>
/// The stored file of an issued copy, exactly as it was issued (D21), audited as an export of the incident. The reader
/// needs each permission the copy's included sections would need to read them in the record (D23). A copy the caller
/// cannot see, or one not issued, is not found (thrown, so the audit row says NotFound and names the copy asked for, as
/// a refusal's does).
/// </summary>
[RequiresPermission(Permissions.ReleaseRead)]
[Audited(AuditKind.Export, Subject = AuditSubjects.ReleaseCopy, SubjectKey = nameof(Id))]
public sealed record GetReleaseCopyFileQuery(Guid Id) : IRequest<ReleaseCopyFileDto>;

public sealed record ReleaseCopyFileDto(
    Guid CopyId, Guid IncidentId, string FileName, [property: AuditRedact(AuditMask.Omit)] byte[] Content, string Sha256) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        [AuditSubject.ById(AuditSubjects.Incident, IncidentId), AuditSubject.ById(AuditSubjects.ReleaseCopy, CopyId)];
}

public sealed class IssueReleaseCopyValidator : AbstractValidator<IssueReleaseCopyCommand>
{
    public IssueReleaseCopyValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        // D19: the issuer issues the decisions they read, not ones a preparer changed since (#278).
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the copy's version as you read it.");
    }
}

public sealed class GetReleaseCopyFileValidator : AbstractValidator<GetReleaseCopyFileQuery>
{
    public GetReleaseCopyFileValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class IssueReleaseCopyHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage,
    IncidentReleaseBuilder builder,
    IReleaseCopyRenderer renderer)
    : IRequestHandler<IssueReleaseCopyCommand, IssuedReleaseCopyDto>
{
    public async Task<IssuedReleaseCopyDto> Handle(IssueReleaseCopyCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        CopyRules.RequireIncidentRead(currentUser);
        var copy = await CopyRules.FindAsync(db, request.Id, cancellationToken);
        copy.EnsureVersion(request.ExpectedVersion);
        await CopyRules.EnsureRequestOpenAsync(db, copy, cancellationToken);

        // D19: a release cannot be recalled, so by default someone other than its preparers issues it.
        var userId = tenant.GetUserId();
        var settings = await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken);
        if (settings.RequiresAnotherIssuer && copy.WasPreparedBy(userId))
            throw new DomainException("release.separation",
                "You prepared this copy. Another user must issue it (the agency's release separation setting).");

        // Issued and saved, but the request's audit row was never written, so its output was not confirmed (#330):
        // issuing again confirms the stored copy with this request's row. Nothing is drawn or stored again.
        if (copy.IsIssued && copy.OutputId is { } issuedOutputId
            && await db.RecordOutputs.FirstOrDefaultAsync(o => o.Id == issuedOutputId, cancellationToken) is { Outcome: RecordOutputs.Prepared } unconfirmed)
        {
            AuditScope.Current?.ConfirmOutput(unconfirmed.Id);
            return new IssuedReleaseCopyDto(copy.Id, unconfirmed.DisplayNumber, copy.ContentSha256 ?? "", copy.IncludedCount ?? 0,
                copy.WithheldCount ?? 0, copy.ContentVersion.ToString());
        }
        if (!copy.IsDraft)
            throw new DomainException("release.copy.not-draft", copy.IsIssued ? "The copy was already issued." : "The copy was discarded.");

        var found = await RequestRules.FindAsync(db, copy.RequestId, cancellationToken);
        if (found.RecordLinks.All(l => l.RecordType != ReleaseCopies.IncidentRecord || l.RecordId != copy.RecordId))
            throw new DomainException("release.not-requested", "The request no longer names this incident. Add it to the request again, or discard the copy.");

        // D20: the elements as they stand now, with the issuer's permissions, and the protections read again.
        var build = await builder.BuildAsync(copy.RecordId, cancellationToken);
        CopyRules.EnsureReleasable(build);
        copy.EnsureIssuable(build.FactsFor(copy.Kind), build.RequiredAgeConfirmations.Select(c => c.Key).ToList(), settings.State);

        // The number first, in its own save (nothing else has changed on the context yet).
        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);
        var marking = string.Join(" ", new[] { ReleaseSettings.PublicCopyLine, settings.CopyMarking }
            .Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()));
        var header = await printer.PublicHeaderAsync(reservation, marking, $"Records request {found.DisplayNumber}", cancellationToken);
        var composed = ReleaseCopyReport.Compose(build, copy, settings.State, settings.RedactionNotice, header, settings.NondisclosureCitation);

        // Drawn before the save: a copy that cannot be drawn is never recorded as issued.
        var content = renderer.Render(composed.Report);
        var now = reservation.AtUtc;
        var file = ReleaseCopyFile.For(copy, content, now);
        var output = log.AddRelease(reservation, ReleaseCopies.IncidentRecord, build.IncidentId, build.RecordNumber,
            composed.Report.Sections.Select(s => s.Code).ToList(), found.DisplayNumber, composed.Included, composed.Withheld);
        copy.MarkIssued(output.Id, file.Sha256, composed.Included, composed.Withheld, composed.WithholdsUnderRuling, userId, now);
        found.RecordCopyIssued(copy.Sequence, reservation.DisplayNumber, RequestRules.Today(timeZones, agencyId, now), userId, now);
        db.ReleaseCopyFiles.Add(file);
        await db.SaveChangesAsync(cancellationToken);

        return new IssuedReleaseCopyDto(copy.Id, reservation.DisplayNumber, file.Sha256, composed.Included, composed.Withheld,
            copy.ContentVersion.ToString());
    }
}

public sealed class GetReleaseCopyFileHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<GetReleaseCopyFileQuery, ReleaseCopyFileDto>
{
    public async Task<ReleaseCopyFileDto> Handle(GetReleaseCopyFileQuery request, CancellationToken cancellationToken)
    {
        RequestRules.RequireAgency(tenant);
        CopyRules.RequireIncidentRead(currentUser);
        var copy = await CopyRules.Visible(db).AsNoTracking()
            .Where(c => c.Id == request.Id && c.Status == ReleaseCopies.Issued)
            .Select(c => new { c.Id, c.RequestId, c.Sequence, c.OutputId, c.RecordId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException(CopyRules.NotFound);
        // The file is what left the agency, and stays as it left. Since an arrest on it was sealed it is the custodian's alone to open.
        if (await CopyRules.IsClosedBySealAsync(db, copy.Id, cancellationToken))
            throw new InvalidOperationException(CopyRules.NotFound);
        var included = await db.ReleaseCopies.AsNoTracking().Where(c => c.Id == copy.Id)
            .SelectMany(c => c.Decisions).Where(d => d.Decision == ReleaseCopies.Included).Select(d => d.ElementKey)
            .ToListAsync(cancellationToken);
        if (CopyRules.SectionPermissions(included).FirstOrDefault(p => !currentUser.HasPermission(p)) is { } missing)
            throw new UnauthorizedAccessException($"This copy includes parts of the record that need the {missing} permission to read.");
        // Handed over only once its issue is confirmed by the issuing request's audit row (#330).
        var outcome = await db.RecordOutputs.AsNoTracking().Where(o => o.Id == copy.OutputId).Select(o => o.Outcome).FirstOrDefaultAsync(cancellationToken);
        if (outcome != RecordOutputs.Completed)
            throw new DomainException("release.unconfirmed",
                "This copy's issue was not confirmed in the audit trail. Issue it again to confirm it before handing it over.");
        var number = await db.ReleaseRequests.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(r => r.Id == copy.RequestId).Select(r => new { r.Year, r.Number }).FirstOrDefaultAsync(cancellationToken);
        var file = await db.ReleaseCopyFiles.AsNoTracking().FirstOrDefaultAsync(f => f.CopyId == copy.Id, cancellationToken);
        if (number is null || file is null)
            throw new InvalidOperationException(CopyRules.NotFound);
        return new ReleaseCopyFileDto(copy.Id, copy.RecordId,
            $"{ReleaseRequests.FormatNumber(number.Year, number.Number)}-{copy.Sequence}.pdf", file.Content, file.Sha256);
    }
}

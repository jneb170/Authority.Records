using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Nibrs;

using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Nibrs.Arrestees;

/// <summary>
/// An arrest's NIBRS report (roadmap 1.2): its arrestee fields and suggestions, its apprehension,
/// how it is reported (an arrestee on linked incidents with DE 40 and DE 44, a Group B Arrest
/// Report, waiting for its incident, or not reported), and the findings.
/// </summary>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetArrestNibrsQuery(Guid ArrestId) : IRequest<NibrsArrestReportDto>;

public sealed class GetArrestNibrsValidator : AbstractValidator<GetArrestNibrsQuery>
{
    public GetArrestNibrsValidator() => RuleFor(x => x.ArrestId).NotEmpty();
}

public sealed class GetArrestNibrsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext reader)
    : IRequestHandler<GetArrestNibrsQuery, NibrsArrestReportDto>
{
    public async Task<NibrsArrestReportDto> Handle(GetArrestNibrsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var arrest = await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access)
                         .FirstOrDefaultAsync(a => a.Id == request.ArrestId && a.JurisdictionId == jurisdictionId, cancellationToken)
                     ?? throw new InvalidOperationException("Arrest not found.");
        var settings = await AgencyNibrsSettings.GetAsync(db, arrest.AgencyId, cancellationToken);
        var suggestions = NibrsArrestReports.ForReader(await NibrsArresteeSources.ForArrestAsync(db, arrest, settings, cancellationToken), db.Access);
        return await NibrsArrestReports.BuildAsync(db, jurisdictionId, NibrsArrestSourceKind.Arrest, arrest.Id, arrest.NibrsArrestee, suggestions,
            settings, reader, cancellationToken);
    }
}

/// <summary>As <see cref="GetArrestNibrsQuery"/>, for a citation.</summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record GetCitationNibrsQuery(Guid CitationId) : IRequest<NibrsArrestReportDto>;

public sealed class GetCitationNibrsValidator : AbstractValidator<GetCitationNibrsQuery>
{
    public GetCitationNibrsValidator() => RuleFor(x => x.CitationId).NotEmpty();
}

public sealed class GetCitationNibrsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext reader)
    : IRequestHandler<GetCitationNibrsQuery, NibrsArrestReportDto>
{
    public async Task<NibrsArrestReportDto> Handle(GetCitationNibrsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var citation = await db.Citations.AsNoTracking().WhereVisibleTo(db.Access)
                           .FirstOrDefaultAsync(c => c.Id == request.CitationId && c.JurisdictionId == jurisdictionId, cancellationToken)
                       ?? throw new InvalidOperationException("Citation not found.");
        var settings = await AgencyNibrsSettings.GetAsync(db, citation.AgencyId, cancellationToken);
        var suggestions = NibrsArrestReports.ForReader(await NibrsArresteeSources.ForCitationAsync(db, citation, settings, cancellationToken), db.Access);
        return await NibrsArrestReports.BuildAsync(db, jurisdictionId, NibrsArrestSourceKind.Citation, citation.Id, citation.NibrsArrestee, suggestions,
            settings, reader, cancellationToken);
    }
}

/// <summary>Builds <see cref="NibrsArrestReportDto"/> for an arrest or a citation.</summary>
internal static class NibrsArrestReports
{
    /// <summary>
    /// The suggestions this reader may see: the person's descriptors (DE 47 to 50) come partly or wholly
    /// from the name record, so a reader who cannot read names (roadmap 1.3) is shown none of them.
    /// </summary>
    public static NibrsArresteeSource ForReader(NibrsArresteeSource suggestions, RecordAccess access) =>
        access.CanReadNames ? suggestions : suggestions with { Age = null, Sex = null, Race = null, Ethnicity = null };

    public static async Task<NibrsArrestReportDto> BuildAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        NibrsArrestSourceKind kind,
        Guid recordId,
        NibrsArresteeDetails details,
        NibrsArresteeSource suggestions,
        AgencyNibrsSettings settings,
        ICurrentUserContext reader,
        CancellationToken cancellationToken)
    {
        var set = await NibrsArresteeLoader.ForRecordAsync(db, jurisdictionId, kind, recordId, settings, cancellationToken);
        var classified = set.Containing(kind, recordId)
                         ?? throw new InvalidOperationException(kind == NibrsArrestSourceKind.Arrest ? "Arrest not found." : "Citation not found.");
        var apprehension = classified.Apprehension;
        var report = classified.Report;

        // DE 40 is numbered across each incident's arrestees, so read it from the incident's own set.
        var sequences = new Dictionary<Guid, string>();
        var effective = report.OnceReported ?? report;
        if (effective.Kind == NibrsArrestReportKind.Arrestee)
        {
            foreach (var incidentId in effective.MultipleIndicators.Keys)
            {
                var incidentSet = await NibrsArresteeLoader.ForIncidentAsync(db, incidentId, jurisdictionId, settings, cancellationToken);
                if (incidentSet.ArresteesOn(incidentId).FirstOrDefault(a => a.Apprehension.Records.Any(r => r.Id == recordId)) is { } arrestee)
                    sequences[incidentId] = arrestee.SequenceLabel;
            }
        }

        var findings = NibrsArrestCheck.Run(apprehension, report, new NibrsArrestCheckContext(settings.Ori, settings.Today(DateTime.UtcNow)));

        // Another record of the apprehension is one the reader may not open. Its primary record may be
        // that one, so DE 41, DE 42 and the findings (which describe the primary) are not shown.
        var canOpen = NibrsArresteeViews.CanOpen(apprehension, reader);
        if (!canOpen && findings.Count > 0)
            findings = [NibrsArresteeViews.Neutral(findings, "This apprehension", findings[0].Segment)];

        return new NibrsArrestReportDto(
            kind,
            recordId,
            details,
            suggestions,
            report.Kind,
            report.OnceReported?.Kind,
            report.Reason ?? report.OnceReported?.Reason,
            canOpen ? apprehension.TransactionNumber.Value : null,
            canOpen ? apprehension.Primary.ArrestDate : null,
            canOpen ? apprehension.Primary.Kind == kind && apprehension.Primary.Id == recordId : null,
            NibrsArresteeViews.Records(apprehension, reader),
            NibrsArresteeViews.Incidents(set, classified, kind, recordId, reader, sequences),
            findings,
            canOpen ? await GroupBStatusAsync(db, jurisdictionId, classified, settings, reader, cancellationToken) : null);
    }

    /// <summary>
    /// The apprehension's Group B report status (roadmap 1.2, section 5), recomputed live: the report kept under its
    /// primary record when it is a Group B report now, or a Group B report the state accepted under any of its
    /// records, which is to be deleted once the apprehension is reported otherwise. Null when there is neither, as for
    /// an arrestee reported on its incidents. Shown only to a reader who may open every record of the apprehension,
    /// since the report is kept under its primary record.
    /// </summary>
    private static async Task<NibrsReportStatusDto?> GroupBStatusAsync(
        IApplicationDbContext db, Guid jurisdictionId, NibrsClassifiedApprehension classified, AgencyNibrsSettings settings,
        ICurrentUserContext reader, CancellationToken cancellationToken)
    {
        var primary = classified.Apprehension.Primary;
        var ids = classified.Apprehension.Records.Select(r => r.Id).ToList();
        var rows = await db.NibrsReportStates.AsNoTracking()
            .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == settings.AgencyId && s.ReportType == NibrsReportType.GroupBArrest
                        && s.SourceKind != NibrsReportSourceKind.Incident && ids.Contains(s.SourceId))
            .ToListAsync(cancellationToken);
        var primaryKind = NibrsReportSources.FromArrestKind(primary.Kind);
        var row = rows.FirstOrDefault(s => s.SourceKind == primaryKind && s.SourceId == primary.Id)
                  ?? rows.Where(s => s.Status != NibrsReportStatus.Deleted).OrderByDescending(s => s.AcceptedAtUtc).FirstOrDefault();
        if (row is null && classified.Report.Kind != NibrsArrestReportKind.GroupB)
            return null;

        var sourceKind = row?.SourceKind ?? primaryKind;
        var sourceId = row?.SourceId ?? primary.Id;
        var current = NibrsReportSources.AssessGroupB(classified, NibrsReportSources.ToArrestKind(sourceKind), sourceId, settings);
        // The reader may open every record of the apprehension (the caller checks), so the report's data is theirs to
        // see; the fingerprint is for whoever records acceptance, and a reason saying a linked incident reports the
        // arrest is for a reader who may read incidents.
        // For whoever records acceptance: nibrs.report at a scope that covers the source (roadmap 1.3, PR 5).
        var holdsReport = await RecordScopeCheck.HoldsForAsync(db, reader, Permissions.NibrsReport,
            RecordTarget.NibrsSource(sourceKind, sourceId), cancellationToken);
        var status = NibrsReportStatusDto.From(sourceKind, sourceId, NibrsReportType.GroupBArrest, current, row,
            new NibrsReportDisclosure(Fingerprint: holdsReport, ReasonDetail: reader.HasPermission(Permissions.IncidentRead), Arrestees: true));
        // The last submission that carried it (roadmap 1.15), to the same reader, reduced as the submission's items are.
        return holdsReport
            ? status with
            {
                LastSubmission = await NibrsLastSubmissions.ForAsync(db, jurisdictionId, sourceKind, sourceId, NibrsReportType.GroupBArrest,
                    cancellationToken),
            }
            : status;
    }
}

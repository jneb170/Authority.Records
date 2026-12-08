using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Nibrs.Arrestees;

/// <summary>
/// Changes an arrest's NIBRS arrestee fields (DE 43, DE 45 to DE 52, roadmap 1.2) under the arrest's
/// edit rules. Blank fields take the arrest's suggestions (<see cref="NibrsArresteeSources"/>), which
/// hold nothing from the name index for a writer without name.read;
/// required fields may still be left blank, and the NIBRS check lists them.
/// </summary>
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record UpdateArrestNibrsCommand(Guid ArrestId, NibrsArresteeDetails Details) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

public sealed class UpdateArrestNibrsValidator : AbstractValidator<UpdateArrestNibrsCommand>
{
    public UpdateArrestNibrsValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.Details).NotNull().SetValidator(new NibrsArresteeDetailsValidator(allowTypeOfArrest: true));
    }
}

public sealed class UpdateArrestNibrsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<UpdateArrestNibrsCommand>
{
    public async Task Handle(UpdateArrestNibrsCommand request, CancellationToken cancellationToken)
    {
        var arrest = await db.Arrests.FirstOrDefaultAsync(a => a.Id == request.ArrestId && a.JurisdictionId == tenant.GetJurisdictionId(), cancellationToken)
                     ?? throw new InvalidOperationException("Arrest not found.");
        arrest.EnsureCanChangeNibrs(context);

        var settings = await AgencyNibrsSettings.GetAsync(db, arrest.AgencyId, cancellationToken);
        // Without name.read the suggestions hold nothing from the name index (NibrsArresteeSources), so blanks take
        // only the arrest's own record of the person.
        var source = await NibrsArresteeSources.ForArrestAsync(db, arrest, settings, cancellationToken);
        arrest.UpdateNibrsArrestee(NibrsArresteeSources.Fill(request.Details, source), context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>As <see cref="UpdateArrestNibrsCommand"/>, for a citation (DE 45 to DE 52; DE 43 is always S).</summary>
[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record UpdateCitationNibrsCommand(Guid CitationId, NibrsArresteeDetails Details) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Citation(CitationId)];
}

public sealed class UpdateCitationNibrsValidator : AbstractValidator<UpdateCitationNibrsCommand>
{
    public UpdateCitationNibrsValidator()
    {
        RuleFor(x => x.CitationId).NotEmpty();
        RuleFor(x => x.Details).NotNull().SetValidator(new NibrsArresteeDetailsValidator(allowTypeOfArrest: false));
    }
}

public sealed class UpdateCitationNibrsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<UpdateCitationNibrsCommand>
{
    public async Task Handle(UpdateCitationNibrsCommand request, CancellationToken cancellationToken)
    {
        var citation = await db.Citations.FirstOrDefaultAsync(c => c.Id == request.CitationId && c.JurisdictionId == tenant.GetJurisdictionId(), cancellationToken)
                       ?? throw new InvalidOperationException("Citation not found.");
        citation.EnsureCanChangeNibrs(context);

        var settings = await AgencyNibrsSettings.GetAsync(db, citation.AgencyId, cancellationToken);
        var source = await NibrsArresteeSources.ForCitationAsync(db, citation, settings, cancellationToken);
        citation.UpdateNibrsArrestee(NibrsArresteeSources.Fill(request.Details, source), context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>The refusals the arrestee commands share.</summary>
public static class NibrsArresteeErrors
{
    /// <summary>
    /// The incident named is not linked to the arrest or citation, or is one the caller may not read: the same
    /// answer, so nothing is said about an incident out of reach. A 404 over HTTP, as a child the route names is.
    /// </summary>
    public const string LinkNotFoundCode = "nibrs.link.not-found";

    internal static DomainException NotLinked(string record) =>
        new(LinkNotFoundCode, $"The {record} is not linked to that incident.");

    /// <summary>Why the "report as arrestee" flag of a voided or archived incident's link stays as it is.</summary>
    internal const string FlagRefused = "whether an arrest or citation is reported as its arrestee can no longer change";
}

/// <summary>
/// Sets whether an arrest is reported as a linked incident's arrestee, which clears the incident
/// (roadmap 1.2). Part of the arrest's NIBRS data, so the arrest's edit rules apply; the incident's
/// lock is not needed, as linking an arrest does not need it either. Refused for a voided or archived
/// incident (<see cref="IncidentLinkRules"/>), whose links do not change either.
/// </summary>
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record SetArrestLinkReportingCommand(Guid ArrestId, Guid IncidentId, bool ReportAsArrestee) : IRequest, ITargetsRecords
{
    /// <summary>The arrest, which its permission's scope must cover, and the incident, which the user must be able to read (roadmap 1.3).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId), RecordTarget.LinkedIncident(IncidentId)];
}

public sealed class SetArrestLinkReportingValidator : AbstractValidator<SetArrestLinkReportingCommand>
{
    public SetArrestLinkReportingValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.IncidentId).NotEmpty();
    }
}

public sealed class SetArrestLinkReportingHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<SetArrestLinkReportingCommand>
{
    public async Task Handle(SetArrestLinkReportingCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var arrest = await db.Arrests.FirstOrDefaultAsync(a => a.Id == request.ArrestId && a.JurisdictionId == jurisdictionId, cancellationToken)
                     ?? throw new InvalidOperationException("Arrest not found.");
        arrest.EnsureCanChangeNibrs(context);

        // The link is reached through this agency's arrest, and its incident must be this agency's too.
        var link = await db.IncidentArrestLinks.FirstOrDefaultAsync(
                       l => l.ArrestId == arrest.Id && l.IncidentId == request.IncidentId && l.JurisdictionId == jurisdictionId, cancellationToken)
                   ?? throw NibrsArresteeErrors.NotLinked("arrest");
        if (!await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).AnyAsync(i => i.Id == link.IncidentId, cancellationToken))
            throw NibrsArresteeErrors.NotLinked("arrest");
        // The flag decides the incident's arrestees, so a voided or archived incident's report is not changed by it, as
        // its links and its own NIBRS segments are not.
        await IncidentLinkRules.EnsureLinksMayChangeAsync(db, [link.IncidentId], cancellationToken, NibrsArresteeErrors.FlagRefused);

        link.SetReportAsArrestee(request.ReportAsArrestee, context.UserId);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>As <see cref="SetArrestLinkReportingCommand"/>, for a citation.</summary>
[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record SetCitationLinkReportingCommand(Guid CitationId, Guid IncidentId, bool ReportAsArrestee) : IRequest, ITargetsRecords
{
    /// <summary>The citation, which its permission's scope must cover, and the incident, which the user must be able to read (roadmap 1.3).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Citation(CitationId), RecordTarget.LinkedIncident(IncidentId)];
}

public sealed class SetCitationLinkReportingValidator : AbstractValidator<SetCitationLinkReportingCommand>
{
    public SetCitationLinkReportingValidator()
    {
        RuleFor(x => x.CitationId).NotEmpty();
        RuleFor(x => x.IncidentId).NotEmpty();
    }
}

public sealed class SetCitationLinkReportingHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<SetCitationLinkReportingCommand>
{
    public async Task Handle(SetCitationLinkReportingCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var citation = await db.Citations.FirstOrDefaultAsync(c => c.Id == request.CitationId && c.JurisdictionId == jurisdictionId, cancellationToken)
                       ?? throw new InvalidOperationException("Citation not found.");
        citation.EnsureCanChangeNibrs(context);

        var link = await db.IncidentCitationLinks.FirstOrDefaultAsync(
                       l => l.CitationId == citation.Id && l.IncidentId == request.IncidentId && l.JurisdictionId == jurisdictionId, cancellationToken)
                   ?? throw NibrsArresteeErrors.NotLinked("citation");
        if (!await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).AnyAsync(i => i.Id == link.IncidentId, cancellationToken))
            throw NibrsArresteeErrors.NotLinked("citation");
        await IncidentLinkRules.EnsureLinksMayChangeAsync(db, [link.IncidentId], cancellationToken, NibrsArresteeErrors.FlagRefused);

        link.SetReportAsArrestee(request.ReportAsArrestee, context.UserId);
        await db.SaveChangesAsync(cancellationToken);
    }
}

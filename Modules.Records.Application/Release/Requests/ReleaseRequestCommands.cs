using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Requests;

/// <summary>
/// Logs a public information request (roadmap 1.19, <c>Documents/specs/1.19-records-release.md</c>). The dates are
/// worked out from the agency's state and calendar (<see cref="ReleaseSettings"/>) and stored. The requester's details
/// and what they asked for are personal information, so the audit trail omits them.
/// </summary>
/// <param name="ReceivedAtUtc">When it arrived; now when left out. Its date in the agency's zone is the day the clock counts from.</param>
/// <param name="PostmarkedOn">A mailed request whose receipt date cannot be established: its postmark (Texas: 552.301(a-1)).</param>
/// <param name="IncidentIds">Incidents the request names; each must be one the clerk can read.</param>
/// <param name="DueOn">A due date the clerk sets by hand, never later than the law's date.</param>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change)]
public sealed record LogReleaseRequestCommand(
    [property: AuditRedact(AuditMask.Omit)] string RequesterName,
    [property: AuditRedact(AuditMask.Omit)] string? RequesterOrganization,
    [property: AuditRedact(AuditMask.Omit)] string? RequesterContact,
    string RequesterKind,
    string ReceivedVia,
    [property: AuditRedact(AuditMask.Omit)] string Description,
    DateTime? ReceivedAtUtc = null,
    DateOnly? PostmarkedOn = null,
    IReadOnlyList<Guid>? IncidentIds = null,
    DateOnly? DueOn = null) : IRequest<LoggedReleaseRequest>, IRateLimitedCommand, IAuditSubjectSource
{
    /// <summary>The request is new, so a refused one names the incidents it named (roadmap 1.4, #500), never the requester.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.Incident, IncidentIds);
}

public sealed record LoggedReleaseRequest(Guid Id, string Number, DateOnly? DueOn);

/// <summary>Corrects a request's details; a corrected received date recomputes its dates (decision D6).</summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(Id))]
public sealed record UpdateReleaseRequestCommand(
    Guid Id,
    Guid? ExpectedVersion,
    [property: AuditRedact(AuditMask.Omit)] string RequesterName,
    [property: AuditRedact(AuditMask.Omit)] string? RequesterOrganization,
    [property: AuditRedact(AuditMask.Omit)] string? RequesterContact,
    string RequesterKind,
    string ReceivedVia,
    [property: AuditRedact(AuditMask.Omit)] string Description,
    DateTime ReceivedAtUtc,
    DateOnly? PostmarkedOn = null,
    IReadOnlyList<Guid>? IncidentIds = null,
    DateOnly? DueOn = null) : IRequest;

/// <summary>
/// Records a dated step on a request: a clarification sent or answered, a ruling requested, or one of the steps a
/// clerk records by hand (<see cref="ReleaseRequests.ClerkEntryKinds"/>). <paramref name="RestartClock"/> applies to a
/// clarification answer only and needs a note. <paramref name="Method"/> and <paramref name="ConsequenceStated"/> are
/// for a clarification sent: they decide whether the request can be withdrawn for want of an answer (Texas: 552.222(e)
/// to (g)).
/// </summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(Id))]
public sealed record RecordReleaseRequestStepCommand(
    Guid Id,
    Guid? ExpectedVersion,
    string Kind,
    DateOnly? OnDate,
    [property: AuditRedact(AuditMask.Omit)] string? Note,
    bool RestartClock = false,
    string? Method = null,
    bool ConsequenceStated = false) : IRequest, IRateLimitedCommand;

/// <summary>Closes a request with its disposition and a summary of what was released.</summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(Id))]
public sealed record CloseReleaseRequestCommand(
    Guid Id, Guid? ExpectedVersion, string Disposition, [property: AuditRedact(AuditMask.Omit)] string Summary) : IRequest;

/// <summary>Reopens a request closed in error.</summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(Id))]
public sealed record ReopenReleaseRequestCommand(Guid Id, Guid? ExpectedVersion, [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest;

/// <summary>Assigns a request to one of the agency's users, or clears the assignment.</summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(Id))]
public sealed record AssignReleaseRequestCommand(Guid Id, Guid? ExpectedVersion, Guid? UserId) : IRequest;

internal static class RequestRules
{
    public const string NotFound = "Request record not found.";

    public static Guid RequireAgency(ITenantProvider tenant)
    {
        var agencyId = tenant.GetAgencyId();
        return agencyId == Guid.Empty ? throw new UnauthorizedAccessException("Records requests need an agency.") : agencyId;
    }

    /// <summary>Today on the agency's calendar.</summary>
    public static DateOnly Today(IAgencyTimeZoneProvider zones, Guid agencyId, DateTime nowUtc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zones.GetTimeZone(agencyId)));

    /// <summary>The agency calendar date of an instant.</summary>
    public static DateOnly LocalDate(IAgencyTimeZoneProvider zones, Guid agencyId, DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zones.GetTimeZone(agencyId)));

    /// <summary>A request of the caller's agency the caller can read, tracked for a change; otherwise not found.</summary>
    public static async Task<ReleaseRequest> FindAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken)
        => await db.ReleaseRequests.WhereVisibleTo(db.Access).FirstOrDefaultAsync(r => r.Id == id, cancellationToken)
           ?? throw new InvalidOperationException(NotFound);

    /// <summary>
    /// The incidents a request names, each one the caller can read (a write that links a record needs its read
    /// permission, rule book): any other is not found, so the request cannot reveal that an incident exists.
    /// </summary>
    public static async Task<IReadOnlyList<(string, Guid)>> IncidentLinksAsync(
        IApplicationDbContext db, IReadOnlyList<Guid>? incidentIds, CancellationToken cancellationToken)
    {
        var ids = (incidentIds ?? []).Distinct().ToList();
        if (ids.Count == 0)
            return [];
        var found = await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(i => ids.Contains(i.Id))
            .Select(i => i.Id)
            .ToListAsync(cancellationToken);
        if (found.Count != ids.Count)
            throw new InvalidOperationException("Incident record not found.");
        return ids.Select(id => (ReleaseCopies.IncidentRecord, id)).ToList();
    }

    public static ReleaseRequester Requester(string name, string? organization, string? contact, string kind) =>
        new(name, organization, contact, kind);
}

internal static class RequestValidation
{
    public static void Requester<T>(AbstractValidator<T> v, Func<T, string> name, Func<T, string?> organization,
        Func<T, string?> contact, Func<T, string> kind, Func<T, string> via, Func<T, string> description)
    {
        v.RuleFor(x => name(x)).NotEmpty().MaximumLength(ReleaseRequests.RequesterNameMaxLength).WithName("RequesterName");
        v.RuleFor(x => organization(x)).MaximumLength(ReleaseRequests.RequesterOrganizationMaxLength).WithName("RequesterOrganization");
        v.RuleFor(x => contact(x)).MaximumLength(ReleaseRequests.RequesterContactMaxLength).WithName("RequesterContact");
        v.RuleFor(x => kind(x)).Must(k => ReleaseRequests.RequesterKinds.Contains(k))
            .WithName("RequesterKind").WithMessage($"Use one of: {string.Join(", ", ReleaseRequests.RequesterKinds)}.");
        v.RuleFor(x => via(x)).Must(k => ReleaseRequests.ReceivedVia.Contains(k))
            .WithName("ReceivedVia").WithMessage($"Use one of: {string.Join(", ", ReleaseRequests.ReceivedVia)}.");
        v.RuleFor(x => description(x)).NotEmpty().MaximumLength(ReleaseRequests.DescriptionMaxLength).WithName("Description");
    }
}

public sealed class LogReleaseRequestValidator : AbstractValidator<LogReleaseRequestCommand>
{
    public LogReleaseRequestValidator()
    {
        RequestValidation.Requester(this, x => x.RequesterName, x => x.RequesterOrganization, x => x.RequesterContact,
            x => x.RequesterKind, x => x.ReceivedVia, x => x.Description);
        RuleFor(x => x.PostmarkedOn).Null().When(x => x.ReceivedVia != ReleaseRequests.Mail)
            .WithMessage("Only a mailed request has a postmark.");
        RuleFor(x => x.IncidentIds).Must(ids => ids is null || ids.Count <= ReleaseRequests.MaxRecordLinks)
            .WithMessage($"A request names at most {ReleaseRequests.MaxRecordLinks} incidents.");
    }
}

public sealed class UpdateReleaseRequestValidator : AbstractValidator<UpdateReleaseRequestCommand>
{
    public UpdateReleaseRequestValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RequestValidation.Requester(this, x => x.RequesterName, x => x.RequesterOrganization, x => x.RequesterContact,
            x => x.RequesterKind, x => x.ReceivedVia, x => x.Description);
        RuleFor(x => x.PostmarkedOn).Null().When(x => x.ReceivedVia != ReleaseRequests.Mail)
            .WithMessage("Only a mailed request has a postmark.");
        RuleFor(x => x.IncidentIds).Must(ids => ids is null || ids.Count <= ReleaseRequests.MaxRecordLinks)
            .WithMessage($"A request names at most {ReleaseRequests.MaxRecordLinks} incidents.");
    }
}

public sealed class RecordReleaseRequestStepValidator : AbstractValidator<RecordReleaseRequestStepCommand>
{
    private static readonly string[] Kinds =
        [ReleaseRequests.ClarificationSent, ReleaseRequests.ClarificationAnswered, ReleaseRequests.RulingRequestedEntry, .. ReleaseRequests.ClerkEntryKinds];

    public RecordReleaseRequestStepValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Kind).Must(k => Kinds.Contains(k)).WithMessage($"Use one of: {string.Join(", ", Kinds)}.");
        RuleFor(x => x.OnDate).NotNull()
            .When(x => x.Kind is ReleaseRequests.ClarificationSent or ReleaseRequests.ClarificationAnswered or ReleaseRequests.RulingRequestedEntry)
            .WithMessage("Give the date.");
        RuleFor(x => x.Note).MaximumLength(ReleaseRequests.EntryNoteMaxLength);
        RuleFor(x => x.RestartClock).Equal(false).When(x => x.Kind != ReleaseRequests.ClarificationAnswered)
            .WithMessage("Only a clarification answer can restart the deadlines.");
        RuleFor(x => x.Method).Must(m => m is not null && ReleaseRequests.ClarificationMethods.Contains(m))
            .When(x => x.Kind == ReleaseRequests.ClarificationSent)
            .WithMessage($"Say how the clarification request was sent: {string.Join(", ", ReleaseRequests.ClarificationMethods)}.");
    }
}

public sealed class CloseReleaseRequestValidator : AbstractValidator<CloseReleaseRequestCommand>
{
    public CloseReleaseRequestValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Disposition).Must(d => ReleaseRequests.Dispositions.Contains(d))
            .WithMessage($"Use one of: {string.Join(", ", ReleaseRequests.Dispositions)}.");
        RuleFor(x => x.Summary).NotEmpty().MaximumLength(ReleaseRequests.SummaryMaxLength);
    }
}

public sealed class ReopenReleaseRequestValidator : AbstractValidator<ReopenReleaseRequestCommand>
{
    public ReopenReleaseRequestValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(ReleaseRequests.ReasonMaxLength);
    }
}

public sealed class AssignReleaseRequestValidator : AbstractValidator<AssignReleaseRequestCommand>
{
    public AssignReleaseRequestValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class LogReleaseRequestHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<LogReleaseRequestCommand, LoggedReleaseRequest>
{
    public async Task<LoggedReleaseRequest> Handle(LogReleaseRequestCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var settings = await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken);
        var links = await RequestRules.IncidentLinksAsync(db, request.IncidentIds, cancellationToken);

        var now = DateTime.UtcNow;
        var receivedAt = request.ReceivedAtUtc is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : now;
        // D4: the clock counts from the instant's own date in the agency's zone, never a later one.
        var receivedOn = RequestRules.LocalDate(zones, agencyId, receivedAt);

        // Numbered like outputs (1.7): reserved in its own save, before anything else is tracked.
        var (year, number) = await AgencyNumbers.ReserveAsync(db, tenant, zones, ReleaseRequests.SequenceKey, now, cancellationToken);
        var logged = ReleaseRequest.Log(
            tenant.GetJurisdictionId(), agencyId, year, number,
            RequestRules.Requester(request.RequesterName, request.RequesterOrganization, request.RequesterContact, request.RequesterKind),
            new ReleaseReceipt(receivedAt, receivedOn, request.ReceivedVia, request.PostmarkedOn),
            request.Description, links, request.DueOn, settings.Policy, RequestRules.Today(zones, agencyId, now),
            tenant.GetUserId(), now);
        db.ReleaseRequests.Add(logged);
        await db.SaveChangesAsync(cancellationToken);
        return new LoggedReleaseRequest(logged.Id, logged.DisplayNumber, logged.DueOn);
    }
}

public sealed class UpdateReleaseRequestHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<UpdateReleaseRequestCommand>
{
    public async Task Handle(UpdateReleaseRequestCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var found = await RequestRules.FindAsync(db, request.Id, cancellationToken);
        found.EnsureVersion(request.ExpectedVersion);
        var settings = await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken);
        var links = await RequestRules.IncidentLinksAsync(db, request.IncidentIds, cancellationToken);

        // A clerk sees only the linked incidents they can read (the view withholds the rest), so the list they send
        // back cannot speak for the others: those links are kept as they are.
        var linked = found.RecordLinks.Where(l => l.RecordType == ReleaseCopies.IncidentRecord).Select(l => l.RecordId).ToList();
        var visible = linked.Count == 0 ? [] : await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(i => linked.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken);
        links = [.. links, .. linked.Except(visible).Select(id => (ReleaseCopies.IncidentRecord, id))];
        var now = DateTime.UtcNow;

        found.Correct(
            RequestRules.Requester(request.RequesterName, request.RequesterOrganization, request.RequesterContact, request.RequesterKind),
            new ReleaseReceipt(DateTime.SpecifyKind(request.ReceivedAtUtc, DateTimeKind.Utc),
                RequestRules.LocalDate(zones, agencyId, request.ReceivedAtUtc), request.ReceivedVia, request.PostmarkedOn),
            request.Description, links, request.DueOn, settings.Policy, RequestRules.Today(zones, agencyId, now), tenant.GetUserId(), now);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class RecordReleaseRequestStepHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<RecordReleaseRequestStepCommand>
{
    public async Task Handle(RecordReleaseRequestStepCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var found = await RequestRules.FindAsync(db, request.Id, cancellationToken);
        found.EnsureVersion(request.ExpectedVersion);
        var policy = (await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken)).Policy;
        var now = DateTime.UtcNow;
        var today = RequestRules.Today(zones, agencyId, now);
        var user = tenant.GetUserId();

        switch (request.Kind)
        {
            case ReleaseRequests.ClarificationSent:
                found.RecordClarificationSent(request.OnDate!.Value, request.Method!, request.ConsequenceStated, request.Note, policy, today, user, now);
                break;
            case ReleaseRequests.ClarificationAnswered:
                found.RecordClarificationAnswered(request.OnDate!.Value, request.RestartClock, request.Note, policy, today, user, now);
                break;
            case ReleaseRequests.RulingRequestedEntry:
                found.RecordRulingRequested(request.OnDate!.Value, request.Note, policy, today, user, now);
                break;
            default:
                found.RecordStep(request.Kind, request.OnDate, request.Note, today, user, now);
                break;
        }
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class CloseReleaseRequestHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<CloseReleaseRequestCommand>
{
    public async Task Handle(CloseReleaseRequestCommand request, CancellationToken cancellationToken)
    {
        RequestRules.RequireAgency(tenant);
        var found = await RequestRules.FindAsync(db, request.Id, cancellationToken);
        found.EnsureVersion(request.ExpectedVersion);
        // D8: what this request's issued copies withhold (whatever incidents the caller can see) and the state's law.
        var issued = await db.ReleaseCopies.AsNoTracking().ReadToDecide(db.Access)
            .Where(c => c.RequestId == found.Id && c.Status == ReleaseCopies.Issued)
            .Select(c => new { c.WithholdsUnderRuling, c.WithheldCount })
            .ToListAsync(cancellationToken);
        var state = (await AgencyStateSettings.GetAsync(db, tenant.GetAgencyId(), cancellationToken)).State;
        found.Close(request.Disposition, request.Summary, tenant.GetUserId(), DateTime.UtcNow, new ReleaseClosingFacts(
            issued.Any(c => c.WithholdsUnderRuling), issued.Any(c => c.WithheldCount > 0), state.HasPublicInformationAct));
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ReopenReleaseRequestHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<ReopenReleaseRequestCommand>
{
    public async Task Handle(ReopenReleaseRequestCommand request, CancellationToken cancellationToken)
    {
        RequestRules.RequireAgency(tenant);
        var found = await RequestRules.FindAsync(db, request.Id, cancellationToken);
        found.EnsureVersion(request.ExpectedVersion);
        found.Reopen(request.Reason, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class AssignReleaseRequestHandler(IApplicationDbContext db, ITenantProvider tenant, IUserDirectory users)
    : IRequestHandler<AssignReleaseRequestCommand>
{
    public async Task Handle(AssignReleaseRequestCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var found = await RequestRules.FindAsync(db, request.Id, cancellationToken);
        found.EnsureVersion(request.ExpectedVersion);
        if (request.UserId is { } userId && !await users.BelongsToAgencyAsync(userId, agencyId, cancellationToken))
            throw new InvalidOperationException("User record not found.");
        found.Assign(request.UserId, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

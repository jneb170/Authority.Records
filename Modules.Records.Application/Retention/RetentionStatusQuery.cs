using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Application.Retention;

/// <summary>
/// Where an incident, arrest or citation stands on the agency's retention schedule (roadmap 1.20R, D25), with everything it is linked to,
/// since a report is kept or destroyed with its family (D1). A record the caller cannot see is "not found".
/// </summary>
/// <param name="RecordType"><c>Incident</c>, <c>Arrest</c> or <c>Citation</c> (<see cref="InvolvementOwnerTypes"/>).</param>
[RequiresPermission(Permissions.RetentionRead)]
[Audited(AuditKind.View)]
public sealed record GetRecordRetentionStatusQuery(string RecordType, Guid RecordId) : IRequest<RecordRetentionStatusDto?>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

/// <summary>
/// The answer. A record that is kept says that alone, whatever keeps it: a rule, an open case, a prosecution, or a record its reader may not
/// see, so that "kept" never tells of one.
/// </summary>
/// <param name="Standing">A <see cref="RetentionStanding"/>: <c>Kept</c>, <c>NotYet</c> or <c>PeriodEnded</c>, which says nothing of holds.</param>
/// <param name="Series">The part of the schedule it falls under (<see cref="RetentionSeries"/>).</param>
/// <param name="Band">The band of its gravest offense (<see cref="RetentionBand"/>).</param>
/// <param name="CountsFrom">The day the period counts from, on the agency's calendar.</param>
/// <param name="CountsFromRecord">The record that day comes from (<see cref="RetentionClockRecord"/>).</param>
/// <param name="CountsFromEvent">What happened to it that day (<see cref="RetentionClockEvent"/>).</param>
/// <param name="PeriodEndsOn">The first day after the period.</param>
/// <param name="ScheduleItem">The item of the agency's records schedule the period rests on.</param>
public sealed record RecordRetentionStatusDto(
    string RecordType, Guid RecordId, string Standing, string? Series, string? Band, DateOnly? CountsFrom, string? CountsFromRecord,
    string? CountsFromEvent, DateOnly? PeriodEndsOn, string? ScheduleItem);

public sealed class GetRecordRetentionStatusValidator : AbstractValidator<GetRecordRetentionStatusQuery>
{
    public GetRecordRetentionStatusValidator()
    {
        RuleFor(q => q.RecordId).NotEmpty();
        RuleFor(q => q.RecordType).Must(t => GetRecordRetentionStatusHandler.TypeOf(t) is not null)
            .WithMessage("Choose an incident, an arrest or a citation.");
    }
}

public sealed class GetRecordRetentionStatusHandler(IApplicationDbContext db, ICurrentUserContext currentUser, ITenantProvider tenant)
    : IRequestHandler<GetRecordRetentionStatusQuery, RecordRetentionStatusDto?>
{
    internal static RetentionClockRecord? TypeOf(string? recordType) => recordType switch
    {
        InvolvementOwnerTypes.Incident => RetentionClockRecord.Incident,
        InvolvementOwnerTypes.Arrest => RetentionClockRecord.Arrest,
        InvolvementOwnerTypes.Citation => RetentionClockRecord.Citation,
        _ => null,
    };

    public async Task<RecordRetentionStatusDto?> Handle(GetRecordRetentionStatusQuery request, CancellationToken cancellationToken)
    {
        if (TypeOf(request.RecordType) is not { } type || !await IsSeenAsync(type, request.RecordId, cancellationToken))
            return null;

        var schedule = AgencyRetention.Of(await AgencySettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken));
        var facts = await RetentionFacts.ReadAsync(
            db, schedule, type, request.RecordId, currentUser.HasPermission(Permissions.EvidenceRead), cancellationToken);
        var told = facts.ToldToReader();
        return new RecordRetentionStatusDto(request.RecordType, request.RecordId, told.Standing.ToString(), told.Series, told.Band?.ToString(),
            told.Clock?.On, told.Clock?.Record.ToString(), told.Clock?.Event.ToString(), told.EligibleOn, told.ScheduleItem);
    }

    private Task<bool> IsSeenAsync(RetentionClockRecord type, Guid id, CancellationToken cancellationToken) => type switch
    {
        RetentionClockRecord.Incident => db.Incidents.WhereVisibleTo(db.Access).AnyAsync(i => i.Id == id, cancellationToken),
        RetentionClockRecord.Arrest => db.Arrests.WhereVisibleTo(db.Access).AnyAsync(a => a.Id == id, cancellationToken),
        _ => db.Citations.WhereVisibleTo(db.Access).AnyAsync(c => c.Id == id, cancellationToken),
    };
}

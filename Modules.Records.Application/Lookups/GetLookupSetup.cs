using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>What the lookup form needs before anything is asked (roadmap 1G.1): whether the agency is connected, whether a reason is asked, and one's own operator record.</summary>
[RequiresPermission(Permissions.LookupRun)]
[Audited(AuditKind.Reference)]
public sealed record GetLookupSetupQuery : IRequest<LookupSetupDto>;

/// <param name="Connected">The agency has a live connection to the state system that can be asked now. The menu entry and the "Run" buttons show only then.</param>
/// <param name="Simulated">It is connected to the simulator: no real person, vehicle or record is searched.</param>
/// <param name="StateFileName">What the state calls its file, for the words on the screen.</param>
/// <param name="Operator">One's own operator record; null where there is none in force.</param>
/// <param name="Refusal">Why one could run nothing today, for what one's own record says; None when it stands.</param>
/// <param name="RunsOutSoon">A date of one's own runs out within the agency's days of warning.</param>
public sealed record LookupSetupDto(
    bool Connected, bool Simulated, string StateFileName, bool ReasonRequired, int WaitSeconds, int AnswerMinutes, LookupOwnOperatorDto? Operator, LookupRefusal Refusal,
    bool RunsOutSoon);

public sealed record LookupOwnOperatorDto(string StateUserId, LookupAccessLevel AccessLevel, DateOnly CertificationEndsOn, DateOnly TrainingCoversThrough)
{
    public override string ToString() => "(one's own operator record)";
}

public sealed class GetLookupSetupHandler(IApplicationDbContext db, ITenantProvider tenant, LookupConnections connections, TimeProvider clock)
    : IRequestHandler<GetLookupSetupQuery, LookupSetupDto>
{
    public async Task<LookupSetupDto> Handle(GetLookupSetupQuery request, CancellationToken cancellationToken)
    {
        var (me, agencyId) = (tenant.GetUserId(), InterfaceConnectionRules.RequireAgency(tenant));
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var today = InterfaceConnectionRules.AgencyToday(settings, clock);
        var warnFrom = today.AddDays(settings.EffectiveInt(ConfigurationKeys.LookupExpiryWarningDays));
        var live = await connections.FindAsync(agencyId, cancellationToken);
        var own = await db.LookupOperators.AsNoTracking().SingleOrDefaultAsync(o => o.AgencyId == agencyId && o.UserId == me && o.EndedAtUtc == null, cancellationToken);
        var refusal = own?.RefusalOn(today) ?? LookupRefusal.NotAnOperator;
        return new LookupSetupDto(
            live is not null, live is { Asker.Descriptor.ReachesRealSystem: false }, settings.State.StateFileName, settings.IsLookupReasonRequired(),
            settings.EffectiveInt(ConfigurationKeys.LookupWaitSeconds), settings.EffectiveInt(ConfigurationKeys.LookupAnswerMinutes),
            own is null ? null : new LookupOwnOperatorDto(own.StateUserId, own.AccessLevel, own.CertificationEndsOn, own.TrainingCoversThrough), refusal,
            RunsOutSoon: own is not null && refusal == LookupRefusal.None && (own.CertificationEndsOn < warnFrom || own.TrainingCoversThrough < warnFrom));
    }
}

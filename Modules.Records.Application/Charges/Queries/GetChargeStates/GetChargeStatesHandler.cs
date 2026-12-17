using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Queries.GetChargeStates;

public sealed class GetChargeStatesHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<GetChargeStatesQuery, ChargeStatesDto>
{
    private static readonly IReadOnlyList<OffenseLevelDto> Levels =
        OffenseLevels.All.Select(l => new OffenseLevelDto(l, l.ToDpsCode(), l.Label())).ToArray();

    private static readonly IReadOnlyList<ChargeStateDto> States =
        UsStates.All.Select(s => new ChargeStateDto(s.Code, s.Name, new StateProfile(s.Code).OffenseLevels)).ToArray();

    public async Task<ChargeStatesDto> Handle(GetChargeStatesQuery request, CancellationToken cancellationToken)
    {
        var state = (await AgencyStateSettings.GetAsync(db, tenantProvider.GetAgencyId(), cancellationToken)).State;
        return new ChargeStatesDto(state.Code, state.Name, state.HasDpsOffenseCodeList, Levels, States);
    }
}

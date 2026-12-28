using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Charges.SearchEntries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.Commands.UpdateCharge;

public sealed class UpdateChargeHandler : IRequestHandler<UpdateChargeCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAuditIdentifierTokenizer _tokenizer;
    private readonly TimeProvider _clock;

    public UpdateChargeHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAuditIdentifierTokenizer tokenizer, TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _tokenizer = tokenizer;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task Handle(UpdateChargeCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        var charge = await _dbContext.Charges.FirstOrDefaultAsync(
            c => c.Id == request.ChargeId &&
                 c.JurisdictionId == jurisdictionId &&
                 c.AgencyId == agencyId,
            cancellationToken)
            ?? throw new InvalidOperationException("Charge not found.");

        var duplicateExists = await _dbContext.Charges.AnyAsync(
            c => c.Id != request.ChargeId &&
                 c.JurisdictionId == jurisdictionId &&
                 c.AgencyId == agencyId &&
                 c.State == charge.State &&
                 c.DpsListVersion == null &&
                 c.UcrCode == request.UcrCode &&
                 c.OffenseName == request.OffenseName,
            cancellationToken);

        if (duplicateExists)
            throw new InvalidOperationException("A charge with the same UCR code and offense name already exists.");

        var previousKey = ChargeKey.Of(charge.DpsOffenseCode, charge.StatuteCode, charge.StatuteCitation, charge.OffenseName);
        charge.Update(
            request.OffenseName,
            request.UcrCategory,
            request.NibrsGroup,
            request.CrimeAgainst,
            request.UcrCode,
            request.OffenseLevel,
            request.IsCitationEligible,
            request.StatuteCode,
            request.StatuteCitation,
            request.DpsOffenseCode);

        if (request.IsActive)
            charge.Activate();
        else
            charge.Deactivate();

        // A charge the agency moved up stays moved up under its new name or statute.
        await MovedUpCharges.FollowAsync(
            _dbContext, previousKey, charge, new ChargeSearchChangeRows(_tenantProvider, _tokenizer), _clock.GetUtcNow().UtcDateTime, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

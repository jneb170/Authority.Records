using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.Commands.CreateNarrative;

public sealed class CreateNarrativeHandler : IRequestHandler<CreateNarrativeCommand, long>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public CreateNarrativeHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
    }

    public async Task<long> Handle(CreateNarrativeCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId         = _tenantProvider.GetUserId();

        await AgencyRecordAccess.EnsureCanAccessOwnerAsync(
            _dbContext, request.OwnerType, request.OwnerId, cancellationToken);

        await IncidentNarrativeGuard.EnsureCanAddAsync(
            _dbContext, _currentUser, _tenantProvider.GetUserId(), request.OwnerType, request.OwnerId, request.AsSupplement, cancellationToken);

        var narrative = new Narrative(jurisdictionId, request.Title, request.Content);
        _dbContext.Narratives.Add(narrative);

        var displayOrder = await _dbContext.NarrativeLinks
            .Where(l => l.JurisdictionId == jurisdictionId
                     && l.OwnerType == request.OwnerType
                     && l.OwnerId == request.OwnerId)
            .CountAsync(cancellationToken);

        var link = new NarrativeLink(
            jurisdictionId, narrative.Id, request.OwnerType, request.OwnerId, userId, displayOrder,
            isSupplement: request.AsSupplement);
        // A supplement is reviewed where the agency reviews supplements (1.1 PR 6), the setting as it is now.
        if (request.AsSupplement)
        {
            var agencyId = await _dbContext.Incidents.AsNoTracking()
                .Where(i => i.Id == request.OwnerId).Select(i => i.AgencyId).FirstAsync(cancellationToken);
            var policy = await Incidents.Review.IncidentReviewSupport.GetPolicyAsync(
                _dbContext, agencyId, Modules.Records.Domain.Common.ReportApprovalTypes.Supplement, cancellationToken);
            if (policy.ApprovalRequired)
                link.RequireSupplementReview();
        }
        _dbContext.NarrativeLinks.Add(link);

        await _dbContext.SaveChangesAsync(cancellationToken);

        return narrative.RecordNumber;
    }
}

using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;

public sealed class UpdateNarrativeContentHandler : IRequestHandler<UpdateNarrativeContentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IModificationContext _modificationContext;

    public UpdateNarrativeContentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser         = currentUser;
    }

    public async Task Handle(UpdateNarrativeContentCommand request, CancellationToken cancellationToken)
    {
        var narrative = await _dbContext.Narratives
            .FirstOrDefaultAsync(n =>
                n.Id == request.NarrativeId &&
                n.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Narrative record not found.");

        await AgencyRecordAccess.EnsureCanAccessNarrativeAsync(_dbContext, narrative.Id, cancellationToken);
        await IncidentNarrativeGuard.EnsureCanChangeAsync(
            _dbContext, _currentUser, _tenantProvider.GetUserId(), narrative.Id, narrative.CreatedBy, NarrativeChange.Edit, cancellationToken);

        narrative.UpdateContent(request.Title, request.Content, _modificationContext);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

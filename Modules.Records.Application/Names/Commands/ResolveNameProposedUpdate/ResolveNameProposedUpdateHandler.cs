using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Names.Commands.ResolveNameProposedUpdate;

public sealed class ResolveNameProposedUpdateHandler : IRequestHandler<ResolveNameProposedUpdateCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public ResolveNameProposedUpdateHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(ResolveNameProposedUpdateCommand request, CancellationToken cancellationToken)
    {
        var proposal = await _dbContext.NameProposedUpdates
            .FirstOrDefaultAsync(p => p.Id == request.ProposalId, cancellationToken)
            ?? throw new InvalidOperationException("Proposed update not found.");
        var userId = _tenantProvider.GetUserId();

        if (request.Applied)
        {
            // Applying means the details went in through the name's edit, which takes its lock.
            var lockedBy = await _dbContext.Names
                .Where(n => n.Id == proposal.NameId)
                .Select(n => n.LockedByUserId)
                .FirstOrDefaultAsync(cancellationToken);
            if (lockedBy != userId)
                throw new InvalidOperationException("Open the name record for editing and save the proposed details before marking them applied.");

            proposal.MarkApplied(userId, DateTime.UtcNow);
        }
        else
        {
            proposal.Dismiss(userId, DateTime.UtcNow);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

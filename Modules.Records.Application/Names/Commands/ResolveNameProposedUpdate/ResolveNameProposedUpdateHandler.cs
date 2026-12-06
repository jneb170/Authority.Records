using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Names.Commands.ResolveNameProposedUpdate;

public sealed class ResolveNameProposedUpdateHandler : IRequestHandler<ResolveNameProposedUpdateCommand>
{
    /// <summary>The refusal of a proposal that is not there, or not in the jurisdiction: the HTTP API answers it as a 404.</summary>
    public const string NotFoundMessage = "Proposed update not found.";

    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public ResolveNameProposedUpdateHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(ResolveNameProposedUpdateCommand request, CancellationToken cancellationToken)
    {
        // A proposal for a name hidden from the caller (only a juvenile subject, roadmap 1.3 D15) is not found.
        var proposal = await _dbContext.NameProposedUpdates
            .WhereNameAllows(_dbContext.Access, p => p.NameId)
            .FirstOrDefaultAsync(p => p.Id == request.ProposalId, cancellationToken)
            ?? throw new InvalidOperationException(NotFoundMessage);
        var userId = _tenantProvider.GetUserId();

        if (request.Applied)
        {
            // Applying means the details went in through the name's edit, which takes its lock.
            // A proposal on a record since merged away was applied on the record it was merged
            // into, where it is shown.
            var lockedBy = await LockHolderOfCurrentRecordAsync(proposal.NameId, cancellationToken);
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

    private async Task<Guid?> LockHolderOfCurrentRecordAsync(Guid nameId, CancellationToken cancellationToken)
    {
        var id = nameId;
        for (var depth = 0; depth < 20; depth++)
        {
            var name = await _dbContext.Names
                .Where(n => n.Id == id)
                .Select(n => new { n.MergedIntoNameId, n.LockedByUserId })
                .FirstOrDefaultAsync(cancellationToken);
            if (name is null)
                return null;
            if (name.MergedIntoNameId is not { } survivor)
                return name.LockedByUserId;
            id = survivor;
        }

        return null;
    }
}

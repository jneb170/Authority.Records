using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Queries.GetNameProposedUpdates;

public sealed class GetNameProposedUpdatesHandler : IRequestHandler<GetNameProposedUpdatesQuery, IReadOnlyList<NameProposedUpdateDto>>
{
    private readonly IApplicationDbContext _dbContext;

    public GetNameProposedUpdatesHandler(IApplicationDbContext dbContext) => _dbContext = dbContext;

    public async Task<IReadOnlyList<NameProposedUpdateDto>> Handle(GetNameProposedUpdatesQuery request, CancellationToken cancellationToken)
    {
        // The jurisdiction filter scopes the rows; the name is shared by the jurisdiction's agencies.
        var nameIds = await NamesShownOnAsync(request.NameId, cancellationToken);
        if (nameIds.Count == 0)
            return [];

        var proposals = await _dbContext.NameProposedUpdates
            .AsNoTracking()
            .Where(p => nameIds.Contains(p.NameId) && p.Status == NameProposedUpdateStatuses.Pending)
            .OrderBy(p => p.ProposedAtUtc)
            .ToListAsync(cancellationToken);

        return proposals
            .Select(p => new NameProposedUpdateDto(
                p.Id, p.Source, p.ProposedAtUtc, p.ProposedByUserId, p.ProposedByAgencyId, p.Fields, p.Values))
            .ToList();
    }

    /// <summary>
    /// The name and every record merged into it, directly or through a chain of merges; empty
    /// when the name is itself merged away. The chain is short in practice; the cap stops a
    /// damaged cycle from looping.
    /// </summary>
    private async Task<HashSet<Guid>> NamesShownOnAsync(Guid nameId, CancellationToken cancellationToken)
    {
        var mergedInto = await _dbContext.Names
            .Where(n => n.Id == nameId)
            .Select(n => new { n.MergedIntoNameId })
            .FirstOrDefaultAsync(cancellationToken);
        if (mergedInto is null || mergedInto.MergedIntoNameId is not null)
            return [];

        var ids = new HashSet<Guid> { nameId };
        var frontier = new List<Guid> { nameId };
        for (var depth = 0; depth < 20 && frontier.Count > 0; depth++)
        {
            var parents = frontier;
            frontier = (await _dbContext.Names
                    .Where(n => n.MergedIntoNameId != null && parents.Contains(n.MergedIntoNameId.Value))
                    .Select(n => n.Id)
                    .ToListAsync(cancellationToken))
                .Where(ids.Add)
                .ToList();
        }

        return ids;
    }
}

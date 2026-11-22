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
        var proposals = await _dbContext.NameProposedUpdates
            .AsNoTracking()
            .Where(p => p.NameId == request.NameId && p.Status == NameProposedUpdateStatuses.Pending)
            .OrderBy(p => p.ProposedAtUtc)
            .ToListAsync(cancellationToken);

        return proposals
            .Select(p => new NameProposedUpdateDto(
                p.Id, p.Source, p.ProposedAtUtc, p.ProposedByUserId, p.ProposedByAgencyId, p.Fields, p.Values))
            .ToList();
    }
}

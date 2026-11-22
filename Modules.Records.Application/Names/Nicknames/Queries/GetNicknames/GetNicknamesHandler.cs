using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;

public sealed class GetNicknamesHandler : IRequestHandler<GetNicknamesQuery, NicknamePageDto>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public GetNicknamesHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task<NicknamePageDto> Handle(GetNicknamesQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var table = _db.NameNicknames.AsNoTracking().Where(n => n.JurisdictionId == jurisdictionId);

        var tableCount = await table.CountAsync(cancellationToken);
        var activeCount = await table.CountAsync(n => n.IsActive, cancellationToken);

        var query = table;
        if (!request.IncludeInactive)
            query = query.Where(n => n.IsActive);

        var search = MatchNormalizer.Name(request.Search);
        if (search.Length > 0)
            query = query.Where(n => n.GivenNameKey.StartsWith(search) || n.NicknameKey.StartsWith(search));

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(n => n.GivenNameKey)
            .ThenBy(n => n.NicknameKey)
            .Skip(request.Skip)
            .Take(request.Take)
            .Select(n => new NicknameDto(n.Id, n.GivenName, n.Nickname, n.IsActive, n.IsStandard))
            .ToListAsync(cancellationToken);

        return new NicknamePageDto(items, total, tableCount, activeCount);
    }
}

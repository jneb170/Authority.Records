using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Nicknames.Commands.LoadStandardNicknames;

public sealed class LoadStandardNicknamesHandler : IRequestHandler<LoadStandardNicknamesCommand, int>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public LoadStandardNicknamesHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task<int> Handle(LoadStandardNicknamesCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var held = _db.NameNicknames.Where(n => n.JurisdictionId == jurisdictionId);

        if (request.OnlyWhenEmpty && await held.AnyAsync(cancellationToken))
            return 0;

        var existing = await held
            .Select(n => new { n.GivenNameKey, n.NicknameKey })
            .ToListAsync(cancellationToken);

        var added = NameNickname.LoadStandardList(
            jurisdictionId,
            StandardNicknameList.Pairs,
            existing.Select(e => (e.GivenNameKey, e.NicknameKey)));
        if (added.Count == 0)
            return 0;

        _db.NameNicknames.AddRange(added);
        await NicknameChanges.RequestFullDuplicateScanAsync(_db, jurisdictionId, cancellationToken);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another request loaded the list at the same moment; the unique index kept one copy.
            return 0;
        }

        return added.Count;
    }
}

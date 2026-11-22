using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Nicknames.Commands.AddNickname;

public sealed class AddNicknameHandler : IRequestHandler<AddNicknameCommand, Guid>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public AddNicknameHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task<Guid> Handle(AddNicknameCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var givenKey = MatchNormalizer.Name(request.GivenName);
        var nicknameKey = MatchNormalizer.Name(request.Nickname);

        var existing = await _db.NameNicknames
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && n.GivenNameKey == givenKey && n.NicknameKey == nicknameKey)
            .Select(n => new { n.IsActive })
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            throw new DomainException("nickname.duplicate", existing.IsActive
                ? "That pair is already in the nickname table."
                : "That pair is already in the nickname table and switched off. Switch it on instead.");
        }

        var pair = NameNickname.Add(jurisdictionId, request.GivenName, request.Nickname);
        _db.NameNicknames.Add(pair);
        await NicknameChanges.RequestFullDuplicateScanAsync(_db, jurisdictionId, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return pair.Id;
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Names.Nicknames.Commands.SetNicknameActive;

public sealed class SetNicknameActiveHandler : IRequestHandler<SetNicknameActiveCommand>
{
    private readonly IApplicationDbContext _db;

    public SetNicknameActiveHandler(IApplicationDbContext db)
    {
        _db = db;
    }

    public async Task Handle(SetNicknameActiveCommand request, CancellationToken cancellationToken)
    {
        // The jurisdiction filter keeps another jurisdiction's pairs out of reach.
        var pair = await _db.NameNicknames.FirstOrDefaultAsync(n => n.Id == request.NicknameId, cancellationToken)
            ?? throw new DomainException("nickname.not-found", "That nickname pair was not found.");

        if (request.IsActive)
            pair.Activate();
        else
            pair.Deactivate();

        if (pair.DomainEvents.Count > 0)
            await NicknameChanges.RequestFullDuplicateScanAsync(_db, pair.JurisdictionId, cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
    }
}

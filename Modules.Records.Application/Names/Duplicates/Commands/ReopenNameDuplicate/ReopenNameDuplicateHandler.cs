using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Names.Duplicates.Commands.ReopenNameDuplicate;

public sealed class ReopenNameDuplicateHandler : IRequestHandler<ReopenNameDuplicateCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public ReopenNameDuplicateHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(ReopenNameDuplicateCommand request, CancellationToken cancellationToken)
    {
        var userId = _tenantProvider.GetUserId();

        // The jurisdiction filter keeps another jurisdiction's pairs out of reach, and a pair with a name that is only a
        // juvenile subject the reviewer may not see is not found either (roadmap 1.3, D15).
        var access = _db.Access;
        var pair = await _db.NameDuplicateCandidates
                       .WhereNameAllows(access, c => c.FirstNameId)
                       .WhereNameAllows(access, c => c.SecondNameId)
                       .FirstOrDefaultAsync(c => c.Id == request.CandidateId, cancellationToken)
            ?? throw new DomainException("duplicate.not-found", "That possible duplicate was not found.");

        var nowUtc = DateTime.UtcNow;
        pair.Reopen(userId, nowUtc);

        // The scan only looks again at names that change, and it left the pair alone while it was
        // dismissed, so score it now: fresh evidence if it still matches, off the queue if not. As the scan does, on every detail of
        // the two, those closed to this reviewer included (3.3 D18): the queue is every reviewer's.
        NameMatchResult? result;
        using (SystemAccess.Begin())
            result = await new NameMatchFinder(_db)
                .ScorePairAsync(pair.JurisdictionId, pair.FirstNameId, pair.SecondNameId, cancellationToken);
        if (result is null)
            pair.Close(NameDuplicateClosedReasons.NameDeleted);
        else if (ScanNameDuplicatesHandler.Qualifies(result))
            pair.FoundAgain(result, nowUtc);
        else
            pair.Close(NameDuplicateClosedReasons.NoLongerMatches);

        await _db.SaveChangesAsync(cancellationToken);
    }
}

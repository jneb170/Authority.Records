using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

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

        var pair = await DuplicatePairsAsSeen.FindAsync(_db, request.CandidateId, cancellationToken);

        var nowUtc = DateTime.UtcNow;
        pair.Reopen(userId, nowUtc);

        // The scan only looks again at names that change, and it left the pair alone while it was
        // dismissed, so score it now: fresh evidence if it still matches, off the queue if not. As the scan does, on every detail of
        // the two, those closed to this reviewer included (3.3 D18): the queue is every reviewer's.
        var result = await new NameMatchFinder(_db, wholeIndex: true)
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

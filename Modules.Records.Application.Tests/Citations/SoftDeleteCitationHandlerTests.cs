using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Citations.Commands.SoftDeleteCitation;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Citations;

/// <summary>
/// The citation page offers Delete only to the user editing the citation (1.25 slice C): the command refuses it under
/// another user's live lock, whoever sends it, and allows it to the lock's holder or when no one holds it.
/// </summary>
public sealed class SoftDeleteCitationHandlerTests
{
    [Fact]
    public async Task Handle_RefusesTheDelete_UnderAnotherUsersLiveLock()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var (jurisdictionId, agencyId, holderId, otherId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var citation = new Citation(jurisdictionId, agencyId, "Citation", DateTime.UtcNow.AddDays(-1), "CT-1");
        citation.AcquireLock(new UserModificationContext(holderId), TimeSpan.FromMinutes(15));
        db.Citations.Add(citation);
        await db.SaveChangesAsync(CancellationToken.None);

        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            new SoftDeleteCitationHandler(db, new TestTenantProvider(jurisdictionId, agencyId, otherId))
                .Handle(new SoftDeleteCitationCommand(citation.Id), CancellationToken.None));
        Assert.Equal("record.locked", refused.Code);
        Assert.False((await db.Citations.AsNoTracking().SingleAsync(c => c.Id == citation.Id)).IsDeleted);

        await new SoftDeleteCitationHandler(db, new TestTenantProvider(jurisdictionId, agencyId, holderId))
            .Handle(new SoftDeleteCitationCommand(citation.Id), CancellationToken.None);
        Assert.True(citation.IsDeleted);
    }
}

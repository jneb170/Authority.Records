using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// 1.25 PR 8 (found by the citations session): an arrest names itself in the audit row of a list or search that
/// returned it, as an incident does, so the trail says which arrests a person was shown, not only how many.
/// </summary>
public sealed class ArrestAuditSubjectTests
{
    [Fact]
    public void AnArrest_IsTheAuditSubjectOfTheListThatShowsIt()
    {
        var id = Guid.NewGuid();
        var arrest = new ArrestDto(id, 42, Guid.NewGuid(), Guid.NewGuid(), null, null, null, DateTime.UtcNow, "Draft", false, null,
            Guid.NewGuid(), null, DateTime.UtcNow, DateTime.UtcNow);

        IAuditSubject subject = arrest;

        Assert.Equal(new AuditSubject(AuditSubjects.Arrest, id, 42), subject.GetAuditSubject());
    }
}

using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Mugshots.Commands.SetPrimaryMugshot;
using Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Mugshots;

/// <summary>
/// 1.25 PR 12b review: a primary or removal's audit row names the record whose photo it was as well as the photo, refused
/// or not. A removed photo's link is deleted, so the photo alone no longer says whose it was.
/// </summary>
public sealed class MugshotAuditSubjectsTests
{
    [Fact]
    public void APrimaryOrRemoval_NamesThePhotoAndItsRecord()
    {
        var mugshot = Guid.NewGuid();
        foreach (var (ownerType, subject) in new[] { (MugshotOwnerTypes.Name, AuditSubjects.Name), (MugshotOwnerTypes.Arrest, AuditSubjects.Arrest) })
        {
            var owner = Guid.NewGuid();
            var expected = new[] { AuditSubject.ById(AuditSubjects.Mugshot, mugshot), AuditSubject.ById(subject, owner) };

            Assert.Equal(expected, new SetPrimaryMugshotCommand(mugshot, ownerType, owner).GetAuditSubjects());
            Assert.Equal(expected, new UnlinkMugshotFromOwnerCommand(mugshot, ownerType, owner).GetAuditSubjects());
        }
    }
}

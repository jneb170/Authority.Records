using Modules.Records.Application.Common.Queries.GetRecentActivity;

namespace Modules.Records.Application.Tests.Common;

/// <summary>Issue #135: which user the dashboard feed names for a row, and how.</summary>
public sealed class RecentActivityActorTests
{
    private static readonly Guid Creator = Guid.NewGuid();
    private static readonly Guid Editor = Guid.NewGuid();
    private static readonly DateTime Created = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ModifiedRecord_NamesTheLastModifier()
        => Assert.Equal(Editor, GetRecentActivityHandler.ActorId(Creator, Editor, Created, Created.AddHours(1)));

    [Fact]
    public void RecordSavedRightAfterCreate_NamesTheCreator()
        // The create pages save again straight after a create; that still reads "Created".
        => Assert.Equal(Creator, GetRecentActivityHandler.ActorId(Creator, Editor, Created, Created.AddSeconds(20)));

    [Fact]
    public void UnstampedCreator_IsNobody()
        => Assert.Null(GetRecentActivityHandler.ActorId(Guid.Empty, null, Created, Created));

    [Theory]
    [InlineData("Pat Officer", "Pat Officer")]
    [InlineData(" Pat Officer ", "Pat Officer")]
    [InlineData("pat@agency.example", null)]
    [InlineData(" ", null)]
    public void DisplayName_NeverShowsASignIn(string lookedUp, string? shown)
        => Assert.Equal(shown, GetRecentActivityHandler.DisplayName(lookedUp));
}

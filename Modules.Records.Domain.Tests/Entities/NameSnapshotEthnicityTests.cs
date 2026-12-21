using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The citation's defendant and the arrest's person keep an ethnicity beside the race (citation-race-or-ethnicity.md,
/// decision 1): created with it, refreshed from the name with it, edited with it, and kept apart from the race.
/// </summary>
public sealed class NameSnapshotEthnicityTests
{
    private static readonly Guid Race = Guid.NewGuid();
    private static readonly Guid Hispanic = Guid.NewGuid();
    private static readonly Guid NotHispanic = Guid.NewGuid();

    [Fact]
    public void CitationSnapshot_KeepsTheEthnicity_ThroughCreateRefreshAndUpdate()
    {
        var snapshot = CitationNameSnapshot.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, NameTypes.Person, "Perez",
            "Mary", null, null, Race, Hispanic, null, null, null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, false, null, null, null, null, null, null, null, Guid.NewGuid());
        Assert.Equal((Race, Hispanic), (snapshot.RaceId, snapshot.EthnicityId));

        snapshot.RefreshFromSource(null, null, NameTypes.Person, "Perez", "Mary", null, null, Race, NotHispanic, null, null, null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null, null, null, null, null, null,
            null, Guid.NewGuid());
        Assert.Equal((Race, NotHispanic), (snapshot.RaceId, snapshot.EthnicityId));

        snapshot.UpdateDetails(null, null, NameTypes.Person, "Perez", "Mary", null, null, Race, null, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, false, null, null, null, null, null, null, null);
        Assert.Equal(Race, snapshot.RaceId);
        Assert.Null(snapshot.EthnicityId);
    }

    [Fact]
    public void ArrestSnapshot_KeepsTheEthnicity_ThroughCreateRefreshAndUpdate()
    {
        var snapshot = ArrestNameSnapshot.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, NameTypes.Person, "Reyes",
            "Anthony", null, null, Race, Hispanic, null, null, null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, false, null, null, null, null, null, null, null, Guid.NewGuid());
        Assert.Equal((Race, Hispanic), (snapshot.RaceId, snapshot.EthnicityId));

        snapshot.RefreshFromSource(null, null, NameTypes.Person, "Reyes", "Anthony", null, null, Race, NotHispanic, null, null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null, null, null, null, null,
            null, null, Guid.NewGuid());
        Assert.Equal((Race, NotHispanic), (snapshot.RaceId, snapshot.EthnicityId));

        snapshot.UpdateDetails(null, null, NameTypes.Person, "Reyes", "Anthony", null, null, Race, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, false, null, null, null, null, null, null, null);
        Assert.Null(snapshot.EthnicityId);
    }
}

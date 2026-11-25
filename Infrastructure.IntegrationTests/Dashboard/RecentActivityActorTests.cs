using Infrastructure.IntegrationTests.MasterIndices;
using Modules.Records.Application.Common.Queries.GetRecentActivity;

namespace Infrastructure.IntegrationTests.Dashboard;

/// <summary>
/// Issue #135: the dashboard feed has a "who" column. Each row names the user who created the
/// record (or last modified it) by display name, never by id or by sign-in email.
/// </summary>
public sealed class RecentActivityActorTests : MasterIndexHarness
{
    [Fact]
    public async Task Feed_NamesTheActingUser()
    {
        UserNames[UserA] = "Pat Officer";
        ActAs(UserA, AgencyA);
        await CreateNameAsync("Smith", "John");

        var feed = await Send(new GetRecentActivityQuery(UserA, JurisdictionId, IncludeAllUsers: true));

        var row = Assert.Single(feed);
        Assert.Equal(UserA, row.ActedByUserId);
        Assert.Equal("Pat Officer", row.ActedBy);
    }

    [Fact]
    public async Task Feed_ShowsNoName_ForAnAccountWithoutOne()
    {
        // The user lookup falls back to the email address when an account has no name.
        UserNames[UserB] = "records.clerk@agency.example";
        ActAs(UserB, AgencyA);
        await CreateNameAsync("Jones", "Mary");
        ActAs(UserA, AgencyA);

        var row = Assert.Single(await Send(new GetRecentActivityQuery(UserA, JurisdictionId, IncludeAllUsers: true)));

        Assert.Equal(UserB, row.ActedByUserId);
        Assert.Null(row.ActedBy);
    }

    [Fact]
    public async Task Feed_ShowsNoName_ForAnUnknownUser()
    {
        ActAs(UserA, AgencyA);
        await CreateNameAsync("Brown", "Ann");

        var row = Assert.Single(await Send(new GetRecentActivityQuery(UserA, JurisdictionId, IncludeAllUsers: true)));

        Assert.Equal(UserA, row.ActedByUserId);
        Assert.Null(row.ActedBy);
    }
}

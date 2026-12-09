using Shared.Infrastructure.Identity;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Classic B0, D4: the one answer to "which agency does this request work in", a pure function of the session's stored
/// choice, the account's home agency and the agencies it may work in now (active, in its jurisdiction, by name).
/// </summary>
public sealed class ActiveAgencyResolverTests
{
    private static readonly Guid Home = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid Bay = Guid.Parse("20000000-0000-4000-8000-000000000002");
    private static readonly Guid Cove = Guid.Parse("30000000-0000-4000-8000-000000000003");
    private static readonly Guid Left = Guid.Parse("40000000-0000-4000-8000-000000000004");
    private static readonly Guid Jurisdiction = Guid.Parse("50000000-0000-4000-8000-000000000005");

    private static SessionAgency Agency(Guid id, string name) => new(id, Jurisdiction, name, name[..3]);

    /// <summary>The usable agencies in the order <see cref="AccountAgencies"/> gives them: by name.</summary>
    private static readonly SessionAgency[] HomeBayCove = [Agency(Bay, "Bay Police"), Agency(Cove, "Cove Police"), Agency(Home, "Home Police")];

    public static TheoryData<string, Guid?, Guid, SessionAgency[], Guid> Cases => new()
    {
        { "a stored choice the account may work in", Bay, Home, HomeBayCove, Bay },
        { "nothing stored: the home agency", null, Home, HomeBayCove, Home },
        { "an empty stored value is no choice", Guid.Empty, Home, HomeBayCove, Home },
        { "a stored agency the account has left: home, never the agency left", Left, Home, HomeBayCove, Home },
        {
            "a deactivated home agency is not fallen back into: the first usable by name",
            null, Home, [Agency(Bay, "Bay Police"), Agency(Cove, "Cove Police")], Bay
        },
        {
            "a stale choice and a deactivated home: the first usable by name",
            Left, Home, [Agency(Cove, "Cove Police")], Cove
        },
        { "a jurisdiction administrator: no home, the first usable by name", null, Guid.Empty, HomeBayCove, Bay },
        { "a jurisdiction administrator's stored choice", Cove, Guid.Empty, HomeBayCove, Cove },
        { "no usable agency: none, which owns no record", null, Home, [], Guid.Empty },
        { "no usable agency, whatever is stored", Bay, Home, [], Guid.Empty },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_request_works_in(string because, Guid? stored, Guid home, SessionAgency[] usable, Guid expected)
    {
        Assert.True(expected == ActiveAgency.Resolve(stored, home, usable), because);
    }
}

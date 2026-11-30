using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Charges;

/// <summary>
/// Admin > Charges browses the whole catalog, every state's rows included, in the order by name: the pickers' order,
/// which lists the rows that cite a statute first (write-flow audit item 6), would separate rows of the same name.
/// </summary>
public sealed class AdminChargesPageTests : IDisposable
{
    private readonly BunitContext _context = new();
    private readonly FakeChargeService _charges = new();

    public AdminChargesPageTests()
    {
        _context.Services.AddSingleton<IChargeService>(_charges);
        _context.Services.AddSingleton<ICurrentUserContext>(new User());
        _context.Services.AddSingleton<IAgencyStateService>(new TexasAgency());
    }

    public void Dispose() => _context.Dispose();

    [Fact]
    public void Browses_the_catalog_by_name_with_every_states_rows()
    {
        _charges.Answer =
        [
            new ChargeDto(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Burglary", "", "", "", "220", "Felony", null, false, true,
                OffenseLevel: OffenseLevel.FelonyUnspecified, State: UsStates.Texas),
        ];

        var page = _context.Render<Modules.Records.UI.Pages.Admin.Charges>();

        var search = Assert.Single(_charges.Searches);
        Assert.False(search.StatuteFirst);
        Assert.True(search.IncludeOtherStates);
        page.WaitForAssertion(() => Assert.Contains("Burglary", page.Markup));
    }

    private sealed class User : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool IsDemoUser => false;
        public bool HasPermission(string permission) => permission == Permissions.AdminCharges;
    }

    private sealed class TexasAgency : IAgencyStateService
    {
        public AgencyStateSettings Current { get; } = AgencyStateSettings.From(UsStates.Texas, null, null);
        public Task<AgencyStateSettings> GetAsync() => Task.FromResult(Current);
        public void Reset() { }
    }
}

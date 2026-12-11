using System.Reflection;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Nibrs;

namespace Modules.Records.UI.Tests.Cases;

/// <summary>
/// The case panel on the classic incident page, since the classic case page went (classic retirement B17): a supervisor
/// opening a case lands on the React case, loaded from the server, since the Blazor router serves no page there and a
/// navigation in code to an address it does not serve shows "not found" in place (<c>ClassicNavigation</c>).
/// </summary>
public sealed class CasePanelTests : IDisposable
{
    private readonly BunitContext _context = new();
    private readonly FakeCases _cases = new();

    public CasePanelTests()
    {
        _context.Services.AddSingleton<ICaseService>(_cases);
        _context.Services.AddSingleton<IAgencyClock>(new IncidentNibrsClearanceTests.FakeClock());
        _context.Services.AddSingleton(DispatchProxy.Create<ITenantProvider, IncidentNibrsClearanceTests.Unused>());
        _context.AddAuthorization().SetAuthorized("supervisor").SetPolicies(Permissions.CaseSupervise);
    }

    [Fact]
    public void Open_case_opens_the_incidents_case_and_loads_the_React_case_page_from_the_server()
    {
        var incidentId = new Guid("0b9c3c1e-2f7a-4d6e-9a51-6c2d8e4f1a20");
        var panel = _context.Render<CasePanel>(p => p
            .Add(c => c.IncidentId, incidentId)
            .Add(c => c.IncidentRecordNumber, 10042L)
            .Add(c => c.IncidentStatus, nameof(RecordStatus.Open)));

        panel.Find("button.btn-primary").Click();

        Assert.Equal([incidentId], _cases.Opened);
        var navigation = _context.Services.GetRequiredService<BunitNavigationManager>();
        var load = Assert.Single(navigation.History);
        Assert.Equal("/app/cases/by-incident/10042", load.Uri);
        Assert.True(load.Options.ForceLoad);
    }

    public void Dispose() => _context.Dispose();

    /// <summary>No case on the incident until it is opened.</summary>
    private sealed class FakeCases : ICaseService
    {
        public List<Guid> Opened { get; } = [];

        public Task<CaseDetailDto?> GetByIncidentAsync(long incidentRecordNumber) => Task.FromResult<CaseDetailDto?>(null);

        public Task<Guid> OpenAsync(Guid incidentId)
        {
            Opened.Add(incidentId);
            return Task.FromResult(new Guid("7f1d2c3b-4a5e-4f60-8b71-92a3b4c5d6e7"));
        }
    }
}

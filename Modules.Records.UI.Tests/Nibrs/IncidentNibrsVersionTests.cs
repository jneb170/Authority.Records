using System.Reflection;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;
using static Modules.Records.UI.Tests.Nibrs.IncidentNibrsClearanceTests;

namespace Modules.Records.UI.Tests.Nibrs;

/// <summary>
/// The incident version a victim's save sends from the classic incident page (roadmap 1.27 follow-up): the section's latest
/// read's while it shows the victim as the form opened on it, so the page's own save meanwhile does not refuse the form,
/// and the one the form opened with once a read shows the victim otherwise, as a withdrawn pseudonym does (the victim then
/// shows the person's name id), so the server refuses the screened form.
/// </summary>
public sealed class IncidentNibrsVersionTests : IDisposable
{
    private static readonly Guid IncidentId = Guid.NewGuid();
    private static readonly Guid VictimId = Guid.NewGuid();
    private static readonly Guid NameId = Guid.NewGuid();
    private readonly BunitContext _context = new();
    private readonly FakeNibrs _nibrs = new();

    public IncidentNibrsVersionTests()
    {
        _context.Services.AddSingleton<IIncidentNibrsService>(_nibrs);
        _context.Services.AddSingleton<ICurrentUserContext>(new FakeUser { Permissions = [Permissions.IncidentRead, Permissions.IncidentWrite] });
        _context.Services.AddSingleton<IAgencyClock>(new FakeClock());
        _context.Services.AddSingleton<INibrsReportService>(new NoReports());
        _context.Services.AddSingleton(DispatchProxy.Create<INameService, Unused>());
    }

    /// <summary>The incident with one victim, hidden behind a pseudonym (no name id) or shown in full.</summary>
    private static IncidentNibrsDto Data(Guid version, bool withdrawn = false) =>
        new(IncidentId, [], [
                new IncidentVictimDto(VictimId, 1, "001", withdrawn ? "Pseudovictim, Alma" : "A.B. (pseudonym)", withdrawn ? 7 : null,
                    new IncidentVictimDetails { VictimType = "I", Age = "34", NameId = withdrawn ? NameId : null })
                {
                    Pseudonym = withdrawn ? null : "A.B.",
                    IncidentVersion = version,
                },
            ], [], [], [],
            new IncidentNibrsAdministrativeDto("TX0000000", "TX", false, false, null, null, null),
            [], null);

    private IRenderedComponent<IncidentNibrsSection> Render(IncidentNibrsDto data)
    {
        _nibrs.Data = data;
        return _context.Render<IncidentNibrsSection>(p => p
            .Add(c => c.IncidentId, IncidentId)
            .Add(c => c.CanModify, true)
            .Add(c => c.Revision, 0));
    }

    /// <summary>The page saves and bumps the section's revision, so the section reads the segments again.</summary>
    private static void PageSaved(IRenderedComponent<IncidentNibrsSection> section, int revision) =>
        section.Render(p => p.Add(c => c.Revision, revision));

    private static void EditVictim(IRenderedComponent<IncidentNibrsSection> section) =>
        section.FindAll("button").First(b => b.TextContent.Trim() == "Edit").Click();

    private static void SaveVictim(IRenderedComponent<IncidentNibrsSection> section) =>
        section.FindAll("button").First(b => b.TextContent.Trim() == "Save victim").Click();

    [Fact]
    public void The_pages_own_save_meanwhile_leaves_the_victim_as_it_was_so_its_newer_version_is_sent()
    {
        var opened = Guid.NewGuid();
        var saved = Guid.NewGuid();
        var section = Render(Data(opened));
        EditVictim(section);

        _nibrs.Data = Data(saved);
        PageSaved(section, 1);
        SaveVictim(section);

        Assert.Equal([(VictimId, (Guid?)saved)], _nibrs.SavedVictims);
    }

    [Fact]
    public void A_read_that_shows_the_victim_otherwise_keeps_the_version_the_form_opened_with()
    {
        var opened = Guid.NewGuid();
        var section = Render(Data(opened));
        EditVictim(section);

        // The pseudonym withdrawn meanwhile: the victim shows the person's name id, and the incident a newer version.
        _nibrs.Data = Data(Guid.NewGuid(), withdrawn: true);
        PageSaved(section, 1);
        SaveVictim(section);

        Assert.Equal([(VictimId, (Guid?)opened)], _nibrs.SavedVictims);
    }

    public void Dispose() => _context.Dispose();
}

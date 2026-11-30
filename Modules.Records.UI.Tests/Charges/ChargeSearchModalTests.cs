using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Charges;

/// <summary>
/// The classic pages' charge picker (write-flow audit item 6): it lists the charges in the server's order, which puts
/// the ones that cite a statute first, and says "no statute" on a generic one, including a DPS generic Class C code
/// whose statute column holds DPS's "X CLASS C" marker. A record's own charge list, which passes no
/// <see cref="ChargeSummary.CitesStatute"/>, shows the statute as it is.
/// </summary>
public sealed class ChargeSearchModalTests : IDisposable
{
    private readonly BunitContext _context = new();
    private readonly FakeChargeService _charges = new();

    public ChargeSearchModalTests() => _context.Services.AddSingleton<IChargeService>(_charges);

    public void Dispose() => _context.Dispose();

    private static ChargeDto Charge(string name, OffenseLevel level, string? code = null, string? citation = null, string? dps = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), name, "", "", "", "220", "", null, level.IsFineOnly(), true,
            OffenseLevel: level, StatuteCode: code, StatuteCitation: citation, DpsOffenseCode: dps, DpsListVersion: dps is null ? null : 20);

    [Fact]
    public void Lists_the_server_order_and_says_no_statute_on_the_generic_rows()
    {
        _charges.Answer =
        [
            Charge("BURGLARY OF HABITATION", OffenseLevel.SecondDegreeFelony, "PC", "30.02(c)(2)", "22990003"),
            Charge("Burglary", OffenseLevel.FelonyUnspecified),
            Charge("THEFT CLASS C", OffenseLevel.ClassCMisdemeanor, "X", "CLASS C", "23999999"),
        ];

        var modal = _context.Render<ChargeSearchModal>(p => p.Add(c => c.Visible, true));
        Assert.True(Assert.Single(_charges.Searches).StatuteFirst);

        var rows = modal.FindAll(".list-group-item").Select(r => r.TextContent).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Contains("BURGLARY OF HABITATION", rows[0]);
        Assert.Contains("· PC 30.02(c)(2)", rows[0]);
        Assert.DoesNotContain("no statute", rows[0]);
        Assert.Contains("Burglary", rows[1]);
        Assert.Contains("· no statute", rows[1]);
        Assert.Contains("· no statute", rows[2]);
        Assert.DoesNotContain("X CLASS C", rows[2]);
        Assert.Contains("DPS 23999999", rows[2]);
    }

    [Fact]
    public void A_summary_without_CitesStatute_shows_the_statute_as_it_is()
    {
        var summary = _context.Render<ChargeSummary>(p => p
            .Add(c => c.Level, "Class C misdemeanor")
            .Add(c => c.Statute, "X CLASS C")
            .Add(c => c.DpsOffenseCode, "23999999"));

        Assert.Contains("· X CLASS C", summary.Markup);
        Assert.DoesNotContain("no statute", summary.Markup);
    }
}

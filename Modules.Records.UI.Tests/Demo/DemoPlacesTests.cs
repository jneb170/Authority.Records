using Modules.Records.UI.Demo;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>The former names a demo database kept from before still holds: the dispatch calls there name its own places.</summary>
public sealed class DemoPlacesTests
{
    [Fact]
    public void Every_named_place_of_a_call_has_its_former_name_and_address()
    {
        var calls = DemoDispatchCalls.ForReport.Concat(DemoDispatchCalls.Opening).Concat(DemoDispatchCalls.Trial).ToList();
        Assert.All(calls.Where(c => c.Place is not null), call =>
        {
            var former = DemoPlaces.Former(call);
            Assert.Equal([call.Place, former.Place], DemoPlaces.NamesOf(call.Place!));
            Assert.NotEqual(call.Address, former.Address);
        });
        // The two real intersections keep theirs.
        Assert.All(calls.Where(c => c.Place is null), call => Assert.Equal(call, DemoPlaces.Former(call)));
    }

    [Fact]
    public void A_citations_text_is_looked_for_as_a_database_kept_from_before_holds_it() =>
        Assert.Equal("Open container of alcohol in a vehicle parked on E 15th St outside The Fillmore Pub.",
            DemoPlaces.TextsOf(DemoDataset.CitationDescription("doyle-container"))[1]);

    [Fact]
    public void A_name_that_did_not_change_is_looked_for_alone() =>
        Assert.Equal(["Prairie Creek Community Bank"], DemoPlaces.NamesOf("Prairie Creek Community Bank"));
}

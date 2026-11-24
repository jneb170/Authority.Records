using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Modules.Records.UI.Components;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Tests.ErrorHandling;

/// <summary>
/// Issue #129: record pages for a missing record answered 200. The shared not-found state turns the
/// prerendered response into a 404 and leaves its message for the error page, and leaves alone a response
/// that has already started.
/// </summary>
public sealed class RecordNotFoundTests
{
    private static readonly RecordNotFoundText Incident = new("Incident", 99999, "/incidents", "incidents");

    [Fact]
    public void MarkResponseNotFound_SetsA404_AndLeavesTheMessageForTheErrorPage()
    {
        var context = new DefaultHttpContext();

        Assert.True(RecordNotFound.MarkResponseNotFound(context, Incident));
        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
        Assert.Same(Incident, RecordNotFoundText.From(context));
    }

    [Fact]
    public void MarkResponseNotFound_LeavesAStartedResponseAlone()
    {
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());

        Assert.False(RecordNotFound.MarkResponseNotFound(context, Incident));
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Null(RecordNotFoundText.From(context));
    }

    [Fact]
    public void MarkResponseNotFound_WithoutAContext_DoesNothing()
        => Assert.False(RecordNotFound.MarkResponseNotFound(null, Incident));

    [Fact]
    public void Text_NamesTheRecord_WithoutSayingWhetherItExistsElsewhere()
    {
        Assert.Equal("Incident not found", Incident.Title);
        Assert.StartsWith("Incident #99999 doesn't exist, or you don't have access to it.", Incident.Message);
        Assert.Equal("/incidents", Incident.ButtonUrl);
        Assert.Equal("Back to incidents", Incident.ButtonText);
    }

    [Fact]
    public void Text_WithoutAList_GoesBackToTheDashboard()
    {
        var text = new RecordNotFoundText("Case", null, null, null);

        Assert.Equal("This case doesn't exist, or you don't have access to it.", text.Message);
        Assert.Equal("/", text.ButtonUrl);
        Assert.Equal("Back to the dashboard", text.ButtonText);
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public StartedResponseFeature() => StatusCode = StatusCodes.Status200OK;
        public override bool HasStarted => true;
    }
}

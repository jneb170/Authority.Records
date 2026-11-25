using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Modules.Records.UI.Pages;

namespace Modules.Records.UI.Tests.ErrorHandling;

/// <summary>
/// Issue #129: the Router's NotFoundPage. Program.cs re-executes a 404 to "/Error/{0}", so the page has to own
/// the literal /Error/404 (which outranks Pages/Error.cshtml's "/Error/{statusCode:int?}") and be reachable
/// signed out, because an unknown address is a 404 for everyone. Checked in the running app as well: an
/// unknown address and a missing record both answer 404 with this page inside the layout.
/// </summary>
public sealed class NotFoundPageTests
{
    [Fact]
    public void NotFoundPage_OwnsTheReExecuted404Route()
    {
        var route = Assert.Single(typeof(NotFound).GetCustomAttributes<RouteAttribute>());
        Assert.Equal("/Error/404", route.Template);
    }

    [Fact]
    public void NotFoundPage_IsReachableSignedOut()
        => Assert.NotNull(typeof(NotFound).GetCustomAttribute<AllowAnonymousAttribute>());

    [Fact]
    public void NotFoundPage_HasItsOwnLayout_SoASignedOutVisitorDoesNotGetTheAppNavigation()
        => Assert.Equal(typeof(Shared.NotFoundLayout), typeof(NotFound).GetCustomAttribute<LayoutAttribute>()?.LayoutType);
}

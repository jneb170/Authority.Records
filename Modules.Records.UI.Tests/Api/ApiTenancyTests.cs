using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Api;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// For a request under /api the tenant and user come from the principal alone (the claims-only providers); pages and
/// the Blazor circuit keep the providers that follow the agency picked in the header.
/// </summary>
public sealed class ApiTenancyTests
{
    [Theory]
    [InlineData("/api/v1/incidents", typeof(HttpTenantProvider), typeof(HttpCurrentUserContext))]
    [InlineData("/API/v1/charges", typeof(HttpTenantProvider), typeof(HttpCurrentUserContext))]
    [InlineData("/incidents/10000", typeof(BlazorTenantProvider), typeof(BlazorCurrentUserContext))]
    [InlineData("/_blazor", typeof(BlazorTenantProvider), typeof(BlazorCurrentUserContext))]
    [InlineData("/apiary", typeof(BlazorTenantProvider), typeof(BlazorCurrentUserContext))]
    public void ApiRequests_GetThePrincipalOnlyTenant_EverythingElseTheBlazorOne(string path, Type tenantType, Type userType)
    {
        var services = new ServiceCollection();
        services.AddHttpContextAccessor();
        services.AddRecordsApi();

        // Only the registrations are under test; resolving the concrete providers would need the whole host.
        var tenant = services.Last(d => d.ServiceType == typeof(ITenantProvider));
        var user = services.Last(d => d.ServiceType == typeof(Modules.Records.Application.Abstractions.ICurrentUserContext));
        Assert.Equal(ServiceLifetime.Scoped, tenant.Lifetime);

        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext { Request = { Path = path } } };
        var chosen = new List<Type>();
        var probe = new ProbeProvider(accessor, chosen);
        tenant.ImplementationFactory!(probe);
        user.ImplementationFactory!(probe);

        Assert.Equal([tenantType, userType], chosen);
    }

    /// <summary>Answers the accessor, and records which concrete provider the factory asked for instead of building it.</summary>
    private sealed class ProbeProvider(IHttpContextAccessor accessor, List<Type> chosen) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IHttpContextAccessor))
                return accessor;
            chosen.Add(serviceType);
            return System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(serviceType);
        }
    }
}

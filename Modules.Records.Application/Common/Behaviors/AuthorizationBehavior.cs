using System.Collections.Concurrent;
using System.Reflection;
using MediatR;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common.Behaviors;

/// <summary>
/// Enforces <see cref="RequiresPermissionAttribute"/> and <see cref="DemoOnlyAttribute"/> on requests
/// before any other behavior or the handler runs (issue #125, roadmap 1.3).
/// </summary>
public sealed class AuthorizationBehavior<TRequest, TResponse>(
    ICurrentUserContext currentUser,
    IOptions<DemoModeOptions> demoMode,
    IAgencyModules modules,
    ITenantProvider tenant)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly ConcurrentDictionary<Type, (RequiresPermissionAttribute? Permission, bool DemoOnly)> Rules = new();

    public Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var (required, demoOnly) = Rules.GetOrAdd(typeof(TRequest), static type => (
            type.GetCustomAttribute<RequiresPermissionAttribute>(),
            type.GetCustomAttribute<DemoOnlyAttribute>() is not null));

        if (demoOnly && !demoMode.Value.Enabled)
            throw new UnauthorizedAccessException("Test data can only be generated in the demo.");

        if (required is not null && !currentUser.HasPermission(required.Permission))
        {
            // A module the agency switched off is the agency's choice, not the user's role (roadmap 1.3): say so.
            if (ModuleCatalog.ForPermission(required.Permission) is { Switchable: true } module
                && modules.CauseOf(ActiveAgency(), module) is { } cause)
                throw new ModuleSwitchedOffException(module, cause);
            throw new UnauthorizedAccessException("You don't have permission to do this.");
        }

        return next();
    }

    // No agency (Super, or a request before one is chosen): no module is switched off for it.
    private Guid ActiveAgency()
    {
        try
        {
            return tenant.GetAgencyId();
        }
        catch (InvalidOperationException)
        {
            return Guid.Empty;
        }
    }
}

using System.Collections.Concurrent;
using System.Reflection;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common.Behaviors;

/// <summary>
/// Enforces <see cref="RequiresPermissionAttribute"/> on requests before any other behavior or the handler runs (issue
/// #125, roadmap 1.3), and a signed-in user on one about the person themselves (<see cref="OwnAccountRequestAttribute"/>).
/// An outside system calling with a key (<see cref="IInterfaceCaller"/>, roadmap 1G.0, D25) may send the requests marked
/// <see cref="InterfaceCallerRequestAttribute"/> and no other, whatever else would allow one; nobody else may send those.
/// </summary>
public sealed class AuthorizationBehavior<TRequest, TResponse>(
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    ITenantProvider tenant,
    IInterfaceCaller? systems = null)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly ConcurrentDictionary<Type, RequiresPermissionAttribute?> Rules = new();

    private static readonly bool OwnAccountOnly = typeof(TRequest).IsDefined(typeof(OwnAccountRequestAttribute), inherit: false);

    private static readonly bool ForSystems = typeof(TRequest).IsDefined(typeof(InterfaceCallerRequestAttribute), inherit: false);

    public Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        // First, and both ways: a key does one thing (roadmap 1G.0, D25), and that thing is a key's alone.
        if (ForSystems != (systems?.Call is not null))
            throw new UnauthorizedAccessException(ForSystems
                ? "Only a system calling with its key may do this."
                : "A system's key hands over its connection's messages and does nothing else.");

        var required = Rules.GetOrAdd(typeof(TRequest), static type => type.GetCustomAttribute<RequiresPermissionAttribute>());

        // A module the agency switched off is the agency's choice, not the user's role (roadmap 1.3): the refusal says so.
        if (required is not null && !currentUser.HasPermission(required.Permission))
            throw PermissionRefusal.For(modules, ActiveAgency(), required.Permission);

        if (OwnAccountOnly && !IsSignedIn())
            throw new UnauthorizedAccessException("Sign in first.");

        return next();
    }

    private bool IsSignedIn()
    {
        try
        {
            return tenant.GetUserId() != Guid.Empty;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // No agency (Super, a request before one is chosen, or a claim that cannot be read): no module is switched off for
    // it, and the refusal is the role message.
    private Guid ActiveAgency()
    {
        try
        {
            return tenant.GetAgencyId();
        }
        catch (Exception)
        {
            return Guid.Empty;
        }
    }
}

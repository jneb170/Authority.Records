using System.Collections.Concurrent;
using System.Reflection;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Common.Behaviors;

/// <summary>
/// Refuses a request on existing records (<see cref="ITargetsRecords"/>) unless the scope at which the user holds the
/// request's permission covers every record it names (roadmap 1.3, PR 5, third part), or, for one it names for reading only
/// (<see cref="RecordTarget.ReadSuffices"/>: the incident an arrest or citation is linked to), unless the user can read it.
/// Runs right after
/// <see cref="AuthorizationBehavior{TRequest, TResponse}"/>, which has already refused a user who does not hold the permission
/// at all, so the handler does no work for a record beyond the user's reach.
/// </summary>
/// <remarks>
/// A permission held agency-wide (every role stored before scopes, and most default grants) needs no lookup: the behavior
/// opens no context and the request runs exactly as before. One held at unit or division scope opens a context to learn
/// whether the agency organises access by unit (<c>OrganizationScope</c>), and reads no record while it does not. Otherwise
/// each record is read through the query filters in a
/// short-lived context (<see cref="IApplicationDbContextFactory"/>, as a Blazor circuit's scope outlives a request): one the
/// user cannot see is "not found", one beyond their scope is refused (<see cref="RecordScopeCheck"/>).
/// </remarks>
public sealed class RecordScopeBehavior<TRequest, TResponse>(
    ICurrentUserContext currentUser,
    IApplicationDbContextFactory contexts)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly ConcurrentDictionary<Type, string?> PermissionOf = new();

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is not ITargetsRecords targeting
            || PermissionOf.GetOrAdd(typeof(TRequest), static type => type.GetCustomAttribute<RequiresPermissionAttribute>()?.Permission) is not { } permission
            || currentUser.ScopeOf(permission) is null or PermissionScope.Agency)
            return await next();

        using (var lease = contexts.Create())
            await RecordScopeCheck.EnsureCoversAsync(lease.Context, permission, targeting.Targets, cancellationToken);
        return await next();
    }
}

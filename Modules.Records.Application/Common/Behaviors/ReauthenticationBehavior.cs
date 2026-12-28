using System.Reflection;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Privileged;

namespace Modules.Records.Application.Common.Behaviors;

/// <summary>
/// Asks for the password again before a privileged function (roadmap 1.5 PR 7b, D19; CJIS IA-11, AC-6(1)): a request that carries
/// <see cref="PrivilegedFunctionAttribute"/>, or says it is one by what it names (<see cref="ISometimesPrivileged"/>), is refused with
/// <see cref="Exceptions.ReauthenticationRequiredException"/> unless <see cref="PrivilegedFunctionCheck"/> finds a recent password check.
/// </summary>
/// <remarks>
/// Straight after <see cref="AuthorizationBehavior{TRequest,TResponse}"/>, so somebody without the permission is refused and not asked,
/// and before everything that reads the request, so a refused one has done nothing. Inside
/// <see cref="AuditBehavior{TRequest,TResponse}"/>, so the refusal has its row.
/// </remarks>
public sealed class ReauthenticationBehavior<TRequest, TResponse>(PrivilegedFunctionCheck check, ICurrentUserContext currentUser)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly bool Always = typeof(TRequest).IsDefined(typeof(PrivilegedFunctionAttribute), inherit: false);

    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken) =>
        Always || request is ISometimesPrivileged { IsPrivileged: true } named && MayMake(named)
            ? check.RunAsync(() => next(), cancellationToken)
            : next();

    private bool MayMake(ISometimesPrivileged request) =>
        request.HandlerAlsoRequires is not { } permission || currentUser.HasPermission(permission);
}

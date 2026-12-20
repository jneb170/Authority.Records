using System.Reflection;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Common.Actions;

/// <summary>
/// Asks a lifecycle command whether it would go through now (1.25 PR 10), by running its own handler's checks
/// (<see cref="ITransitionCheck{TRequest}"/>) on a handler and database context of its own, which is never saved. The
/// command's permission is checked first, as <c>AuditBehavior</c>'s neighbour <c>AuthorizationBehavior</c> checks it, and
/// then its scope against the records the command names, as <c>RecordScopeBehavior</c> checks it (roadmap 1.3, PR 5).
/// Nothing else of the pipeline runs: there is no change to audit, and a reason the command needs is the caller's to
/// type later, so the request carries a placeholder (<see cref="PlaceholderReason"/>).
/// </summary>
internal static class TransitionChecks
{
    /// <summary>The reason a void or reopen is checked with: the answer is whether it would go through with one.</summary>
    public const string PlaceholderReason = "Asked whether this action is allowed.";

    /// <summary>Asks a command without an answer (<see cref="IRequest"/>).</summary>
    public static Task<RecordActionDto> CheckAsync<TRequest>(
        IServiceProvider services, ICurrentUserContext currentUser, TRequest request, CancellationToken cancellationToken)
        where TRequest : IRequest =>
        RunAsync(services, services.GetRequiredService<IRequestHandler<TRequest>>(), currentUser, request, cancellationToken);

    /// <summary>Asks a command that answers with a value (<see cref="IRequest{TResponse}"/>, a submit's review id).</summary>
    public static Task<RecordActionDto> CheckAsync<TRequest, TResponse>(
        IServiceProvider services, ICurrentUserContext currentUser, TRequest request, CancellationToken cancellationToken)
        where TRequest : IRequest<TResponse> =>
        RunAsync(services, services.GetRequiredService<IRequestHandler<TRequest, TResponse>>(), currentUser, request, cancellationToken);

    /// <summary>
    /// Whether the caller may write a supplement on the incident now (post-MVP item 3): <c>CreateNarrativeCommand</c> for a
    /// supplement, asked as it would be sent but for its title and text, which are the caller's to type.
    /// </summary>
    public static Task<RecordActionDto> CheckSupplementAsync(
        IServiceProvider services, ICurrentUserContext currentUser, Guid incidentId, CancellationToken cancellationToken) =>
        CheckAsync<Narratives.Commands.CreateNarrative.CreateNarrativeCommand, long>(
            services, currentUser,
            new Narratives.Commands.CreateNarrative.CreateNarrativeCommand(
                NarrativeOwnerTypes.Incident, incidentId, PlaceholderReason, PlaceholderReason, AsSupplement: true),
            cancellationToken);

    /// <param name="handler">The command's handler: transient, so it, and the database context it was given, are this check's own.</param>
    private static async Task<RecordActionDto> RunAsync<TRequest>(
        IServiceProvider services, object handler, ICurrentUserContext currentUser, TRequest request, CancellationToken cancellationToken)
    {
        var required = typeof(TRequest).GetCustomAttribute<RequiresPermissionAttribute>();
        if (required is not null && !currentUser.HasPermission(required.Permission))
            return RecordActionDto.No("forbidden", "You don't have permission to do this.");

        var check = handler as ITransitionCheck<TRequest>
                    ?? throw new InvalidOperationException($"The handler of {typeof(TRequest).Name} cannot be asked whether it would go through.");
        try
        {
            // The permission's scope against each record the command names, as the pipeline checks it (1.3 PR 5).
            if (required is not null && request is ITargetsRecords targeting
                && currentUser.ScopeOf(required.Permission) is not (null or PermissionScope.Agency))
            {
                using var lease = services.GetRequiredService<IApplicationDbContextFactory>().Create();
                await RecordScopeCheck.EnsureCoversAsync(lease.Context, required.Permission, targeting.Targets, cancellationToken);
            }
            await check.CheckAsync(request, cancellationToken);
            return RecordActionDto.Yes;
        }
        catch (Exception exception) when (Refusal(exception) is { } refused)
        {
            return refused;
        }
    }

    /// <summary>
    /// The refusal a command's exception stands for, with the code the HTTP API would answer it with
    /// (<c>ApiProblems.ForException</c>); null for anything that is not a refusal, which is not swallowed.
    /// </summary>
    public static RecordActionDto? Refusal(Exception exception) => exception switch
    {
        UnauthorizedAccessException denied => RecordActionDto.No("forbidden",
            RequestExceptionClassifier.IsOurs(denied) ? denied.Message : "You don't have permission to do this."),
        AggregateDomainException many => RecordActionDto.No(many.Code, string.Join(" ", many.Errors.Select(e => e.Message))),
        DomainException domain => RecordActionDto.No(domain.Code, domain.Message),
        ValidationException validation => RecordActionDto.No("validation",
            string.Join(" ", validation.Errors.Select(e => e.ErrorMessage).Distinct())),
        InvalidOperationException invalid when RequestExceptionClassifier.IsOurs(invalid) && !RequestExceptionClassifier.IsNotFound(invalid.Message) =>
            RecordActionDto.No("refused", invalid.Message),
        _ => null,
    };
}

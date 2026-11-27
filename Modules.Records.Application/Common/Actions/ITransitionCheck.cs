namespace Modules.Records.Application.Common.Actions;

/// <summary>
/// A lifecycle command's handler, asked whether its transition would go through now (1.25 PR 10): it runs every check
/// the command makes, in its order, and the transition on the record it loaded, but saves nothing. The record's allowed
/// actions are its answers, so a screen is never offered what the command then refuses. The handler's context is its
/// own and is never saved, so what the transition changed on the loaded record goes nowhere.
/// </summary>
internal interface ITransitionCheck<in TRequest>
{
    /// <summary>Throws the refusal the command would answer with; returns when it would go through.</summary>
    Task CheckAsync(TRequest request, CancellationToken cancellationToken);
}

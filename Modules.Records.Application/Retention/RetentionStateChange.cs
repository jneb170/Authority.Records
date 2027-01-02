using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Application.Retention;

/// <summary>
/// What a change of the agency's state means for its records schedule (roadmap 1.20R, D6; the owner's ruling of 9 December 2026 for
/// evidence, applied here). Leaving a state takes its floors away, and coming to one that tells offenses apart more finely puts some in a lesser
/// band: either could let records go the same day, so it takes <c>retention.approve</c>, and for 30 days the former state's schedule stays and
/// an offense is as grave as the graver of the two states has it. An agency that keeps every record changes its state as before: it lets
/// nothing go, and starting to waits 30 days by itself.
/// </summary>
internal static class RetentionStateChange
{
    /// <summary>Why the change is refused to someone without <c>retention.approve</c>.</summary>
    public const string Refusal =
        $"The agency's records schedule lets some records go, so changing its state needs the {Permissions.RetentionApprove} permission as well: the state decides how long records must be kept.";

    /// <summary>
    /// Whether any rule the agency stored, or one that waits, is not <c>Keep</c>: as stored, not as used, since the state it is in may be what
    /// keeps the records.
    /// </summary>
    public static bool LetsRecordsGo(AgencySettings settings) => RetentionRuleSet.All.Any(set =>
        !RetentionRuleSet.KeepsEverything(set.FromSetting(settings.StoredValue(set.Key)))
        || !RetentionRuleSet.KeepsEverything(set.FromSetting(settings.Waiting(set.Key)?.Value)));

    /// <summary>
    /// Writes the <see cref="ConfigurationKeys.RetentionFormerStates"/> to store when an agency whose schedule lets records go moves to
    /// <paramref name="to"/>, for the caller to save with the state itself.
    /// </summary>
    public static Task KeepAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId, AgencySettings settings, StateProfile to, bool imported,
        CancellationToken cancellationToken) =>
        FormerState.KeepAsync(db, jurisdictionId, agencyId, userId, ConfigurationKeys.RetentionFormerStates,
            FormerState.After(settings.RetentionFormerStates, settings, leftHasRules: true, to), imported, cancellationToken);
}

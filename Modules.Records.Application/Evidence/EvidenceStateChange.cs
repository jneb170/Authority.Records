using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Evidence;

/// <summary>
/// What a change of the agency's state means for the evidence it holds (roadmap 1.11, D27; owner, 9 December 2026). Leaving a state is
/// the widest loosening there is, since the state's floors go with it, so it takes <c>evidence.manage</c> and the former state's evidence
/// rules stay for 30 days. An agency that holds no evidence changes its state as before: nothing it holds is loosened.
/// </summary>
internal static class EvidenceStateChange
{
    /// <summary>Why the change is refused to someone without <c>evidence.manage</c>.</summary>
    public const string Refusal =
        $"The agency holds evidence, so changing its state needs the {Permissions.EvidenceManage} permission as well: the state decides how long evidence is kept.";

    /// <summary>Whether the agency has custody of any item, wherever it is.</summary>
    public static Task<bool> HoldsEvidenceAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        db.EvidenceItems.AsNoTracking().AnyAsync(i => i.AgencyId == agencyId && i.Status != EvidenceStatus.Disposed, cancellationToken);

    /// <summary>
    /// The <see cref="ConfigurationKeys.EvidenceFormerStates"/> to store when an agency that holds evidence moves to
    /// <paramref name="to"/>: the state it leaves, where that has evidence rules, and the ones it left before whose time has not run out.
    /// </summary>
    public static string? FormerStatesAfter(AgencySettings settings, StateProfile to)
    {
        var former = settings.FormerStates.Where(s => s.Code != settings.State.Code && s.Code != to.Code);
        if (settings.State.HasEvidenceRules)
            former = former.Append(new FormerState(settings.State.Code, settings.ReadAtUtc + SettingWaits.Wait));
        return FormerState.Write(former);
    }

    /// <summary>Writes <see cref="FormerStatesAfter"/>, for the caller to save with the state itself.</summary>
    public static async Task KeepAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId, AgencySettings settings, StateProfile to, bool imported,
        CancellationToken cancellationToken)
    {
        var rows = await db.AgencyConfigurations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.EvidenceFormerStates)
            .OrderBy(c => c.IsDeleted)
            .ToListAsync(cancellationToken);
        SettingWaits.Put(db, jurisdictionId, agencyId, userId, ConfigurationKeys.EvidenceFormerStates, FormerStatesAfter(settings, to), rows, imported);
    }
}

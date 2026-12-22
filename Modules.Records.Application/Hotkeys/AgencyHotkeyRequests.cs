using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Hotkeys;

// The agency's own shortcuts (roadmap 3.11, D15): what its people use unless they choose their own (HotkeyRequests). An
// action the agency chose nothing for has its region's keys, else the product's.

/// <summary>The four shortcuts of the agency the user works in, as its Keyboard shortcuts page shows them; none for a user who works in none.</summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Reference)]
public sealed record GetAgencyHotkeysQuery : IRequest<IReadOnlyList<AgencyHotkeyDto>>;

/// <param name="Action">One of <see cref="HotkeyActions"/>.</param>
/// <param name="InUse">The keys the agency's people press.</param>
/// <param name="Inherited">What the agency has without a choice of its own, and what a reset goes back to.</param>
/// <param name="Source">Whose <paramref name="InUse"/> is: the agency's, its region's or the product's.</param>
/// <param name="Locked">The region locked its keys, so the agency cannot choose its own.</param>
/// <param name="OwnKept">The agency's own keys while the lock keeps them out of use: they return when it is lifted. Null when it has none.</param>
public sealed record AgencyHotkeyDto(string Action, string InUse, string Inherited, SettingSource Source, bool Locked, string? OwnKept = null);

public sealed class GetAgencyHotkeysHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetAgencyHotkeysQuery, IReadOnlyList<AgencyHotkeyDto>>
{
    public async Task<IReadOnlyList<AgencyHotkeyDto>> Handle(GetAgencyHotkeysQuery request, CancellationToken cancellationToken)
    {
        if (tenant.GetAgencyId() is var agencyId && agencyId == Guid.Empty)
            return [];

        var settings = await MySettings.ReadAsync(db, agencyId, cancellationToken);
        return
        [
            .. AgencyShortcuts.All.Select(s =>
            {
                var inUse = settings.InUse(s.Setting);
                return new AgencyHotkeyDto(s.Action, inUse.Value!, settings.Inherited(s.Setting).Value!, inUse.Source, settings.IsLocked(s.Setting),
                    settings.OwnLockedOut(s.Setting));
            }),
        ];
    }
}

/// <summary>
/// Sets all four of the agency's shortcuts at once: none, or keys the region or the product already gives, are no choice of
/// the agency's, which then follows its region. Keys it already has as its own stay its own, also when its region gives the same. Refused for a shortcut the region locked, for keys that are not a shortcut
/// or that the browser keeps, and for keys two of the four would share.
/// </summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record UpdateAgencyHotkeysCommand(string? New, string? Modify, string? Save, string? Release) : IRequest
{
    internal string? For(string action) => action switch
    {
        HotkeyActions.New => New,
        HotkeyActions.Modify => Modify,
        HotkeyActions.Save => Save,
        HotkeyActions.Release => Release,
        _ => null,
    };
}

public sealed class UpdateAgencyHotkeysHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<UpdateAgencyHotkeysCommand>
{
    public async Task Handle(UpdateAgencyHotkeysCommand request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Select an active agency before changing its shortcuts.");

        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var mine = MySettings.Over(settings);
        var choices = AgencyShortcuts.All.Select(s => Choose(s.Action, s.Setting, request.For(s.Action), settings, mine)).ToList();

        var failures = choices.Where(c => c.Refusal is not null).Select(c => new ValidationFailure(Property(c.Action), c.Refusal)).ToList();
        foreach (var choice in choices.Where(c => c.Changes))
            if (AgencyShortcuts.Shared(choice.Key, choice.InUse, key => choices.Single(c => c.Key == key).InUse) is { } shared)
                failures.Add(new ValidationFailure(Property(choice.Action), shared));
        if (failures.Count > 0)
            throw new ValidationException(failures);

        var changed = choices.Where(c => c.Changes).ToList();
        if (changed.Count == 0)
            return;

        // A reset row is deleted and still holds its place in the unique index, so it is restored, as every setting's is.
        var keys = changed.Select(c => c.Key).ToList();
        var rows = await db.AgencyConfigurations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .ToListAsync(cancellationToken);
        foreach (var choice in changed)
        {
            var row = rows.FirstOrDefault(r => r.Key == choice.Key);
            if (choice.Own is null)
                row?.SoftDelete(tenant.GetUserId());
            else if (row is null)
                db.AgencyConfigurations.Add(new AgencyConfiguration(tenant.GetJurisdictionId(), agencyId, choice.Key, choice.Own));
            else
                row.RestoreWith(choice.Own, tenant.GetUserId());
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <param name="Own">The agency's own keys after the change; null when it has none.</param>
    /// <param name="InUse">The keys its people press after the change.</param>
    private sealed record Choice(string Action, string Key, string? Own, string InUse, bool Changes, string? Refusal = null);

    private static Choice Choose(string action, SettingDefinition setting, string? asked, AgencySettings settings, MySettings mine)
    {
        var stored = settings.Row(setting)?.Value;
        var inherited = mine.Inherited(setting).Value!;
        var wanted = string.IsNullOrWhiteSpace(asked) ? null
            : stored is not null && HotkeyRules.Same(asked, stored) ? stored
            : HotkeyRules.Same(asked, inherited) ? null
            : setting.Canonical(asked);
        var kept = stored is null ? wanted is null : wanted is not null && HotkeyRules.Same(stored, wanted);

        // Under a lock the agency's own keys are kept, not in use, until the lock is lifted (D7): nothing here takes them away.
        if (mine.IsLocked(setting))
            return new Choice(action, setting.Key, stored, inherited, Changes: false,
                wanted is null || kept ? null : SettingWrites.LockRefusal(setting, inherited));
        if (kept)
            return new Choice(action, setting.Key, stored, stored ?? inherited, Changes: false);
        return new Choice(action, setting.Key, wanted, wanted ?? inherited, Changes: true,
            wanted is null ? null
            : wanted.Length > ConfigurationKeys.MaxValueLength ? "That is too long to be a shortcut."
            : HotkeyRules.Problem(wanted));
    }

    private static string Property(string action) => action switch
    {
        HotkeyActions.New => nameof(UpdateAgencyHotkeysCommand.New),
        HotkeyActions.Modify => nameof(UpdateAgencyHotkeysCommand.Modify),
        HotkeyActions.Save => nameof(UpdateAgencyHotkeysCommand.Save),
        _ => nameof(UpdateAgencyHotkeysCommand.Release),
    };
}

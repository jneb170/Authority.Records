using System.Linq.Expressions;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Hotkeys;

// Per-user keyboard shortcuts (roadmap 5.3). Since roadmap 3.11 PR 9a a user's own are settings of theirs, kept, judged and
// changed with their others (Configurations/Mine); the two requests here are the older route's (/me/hotkeys), which answers for
// one more release, for a page opened before it. Whose shortcuts and which agency are the session's: no request names a user.

/// <summary>
/// The signed-in user's shortcuts: the agency's, the user's own (null where they have none), and what applies to them.
/// Takes nothing; no user is named.
/// </summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetMyHotkeysQuery : IRequest<MyHotkeysDto>;

/// <param name="Agency">The shortcuts without the user's own: the agency's, its region's or the product's.</param>
/// <param name="Overrides">The user's own shortcuts, in use or not; null for an action they have none for.</param>
/// <param name="Effective">What applies to the user: their own, unless a lock or another action's keys put it aside.</param>
/// <param name="CanSave">False for the shared demo account, which keeps no shortcuts of its own (roadmap 3.11, D27).</param>
public sealed record MyHotkeysDto(ClientHotkeysDto Agency, MyHotkeyOverridesDto Overrides, ClientHotkeysDto Effective, bool CanSave);

public sealed record MyHotkeyOverridesDto(string? New, string? Modify, string? Save, string? Release);

/// <summary>
/// Sets all four of the user's own shortcuts at once: a value overrides the agency's for this user, null or blank goes
/// back to the agency's. Refused (a validation error on the field) for something that is not a shortcut, one the browser
/// keeps for itself, one that two of the user's four shortcuts would share, or one the region or the agency has locked.
/// </summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Change)]
public sealed record SetMyHotkeysCommand(string? New, string? Modify, string? Save, string? Release) : IRequest<MyHotkeysDto>;

public sealed class SetMyHotkeysValidator : AbstractValidator<SetMyHotkeysCommand>
{
    public SetMyHotkeysValidator()
    {
        Rule(c => c.New, nameof(SetMyHotkeysCommand.New));
        Rule(c => c.Modify, nameof(SetMyHotkeysCommand.Modify));
        Rule(c => c.Save, nameof(SetMyHotkeysCommand.Save));
        Rule(c => c.Release, nameof(SetMyHotkeysCommand.Release));
    }

    private void Rule(Expression<Func<SetMyHotkeysCommand, string?>> property, string name) =>
        RuleFor(property)
            .Custom((value, context) =>
            {
                if (string.IsNullOrWhiteSpace(value))
                    return;
                var problem = value.Length > 40 ? "That is too long to be a shortcut." : HotkeyRules.Problem(value);
                if (problem is not null)
                    context.AddFailure(name, problem);
            });
}

public static class MyHotkeysReader
{
    /// <summary>The shortcuts that apply to the signed-in user, over their agency's settings, which the caller has read already.</summary>
    internal static async Task<ClientHotkeysDto> InUseAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles, AgencySettings settings,
        CancellationToken ct) =>
        InUse(await MySettings.ReadMineAsync(db, tenant, currentUser, roles, ct, settings));

    internal static MyHotkeysDto Describe(MySettings mine, ICurrentUserContext currentUser)
    {
        string? Own(string key) => mine.Own(SettingsCatalog.Get(key));
        return new MyHotkeysDto(
            Agency: Each(key => mine.WithoutOwn(SettingsCatalog.Get(key)).Value!),
            Overrides: new MyHotkeyOverridesDto(
                Own(ConfigurationKeys.HotkeyNew), Own(ConfigurationKeys.HotkeyModify), Own(ConfigurationKeys.HotkeySave), Own(ConfigurationKeys.HotkeyRelease)),
            Effective: InUse(mine),
            CanSave: !currentUser.IsSharedDemoAccount);
    }

    private static ClientHotkeysDto InUse(MySettings mine) => Each(key => mine.Effective(key)!);

    private static ClientHotkeysDto Each(Func<string, string> keys) => new(
        keys(ConfigurationKeys.HotkeyNew), keys(ConfigurationKeys.HotkeyModify), keys(ConfigurationKeys.HotkeySave), keys(ConfigurationKeys.HotkeyRelease));
}

public sealed class GetMyHotkeysHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles)
    : IRequestHandler<GetMyHotkeysQuery, MyHotkeysDto>
{
    public async Task<MyHotkeysDto> Handle(GetMyHotkeysQuery request, CancellationToken cancellationToken) =>
        MyHotkeysReader.Describe(await MySettings.ReadMineAsync(db, tenant, currentUser, roles, cancellationToken), currentUser);
}

public sealed class SetMyHotkeysHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles)
    : IRequestHandler<SetMyHotkeysCommand, MyHotkeysDto>
{
    public async Task<MyHotkeysDto> Handle(SetMyHotkeysCommand request, CancellationToken cancellationToken)
    {
        (string Field, MySettingChange Change)[] all =
        [
            (nameof(request.New), new(ConfigurationKeys.HotkeyNew, request.New)),
            (nameof(request.Modify), new(ConfigurationKeys.HotkeyModify, request.Modify)),
            (nameof(request.Save), new(ConfigurationKeys.HotkeySave, request.Save)),
            (nameof(request.Release), new(ConfigurationKeys.HotkeyRelease, request.Release)),
        ];
        return MyHotkeysReader.Describe(
            await OwnSettings.ChangeAsync(db, tenant, currentUser, roles, [.. all.Select(a => a.Change)], i => all[i].Field, cancellationToken),
            currentUser);
    }
}

using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Mine;

// What a person chose for themselves (roadmap 3.11, D25 to D29): the theme and density used on a device where they have
// chosen nothing, their keyboard shortcuts, the screen they start on, and the columns and starting filter of each record list. Whose settings is the session's to say: no request names a user.

/// <summary>The signed-in person's settings: what is in use for each and the layer it came from. Takes nothing; no user is named.</summary>
[OwnAccountRequest("a person's own theme, density, shortcuts, starting screen and lists, the same whichever agency they work in or if they work in none")]
[Audited(AuditKind.Reference)]
public sealed record GetMySettingsQuery : IRequest<MySettingsDto>;

/// <param name="CanSave">
/// False for the shared demo account, which keeps nothing of its own (D27): a choice stays in the browser it was made in.
/// </param>
/// <param name="Settings">Every setting a person may hold, set or not.</param>
public sealed record MySettingsDto(bool CanSave, IReadOnlyList<MySettingDto> Settings);

/// <param name="Value">The value in use for the person.</param>
/// <param name="Source">The layer it came from: <see cref="SettingSource.User"/> when it is their own.</param>
/// <param name="LockedBy">The layer whose lock stops a value of their own, or null when they may choose.</param>
/// <param name="OwnValue">Their own value as it is kept, in use or not; null when they have none.</param>
/// <param name="InheritedValue">What they have without one of their own, which taking theirs away goes back to.</param>
/// <param name="InheritedSource">The layer that value comes from.</param>
/// <param name="KeysTakenBy">
/// For a shortcut of their own that is not used in the agency they are working in: the key of the setting whose action already
/// has its keys there (D25). That action's keys are the agency's, or the person's own where two of theirs came to have the same: one
/// chosen while a lock kept the other out of use, or each on another device at the same moment. Null for any other setting.
/// </param>
public sealed record MySettingDto(
    string Key, string? Value, SettingSource Source, SettingSource? LockedBy, string? OwnValue, string? InheritedValue,
    SettingSource InheritedSource, string? KeysTakenBy);

/// <summary>
/// Sets the settings it names and leaves the person's others as they are, so a change made on one device never takes back
/// one made on another since. A null or blank value takes their own away.
/// </summary>
[OwnAccountRequest("a person's own theme, density, shortcuts, starting screen and lists, the same whichever agency they work in or if they work in none")]
[Audited(AuditKind.Change)]
public sealed record SetMySettingsCommand(IReadOnlyList<MySettingChange> Settings) : IRequest<MySettingsDto>;

public sealed record MySettingChange(string Key, string? Value);

public sealed class SetMySettingsValidator : AbstractValidator<SetMySettingsCommand>
{
    public SetMySettingsValidator()
    {
        RuleFor(c => c.Settings)
            .NotEmpty().WithMessage("Name at least one setting to change.")
            .Must(all => all is null || all.All(s => s is not null)).WithMessage("Each change needs a setting's key.")
            .Must(all => all is null || all.Where(s => s is not null).Select(s => s.Key).Distinct(StringComparer.Ordinal).Count() == all.Count(s => s is not null))
            .WithMessage("Name each setting once.");

        RuleForEach(c => c.Settings).Where(s => s is not null).ChildRules(setting =>
        {
            setting.RuleFor(s => s.Key)
                .Must(key => OwnSetting(key) is not null)
                .WithMessage((_, key) => KeyRefusal(key));
            setting.RuleFor(s => s.Value)
                .Custom((value, context) =>
                {
                    if (!string.IsNullOrWhiteSpace(value) && OwnSetting(context.InstanceToValidate.Key)?.Validate(value) is { } problem)
                        context.AddFailure(problem);
                });
        });
    }

    private static SettingDefinition? OwnSetting(string? key) =>
        SettingsCatalog.Find(key) is { } definition && SettingLayerRules.HeldByUser(definition) ? definition : null;

    private static string KeyRefusal(string? key) =>
        SettingsCatalog.Find(key) is not { } definition ? $"{key} is not a setting."
        : $"{definition.Title} is not a person's own to set.";
}

public sealed class GetMySettingsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles)
    : IRequestHandler<GetMySettingsQuery, MySettingsDto>
{
    public async Task<MySettingsDto> Handle(GetMySettingsQuery request, CancellationToken cancellationToken) =>
        Describe(await MySettings.ReadMineAsync(db, tenant, currentUser, roles, cancellationToken), currentUser);

    internal static MySettingsDto Describe(MySettings mine, ICurrentUserContext currentUser) => new(
        CanSave: !currentUser.IsSharedDemoAccount,
        [
            .. SettingsCatalog.All.Where(SettingLayerRules.HeldByUser).Select(d =>
            {
                var (inUse, inherited) = (mine.InUse(d), mine.WithoutOwn(d));
                return new MySettingDto(
                    d.Key, inUse.Value, inUse.Source, mine.LockedBy(d), mine.Own(d), inherited.Value, inherited.Source, mine.KeysTakenBy(d)?.Key);
            }),
        ]);
}

public sealed class SetMySettingsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles)
    : IRequestHandler<SetMySettingsCommand, MySettingsDto>
{
    public async Task<MySettingsDto> Handle(SetMySettingsCommand request, CancellationToken cancellationToken) =>
        GetMySettingsHandler.Describe(
            await OwnSettings.ChangeAsync(
                db, tenant, currentUser, roles, request.Settings,
                i => $"{nameof(SetMySettingsCommand.Settings)}[{i}].{nameof(MySettingChange.Value)}", cancellationToken),
            currentUser);
}

using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Mine;

// What a person chose for themselves (roadmap 3.11, D25 to D29): the theme and density used on a device where they have
// chosen nothing. Whose settings is the session's to say: no request names a user.

/// <summary>The signed-in person's settings: what is in use for each and the layer it came from. Takes nothing; no user is named.</summary>
[OwnAccountRequest("a person's own theme and density, the same whichever agency they work in or if they work in none")]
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
public sealed record MySettingDto(string Key, string? Value, SettingSource Source, SettingSource? LockedBy);

/// <summary>
/// Sets the settings it names and leaves the person's others as they are, so a change made on one device never takes back
/// one made on another since. A null or blank value takes their own away.
/// </summary>
[OwnAccountRequest("a person's own theme and density, the same whichever agency they work in or if they work in none")]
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
        : SettingLayerRules.OwnKeptElsewhere.Contains(definition.Key) ? $"{definition.Title} is changed with your other shortcuts, on My shortcuts."
        : $"{definition.Title} is not a person's own to set.";
}

public sealed class GetMySettingsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<GetMySettingsQuery, MySettingsDto>
{
    public async Task<MySettingsDto> Handle(GetMySettingsQuery request, CancellationToken cancellationToken) =>
        Describe(await MySettings.ReadMineAsync(db, tenant, cancellationToken), currentUser);

    internal static MySettingsDto Describe(MySettings mine, ICurrentUserContext currentUser) => new(
        CanSave: !currentUser.IsSharedDemoAccount,
        [
            .. SettingsCatalog.All.Where(SettingLayerRules.HeldByUser).Select(d =>
            {
                var inUse = mine.InUse(d);
                return new MySettingDto(d.Key, inUse.Value, inUse.Source, mine.LockedBy(d));
            }),
        ]);
}

public sealed class SetMySettingsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<SetMySettingsCommand, MySettingsDto>
{
    public async Task<MySettingsDto> Handle(SetMySettingsCommand request, CancellationToken cancellationToken)
    {
        SharedDemoAccount.RefuseOwnSettings(currentUser);

        var me = tenant.GetUserId();
        var region = MySettings.RegionOf(tenant);
        var mine = await MySettings.ReadMineAsync(db, tenant, cancellationToken);
        var rows = await MySettings.OwnRows(db, region, me).ToListAsync(cancellationToken);
        var before = rows.ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal);
        var changed = new Dictionary<string, object>(StringComparer.Ordinal);
        var wanted = new Dictionary<string, string?>(StringComparer.Ordinal);
        var now = DateTime.UtcNow;
        foreach (var change in request.Settings)
        {
            var definition = SettingsCatalog.Get(change.Key);
            // What the person would have anyway is no choice of their own, as for a shortcut equal to the agency's (D36).
            var to = string.IsNullOrWhiteSpace(change.Value) ? null : definition.Canonical(change.Value);
            if (definition.SameValue(to, mine.WithoutOwn(definition).Value))
                to = null;
            wanted[definition.Key] = to;

            var row = rows.FirstOrDefault(r => r.Key == definition.Key);
            if (string.Equals(row?.Value, to, StringComparison.Ordinal))
                continue;
            changed[definition.Title] = new { From = row?.Value, To = to };
            if (row is null)
                db.UserSettings.Add(new UserSetting(region ?? Guid.Empty, me, definition.Key, to!, now));
            else if (to is null)
                db.UserSettings.Remove(row);
            else
                row.Change(to, now);
        }

        if (changed.Count > 0)
        {
            // A preference of the person's own, in the trail as a shortcut is (D28). Somebody working in no agency gives the row
            // neither agency nor region, so it is not shown to every agency of the region as one of its own.
            var (jurisdictionId, agencyId, _) = AuditActor.Of(tenant);
            db.AuditLogReadModels.Add(AuditLogReadModel.Create(
                id: Guid.NewGuid(),
                eventId: Guid.NewGuid(),
                eventType: "UserSettingsChanged",
                severity: "Information",
                occurredOnUtc: now,
                jurisdictionId: jurisdictionId,
                aggregateId: me,
                aggregateVersion: 0,
                recordType: SetMyHotkeysHandler.RecordType,
                actionType: "Updated",
                userId: me,
                message: $"Own settings changed: {string.Join(", ", changed.Keys)}.",
                payload: JsonSerializer.Serialize(new { Changed = changed }),
                agencyId: agencyId));
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // The same person saved from another device at the same moment (the unique key, or a row changed or removed).
                // Theirs came first: when it says the same, there is nothing left to do, and when it says otherwise this one
                // is refused, to be made again. With nothing changed since the read, the database failed for another reason.
                var stored = await MySettings.OwnRows(db, region, me).AsNoTracking()
                    .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
                if (wanted.Any(w => stored.GetValueOrDefault(w.Key) != w.Value))
                {
                    if (wanted.Any(w => stored.GetValueOrDefault(w.Key) != before.GetValueOrDefault(w.Key)))
                        throw new RecordVersionConflictException("setting of yours");
                    throw;
                }
            }
        }

        return GetMySettingsHandler.Describe(await MySettings.ReadMineAsync(db, tenant, cancellationToken), currentUser);
    }
}

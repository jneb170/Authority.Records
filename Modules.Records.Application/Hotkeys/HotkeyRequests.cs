using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using System.Text.Json;

namespace Modules.Records.Application.Hotkeys;

// Per-user keyboard shortcuts (roadmap 5.3). The agency's shortcuts (its own, or its region's, roadmap 3.11)
// are the defaults; a user may set their own for any of the four actions and reset it to the agency's. Whose
// shortcuts and which agency are the session's: no request names a user.

/// <summary>
/// The signed-in user's shortcuts: the agency's, the user's own overrides (null where they use the agency's), and what
/// applies to them. Takes nothing; no user is named.
/// </summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetMyHotkeysQuery : IRequest<MyHotkeysDto>;

/// <param name="Agency">The agency's shortcuts (the defaults a reset goes back to).</param>
/// <param name="Overrides">The user's own shortcuts; null for an action they have not changed.</param>
/// <param name="Effective">What applies to the user: their override, else the agency's.</param>
/// <param name="CanSave">False for the shared demo account, which keeps no shortcuts of its own (roadmap 3.11, D27).</param>
public sealed record MyHotkeysDto(ClientHotkeysDto Agency, MyHotkeyOverridesDto Overrides, ClientHotkeysDto Effective, bool CanSave);

public sealed record MyHotkeyOverridesDto(string? New, string? Modify, string? Save, string? Release);

/// <summary>
/// Sets all four of the user's own shortcuts at once: a value overrides the agency's for this user, null or blank goes
/// back to the agency's. Refused (a validation error on the field) for something that is not a shortcut, one the browser
/// keeps for itself, or one that two of the user's four shortcuts would share.
/// </summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Change)]
public sealed record SetMyHotkeysCommand(string? New, string? Modify, string? Save, string? Release) : IRequest<MyHotkeysDto>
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

public sealed class SetMyHotkeysValidator : AbstractValidator<SetMyHotkeysCommand>
{
    public SetMyHotkeysValidator()
    {
        Rule(c => c.New, nameof(SetMyHotkeysCommand.New));
        Rule(c => c.Modify, nameof(SetMyHotkeysCommand.Modify));
        Rule(c => c.Save, nameof(SetMyHotkeysCommand.Save));
        Rule(c => c.Release, nameof(SetMyHotkeysCommand.Release));
    }

    private void Rule(System.Linq.Expressions.Expression<Func<SetMyHotkeysCommand, string?>> property, string name) =>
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
    /// <param name="settings">The agency's settings where the caller has read them already; null reads them.</param>
    internal static async Task<MyHotkeysDto> ReadAsync(
        IApplicationDbContext db, ITenantProvider tenant, CancellationToken ct, AgencySettings? settings = null)
    {
        var agency = settings is null ? await AgencyAsync(db, tenant, ct) : Agency(MySettings.Over(settings));
        var me = tenant.GetUserId();
        var rows = me == Guid.Empty
            ? []
            : await db.UserHotkeyOverrides.AsNoTracking()
                .Where(o => o.UserId == me && o.AgencyId == tenant.GetAgencyId())
                .ToListAsync(ct);
        return Build(agency, rows.ToDictionary(r => r.Action, r => r.Binding, StringComparer.Ordinal));
    }

    public static MyHotkeysDto Build(ClientHotkeysDto agency, IReadOnlyDictionary<string, string> overrides)
    {
        string? Mine(string action) => overrides.TryGetValue(action, out var b) ? b : null;
        var mine = new MyHotkeyOverridesDto(Mine(HotkeyActions.New), Mine(HotkeyActions.Modify), Mine(HotkeyActions.Save), Mine(HotkeyActions.Release));
        // Whether the account may keep any is the request's to say (GetMyHotkeysHandler).
        return new MyHotkeysDto(agency, mine, Apply(agency, mine), CanSave: true);
    }

    public static ClientHotkeysDto Apply(ClientHotkeysDto agency, MyHotkeyOverridesDto mine) =>
        new(mine.New ?? agency.New, mine.Modify ?? agency.Modify, mine.Save ?? agency.Save, mine.Release ?? agency.Release);

    /// <summary>The shortcuts before any of the user's own: the chain down to the agency (roadmap 3.11, D20).</summary>
    internal static async Task<ClientHotkeysDto> AgencyAsync(IApplicationDbContext db, ITenantProvider tenant, CancellationToken ct) =>
        Agency(await MySettings.ReadAsync(db, tenant.GetAgencyId(), ct));

    private static ClientHotkeysDto Agency(MySettings settings) => new(
        settings.Effective(ConfigurationKeys.HotkeyNew)!,
        settings.Effective(ConfigurationKeys.HotkeyModify)!,
        settings.Effective(ConfigurationKeys.HotkeySave)!,
        settings.Effective(ConfigurationKeys.HotkeyRelease)!);
}

public sealed class GetMyHotkeysHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<GetMyHotkeysQuery, MyHotkeysDto>
{
    public async Task<MyHotkeysDto> Handle(GetMyHotkeysQuery request, CancellationToken cancellationToken) =>
        await MyHotkeysReader.ReadAsync(db, tenant, cancellationToken) with { CanSave = !currentUser.IsSharedDemoAccount };
}

public sealed class SetMyHotkeysHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<SetMyHotkeysCommand, MyHotkeysDto>
{
    /// <summary>The audit row's <c>RecordType</c>: a user's own preference, not a record.</summary>
    public const string RecordType = "UserPreference";

    public async Task<MyHotkeysDto> Handle(SetMyHotkeysCommand request, CancellationToken cancellationToken)
    {
        SharedDemoAccount.RefuseOwnSettings(currentUser);
        var me = tenant.GetUserId();
        if (me == Guid.Empty)
            throw new InvalidOperationException("Sign in to change your shortcuts.");
        var agencyId = tenant.GetAgencyId();
        var agency = await MyHotkeysReader.AgencyAsync(db, tenant, cancellationToken);

        // What the user asks for, normalised; a value equal to the agency's is no override at all.
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var action in HotkeyActions.All)
        {
            var value = HotkeyRules.Normalize(request.For(action));
            if (value is not null && !HotkeyRules.Same(value, Agency(agency, action)))
                wanted[action] = value;
        }

        var mine = MyHotkeysReader.Build(agency, wanted);
        RefuseSharedKeys(request, mine.Effective);

        var rows = await db.UserHotkeyOverrides.Where(o => o.UserId == me && o.AgencyId == agencyId).ToListAsync(cancellationToken);
        var changed = new Dictionary<string, object>();
        var now = DateTime.UtcNow;
        foreach (var action in HotkeyActions.All)
        {
            var row = rows.FirstOrDefault(r => r.Action == action);
            wanted.TryGetValue(action, out var to);
            if (string.Equals(row?.Binding, to, StringComparison.Ordinal))
                continue;
            changed[HotkeyRules.Label(action)] = new { From = row?.Binding, To = to };
            if (row is null)
                db.UserHotkeyOverrides.Add(new UserHotkeyOverride(tenant.GetJurisdictionId(), agencyId, me, action, to!, now));
            else if (to is null)
                db.UserHotkeyOverrides.Remove(row);
            else
                row.Rebind(to, now);
        }

        if (changed.Count > 0)
        {
            // A preference of the user's own, in the trail as other setting changes are: who, when, and each shortcut from and to.
            db.AuditLogReadModels.Add(AuditLogReadModel.Create(
                id: Guid.NewGuid(),
                eventId: Guid.NewGuid(),
                eventType: "UserHotkeysChanged",
                severity: "Information",
                occurredOnUtc: now,
                jurisdictionId: tenant.GetJurisdictionId(),
                aggregateId: me,
                aggregateVersion: 0,
                recordType: RecordType,
                actionType: "Updated",
                userId: me,
                message: $"Own keyboard shortcuts changed: {string.Join(", ", changed.Keys)}.",
                payload: JsonSerializer.Serialize(new { Changed = changed }),
                agencyId: agencyId));
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // The same user saved from another tab at the same moment (the unique key, or a row already removed): theirs
                // came first, so answer with what is stored now rather than failing. Anything else is a failure.
                var stored = await MyHotkeysReader.ReadAsync(db, tenant, cancellationToken);
                if (stored.Overrides != mine.Overrides)
                    throw;
                return stored;
            }
        }

        return mine;
    }

    private static string Agency(ClientHotkeysDto agency, string action) => action switch
    {
        HotkeyActions.New => agency.New,
        HotkeyActions.Modify => agency.Modify,
        HotkeyActions.Save => agency.Save,
        _ => agency.Release,
    };

    private static string For(ClientHotkeysDto keys, string action) => Agency(keys, action);

    private static void RefuseSharedKeys(SetMyHotkeysCommand request, ClientHotkeysDto effective)
    {
        var failures = new List<FluentValidation.Results.ValidationFailure>();
        var actions = HotkeyActions.All;
        for (var i = 0; i < actions.Count; i++)
        {
            // Only the shortcuts the user is changing are refused; an agency pair that already shares a key is the agency's to fix.
            if (string.IsNullOrWhiteSpace(request.For(actions[i])))
                continue;
            for (var j = 0; j < actions.Count; j++)
            {
                if (i == j)
                    continue;
                var keyI = For(effective, actions[i]);
                var keyJ = For(effective, actions[j]);
                if (!HotkeyRules.Same(keyI, keyJ))
                    continue;
                failures.Add(new FluentValidation.Results.ValidationFailure(
                    ActionProperty(actions[i]), $"{keyI} is already used for {HotkeyRules.Label(actions[j])}. Choose another shortcut."));
                break;
            }
        }

        if (failures.Count > 0)
            throw new ValidationException(failures);
    }

    private static string ActionProperty(string action) => action switch
    {
        HotkeyActions.New => nameof(SetMyHotkeysCommand.New),
        HotkeyActions.Modify => nameof(SetMyHotkeysCommand.Modify),
        HotkeyActions.Save => nameof(SetMyHotkeysCommand.Save),
        _ => nameof(SetMyHotkeysCommand.Release),
    };
}

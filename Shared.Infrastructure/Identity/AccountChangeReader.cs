using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;

namespace Shared.Infrastructure.Identity;

/// <summary>The <c>ActionType</c> of an <see cref="AuditCategories.Account"/> row (roadmap 1.4, D14).</summary>
public static class AccountActions
{
    public const string AccountCreated = "AccountCreated";
    public const string AccountChanged = "AccountChanged";
    public const string AccountDeleted = "AccountDeleted";
    public const string PasswordChanged = "PasswordChanged";
    public const string PasswordChangeFailed = "PasswordChangeFailed";
    public const string RoleGranted = "RoleGranted";
    public const string RoleRevoked = "RoleRevoked";
    /// <summary>A dated role's last day set nearer (roadmap 1.3R, R11); one given is a <see cref="RoleGranted"/>, one stopped a <see cref="RoleRevoked"/>.</summary>
    public const string RoleEnded = "RoleEnded";
    public const string RoleChanged = "RoleChanged";
    public const string ClaimChanged = "ClaimChanged";
    public const string AuthenticatorChanged = "AuthenticatorChanged";
    public const string AgencyMembershipChanged = "AgencyMembershipChanged";
    /// <summary>Somebody marked an agency's own personnel or not, or no longer (roadmap 1.3R, R27).</summary>
    public const string AffiliationChanged = "AffiliationChanged";
    public const string AgencyChanged = "AgencyChanged";
    public const string JurisdictionChanged = "JurisdictionChanged";
    public const string InstallationNoticeChanged = "InstallationNoticeChanged";
}

/// <summary>
/// Describes what one save to <c>AuthDbContext</c> changes, as <see cref="AuditCategories.Account"/> rows (roadmap 1.4,
/// D14), for <see cref="AccountAuditInterceptor"/>. Run before the save, so the original values and the memberships
/// the change replaces can still be read.
/// </summary>
/// <remarks>
/// <para>
/// <b>What changed.</b> A modified row is compared with its original values. A user saved by
/// <c>UserStore.UpdateAsync</c> was attached rather than loaded and has every column marked, so when nothing but the
/// concurrency stamp differs from the original, the row read back from the database is the original.
/// </para>
/// <para>
/// <b>What is written.</b> Column names always; values only when they are not secret. The password hash, the security
/// stamp and every token's value are named and never written. An e-mail address or phone number is written as its token
/// under the identifier key, a user name as its token under the user-name key (1.4 PR 5b), and other text is scrubbed as
/// typed text.
/// </para>
/// <para>
/// <b>Sign-in.</b> While <see cref="AuditingSignInManager.IsSigningIn"/>, what a sign-in writes to the account itself is
/// skipped, because its sign-in rows record it: the failed-attempt count, a lockout, the security and concurrency
/// stamps, a password re-hashed in a newer format, and a recovery code redeemed. The same changes made by anyone else
/// (an administrator's unlock) are recorded.
/// </para>
/// <para>
/// <b>Attribution (D19).</b> A row about an account is written once for each agency the account belongs to, before or
/// after the change, so a membership removed in the same save still tells the agency it left. An account that is Super
/// before and after belongs to no agency and is written once with neither, as its sign-ins are. A row about an agency
/// goes to that agency, a row about a jurisdiction to each of its agencies, and a row about a role definition, or about
/// anything with no agency, once with neither. A role given for dates (roadmap 1.3R PR 5b) goes to the agency it is given in alone, as
/// does what an agency says of a person (PR 5c).
/// </para>
/// </remarks>
internal sealed class AccountChangeReader(
    DbContext context,
    IAuditIdentifierTokenizer tokenizer,
    (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) actor,
    IAuditOrigin origin,
    Guid? correlationId)
{
    internal const string AspNetUserStore = "[AspNetUserStore]";
    internal const string AuthenticatorKeyToken = "AuthenticatorKey";
    internal const string RecoveryCodesToken = "RecoveryCodes";

    /// <summary>
    /// Columns that every save moves, that repeat another column, or that no save writes (roadmap 1.5: the last authenticator
    /// code used, which the sign-in rows describe, and when the password was last compared with the banned list): never a
    /// change of their own, and in no row.
    /// </summary>
    private static readonly HashSet<string> Noise =
    [
        "ConcurrencyStamp", "NormalizedUserName", "NormalizedEmail", "NormalizedName", nameof(ApplicationUser.LastAuthenticatorStep),
        nameof(ApplicationUser.PasswordListCheckedUtc), nameof(ApplicationUser.PasswordListVersion),
    ];

    /// <summary>
    /// What a sign-in writes to the account itself, which its sign-in rows already record. <c>PasswordChangedUtc</c> among them: a
    /// sign-in sets it only where it was empty, to its own time, for the password's age to count from.
    /// </summary>
    internal static readonly IReadOnlySet<string> SignInColumns = new HashSet<string>
    {
        "AccessFailedCount", "LockoutEnd", "SecurityStamp", "ConcurrencyStamp", "PasswordHash", nameof(ApplicationUser.PasswordChangedUtc),
    };

    /// <summary>Named, never written.</summary>
    private static readonly HashSet<string> Secrets = ["PasswordHash", "SecurityStamp"];

    private enum TargetKind { None, User, Agency, Jurisdiction }

    private sealed record ColumnChange(string Name, object? From, object? To);

    private sealed record Change(
        string Action,
        string Message,
        IReadOnlyList<AuditSubject> Subjects,
        TargetKind Target,
        string? TargetId,
        string Payload,
        string Outcome = AuditOutcomes.Succeeded,
        string Severity = "Information",
        IReadOnlyList<Guid>? AlsoTell = null);

    private readonly Guid _correlationId = correlationId ?? Guid.NewGuid();

    /// <summary>An account's own agency's jurisdiction, from the account, for an agency the agencies table does not hold.</summary>
    private readonly Dictionary<Guid, Guid> _ownAgencyJurisdictions = [];
    private readonly DateTime _now = TruncatedNow();

    public async Task<IReadOnlyList<AuditAccessEntry>> ReadAsync(CancellationToken cancellationToken)
    {
        context.ChangeTracker.DetectChanges();
        var entries = WithoutReplacedRows(context.ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            // The audit trail's own keys and chain heads (roadmap 1.4 PR 5) are not accounts: the integrity services
            // record what they do as Integrity rows, and a row for each head they move would never stop.
            .Where(e => e.Entity is not Audit.Integrity.IAuditIntegrityRecord)
            // Nor is the field key ring (roadmap 1.6 D13 (c), 1G.0 PR 2): its keys are made by the server, never by a person,
            // and each is named in the application log when it is made, rotated or replaced.
            .Where(e => e.Entity is not Security.FieldKey)
            // A signed-in session (roadmap 1.5) is not an account change: the sign-in rows describe it.
            .Where(e => e.Entity is not UserSession)
            // Nor is a court order's journal (roadmap 1.20, D29): an audit row would keep, beside it, that rows went and when (D25).
            .Where(e => e.Entity is not CourtOrderRegister.CourtOrderJournalEntry)
            // Nor is a visit to the demo (roadmap 0.1): its visitor's address must reach nobody who reads the demo agency's log.
            .Where(e => e.Entity is not DemoVisits.RecordedDemoVisit)
            .ToList());
        if (entries.Count == 0)
            return [];

        var signingIn = AuditingSignInManager.IsSigningIn;
        var changes = new List<Change>();

        // Everything but the user rows first, so a user row whose only change is its security stamp can tell whether
        // the stamp moved for another change in this save (a role, a token, a login) or on its own.
        var roleNames = await RoleNamesAsync(entries, cancellationToken);
        var agencies = await AgenciesAsync(entries.Select(e => e.Entity switch
        {
            ApplicationUserAgency m => (Guid?)m.AgencyId,
            RoleAssignment a => a.AgencyId,
            UserAgencyAttributes a => a.AgencyId,
            _ => null,
        }).OfType<Guid>(), cancellationToken);

        foreach (var entry in entries.Where(e => e.Entity is not ApplicationUser))
        {
            if (await DescribeAsync(entry, signingIn, roleNames, agencies, cancellationToken) is { } change)
                changes.Add(change);
        }

        // A role assigned for dates says who by its subjects, not its target: it goes to one agency only.
        var usersWithOtherChanges = changes.Where(c => c.Target == TargetKind.User).Select(c => c.TargetId!)
            .Concat(entries.Select(e => e.Entity).OfType<RoleAssignment>().Select(a => a.UserId))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var entry in entries.Where(e => e.Entity is ApplicationUser))
            changes.AddRange(await DescribeUserAsync(entry, signingIn, usersWithOtherChanges, cancellationToken));

        return changes.Count == 0 ? [] : await AttributeAsync(changes, cancellationToken);
    }

    /// <summary>The row for a password change, reset or addition that Identity refused, so no save recorded it.</summary>
    public async Task<IReadOnlyList<AuditAccessEntry>> RefusedPasswordAsync(
        ApplicationUser user, string step, IdentityResult result, CancellationToken cancellationToken)
    {
        var codes = result.Errors.Select(e => string.IsNullOrEmpty(e.Code) ? "Unspecified" : e.Code).Distinct().ToList();
        var verb = step switch
        {
            AuditingUserManager.PasswordSteps.Reset => "Password reset refused",
            AuditingUserManager.PasswordSteps.Added => "Password not set",
            _ => "Password change refused",
        };
        var payload = new JsonObject
        {
            ["Step"] = step,
            ["Errors"] = new JsonArray(codes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
        }.ToJsonString();
        var outcome = codes.Contains(nameof(IdentityErrorDescriber.ConcurrencyFailure)) ? AuditOutcomes.Conflict
            : codes.Any(c => c is "DemoAccount" or "OutsideAgency") ? AuditOutcomes.Denied
            : AuditOutcomes.Rejected;
        var change = new Change(AccountActions.PasswordChangeFailed, $"{verb} ({string.Join(", ", codes)}).",
            [UserSubject(user.Id)], TargetKind.User, user.Id, payload, outcome, "Warning");
        return await AttributeAsync([change], cancellationToken);
    }

    /// <summary>The row for a change that could not be described: still recorded, with no detail and no agency.</summary>
    public static AuditAccessEntry Undescribed(
        (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) actor, IAuditOrigin origin, Guid? correlationId) => new()
    {
        Category = AuditCategories.Account,
        ActionType = AccountActions.AccountChanged,
        EventType = AccountActions.AccountChanged,
        Outcome = AuditOutcomes.Succeeded,
        Severity = "Warning",
        OccurredOnUtc = TruncatedNow(),
        // With no detail there is no account to attribute it to, so it goes to the actor's agency (D19).
        JurisdictionId = actor.AgencyId is null ? null : actor.JurisdictionId,
        AgencyId = actor.AgencyId,
        UserId = actor.UserId,
        Source = origin.Source,
        ClientAddress = origin.ClientAddress,
        SessionId = origin.SessionId,
        CorrelationId = correlationId ?? Guid.NewGuid(),
        Message = "An account change was saved, but it could not be described.",
        Payload = """{"Undescribed":true}""",
    };

    // ------------------------------------------------------------------
    // Users
    // ------------------------------------------------------------------

    private async Task<IReadOnlyList<Change>> DescribeUserAsync(
        EntityEntry entry, bool signingIn, ISet<string> usersWithOtherChanges, CancellationToken cancellationToken)
    {
        var user = (ApplicationUser)entry.Entity;
        IReadOnlyList<AuditSubject> subject = [UserSubject(user.Id)];

        switch (entry.State)
        {
            case EntityState.Added:
                return [new Change(AccountActions.AccountCreated, "Account created.", subject, TargetKind.User, user.Id,
                    FieldsPayload(entry, p => p.CurrentValue, passwordSet: user.PasswordHash is not null))];
            case EntityState.Deleted:
            {
                // The database removes its roles, claims and tokens with it, so the row names the roles it held.
                var payload = JsonNode.Parse(FieldsPayload(entry, p => p.OriginalValue, passwordSet: null))!.AsObject();
                payload["Roles"] = new JsonArray((await RolesOfAsync(user.Id, cancellationToken)).Select(r => (JsonNode?)JsonValue.Create(r)).ToArray());
                return [new Change(AccountActions.AccountDeleted, "Account deleted.", subject, TargetKind.User, user.Id,
                    payload.ToJsonString(), Severity: "Warning")];
            }
        }

        var changed = await ChangedAsync(entry, cancellationToken);
        if (signingIn)
            changed.RemoveAll(c => SignInColumns.Contains(c.Name));
        if (changed.Count == 0)
            return [];

        var result = new List<Change>();
        if (changed.Find(c => c.Name == nameof(ApplicationUser.PasswordHash)) is { } password)
        {
            var message = AuditingUserManager.PasswordStep switch
            {
                AuditingUserManager.PasswordSteps.Changed => "Password changed, with the current password.",
                AuditingUserManager.PasswordSteps.Reset => "Password reset.",
                AuditingUserManager.PasswordSteps.Added => "Password set.",
                AuditingUserManager.PasswordSteps.Rehashed => "Password re-hashed in a newer format; the password did not change.",
                _ => password.From is null ? "Password set." : password.To is null ? "Password removed." : "Password changed.",
            };
            result.Add(new Change(AccountActions.PasswordChanged, message, subject, TargetKind.User, user.Id,
                new JsonObject { ["Step"] = AuditingUserManager.PasswordStep }.ToJsonString()));
        }

        if (changed.Find(c => c.Name == nameof(ApplicationUser.TwoFactorEnabled)) is { } twoFactor)
        {
            result.Add(new Change(AccountActions.AuthenticatorChanged,
                Equals(twoFactor.To, true) ? "Second factor turned on." : "Second factor turned off.",
                subject, TargetKind.User, user.Id, DiffPayload([twoFactor])));
        }

        var rest = changed.Where(c => c.Name is not (nameof(ApplicationUser.PasswordHash) or nameof(ApplicationUser.TwoFactorEnabled))).ToList();

        // When the user's own password changed is that change's, as the stamp is (roadmap 1.5 PR 6b): never a row of its own
        // beside the password's.
        if (result.Count > 0)
            rest.RemoveAll(c => c.Name == nameof(ApplicationUser.PasswordChangedUtc));

        // The stamp moves with a password, a second factor, a login or an e-mail change; it is that change's, not one of
        // its own. On its own it is an administrator ending the user's other sessions, and is recorded as that.
        if (rest is [{ Name: nameof(ApplicationUser.SecurityStamp) }] && (result.Count > 0 || usersWithOtherChanges.Contains(user.Id)))
            rest.Clear();

        if (rest.Count > 0)
        {
            // The stamp beside another column is that column's (a deactivation rotates it): the message names the change.
            var named = rest.Count > 1 ? rest.Where(c => c.Name != nameof(ApplicationUser.SecurityStamp)).ToList() : rest;
            // A move between agencies is told to both, whatever else the account is (D19).
            IReadOnlyList<Guid>? alsoTell = rest.Find(c => c.Name == nameof(ApplicationUser.AgencyId)) is { } moved
                ? new[] { moved.From, moved.To }.OfType<Guid>().ToList()
                : null;
            result.Add(new Change(AccountActions.AccountChanged, AccountMessage(named, withNewPassword: result.Exists(c => c.Action == AccountActions.PasswordChanged)), subject,
                TargetKind.User, user.Id, DiffPayload(rest),
                AlsoTell: alsoTell));
        }

        return result;
    }

    /// <param name="withNewPassword">The same save set a new password (the forced change done, rather than cleared).</param>
    private static string AccountMessage(IReadOnlyList<ColumnChange> changed, bool withNewPassword = false)
    {
        var names = changed.Select(c => c.Name).ToList();
        if (names is [nameof(ApplicationUser.IsActive)])
            return Equals(changed[0].To, false) ? "Account deactivated." : "Account reactivated.";

        if (names.Contains(nameof(ApplicationUser.LockoutEnd))
            && names.All(n => n is nameof(ApplicationUser.LockoutEnd) or nameof(ApplicationUser.AccessFailedCount)))
        {
            var until = changed.First(c => c.Name == nameof(ApplicationUser.LockoutEnd)).To as DateTimeOffset?;
            return until is { } end && end > DateTimeOffset.UtcNow
                ? $"Account locked until {end.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC."
                : "Account unlocked.";
        }

        if (names is [nameof(ApplicationUser.AccessFailedCount)])
            return "Account's failed sign-in count reset.";

        // Roadmap 1.5 (D14): a forced password change set (with its reason) or done, the only row for it.
        if (changed.FirstOrDefault(c => c.Name == nameof(ApplicationUser.PasswordChangeRequired)) is { } forced
            && names.All(n => n is nameof(ApplicationUser.PasswordChangeRequired) or nameof(ApplicationUser.TemporaryPasswordExpiresUtc)
                or nameof(ApplicationUser.PasswordChangedUtc)))
        {
            return forced.To switch
            {
                PasswordChangeReasons.Listed => "A new password is required: a sign-in found the password on the list of common or leaked ones (Listed).",
                PasswordChangeReasons.Expired => "A new password is required: a sign-in found the password older than the agency allows (Expired).",
                string { Length: > 0 } reason => $"A new password is required at the next sign-in ({reason}).",
                _ when withNewPassword => "The required password change is done.",
                _ => "The required password change was cleared without a new password.",
            };
        }

        if (names is [nameof(ApplicationUser.TemporaryPasswordExpiresUtc)])
        {
            var until = changed[0].To as DateTime?;
            return until is { } end
                ? $"Temporary password now expires at {end.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC."
                : "Temporary password's expiry removed.";
        }

        if (names is [nameof(ApplicationUser.SecurityStamp)])
            return "Account's security stamp renewed, which signs its other sessions out.";

        return $"Account changed: {string.Join(", ", names)}.";
    }

    // ------------------------------------------------------------------
    // Everything else
    // ------------------------------------------------------------------

    private async Task<Change?> DescribeAsync(
        EntityEntry entry,
        bool signingIn,
        IReadOnlyDictionary<string, string> roleNames,
        IReadOnlyDictionary<Guid, (string Code, Guid JurisdictionId)> agencies,
        CancellationToken cancellationToken)
    {
        var verb = entry.State switch { EntityState.Added => "added", EntityState.Deleted => "removed", _ => "changed" };
        switch (entry.Entity)
        {
            case IdentityUserRole<string> role:
            {
                var name = roleNames.GetValueOrDefault(role.RoleId, role.RoleId);
                var granted = entry.State == EntityState.Added;
                return new Change(granted ? AccountActions.RoleGranted : AccountActions.RoleRevoked,
                    $"Role {name} {(granted ? "granted" : "revoked")}.", [UserSubject(role.UserId)], TargetKind.User, role.UserId,
                    Serialize([("Role", name)]), Severity: name == RoleNames.Super ? "Warning" : "Information");
            }

            case IdentityUserClaim<string> claim:
                return new Change(AccountActions.ClaimChanged, $"Claim {Text(claim.ClaimType)} {verb}.", [UserSubject(claim.UserId)],
                    TargetKind.User, claim.UserId, Serialize([("ClaimType", claim.ClaimType), ("ClaimValue", claim.ClaimValue)]));

            case IdentityUserToken<string> token:
            {
                var store = token.LoginProvider == AspNetUserStore;
                // A recovery code redeemed while signing in rewrites the list; the sign-in row says a code was used.
                if (signingIn && store && token.Name == RecoveryCodesToken && entry.State == EntityState.Modified)
                    return null;

                var removed = entry.State == EntityState.Deleted;
                var (action, message) = (store, token.Name) switch
                {
                    (true, AuthenticatorKeyToken) => (AccountActions.AuthenticatorChanged, removed ? "Authenticator key removed." : "Authenticator key set."),
                    (true, RecoveryCodesToken) => (AccountActions.AuthenticatorChanged, removed ? "Recovery codes removed." : "Recovery codes replaced."),
                    _ => (AccountActions.AccountChanged, $"Token {token.LoginProvider}/{token.Name} {(removed ? "removed" : "set")}."),
                };
                // A token's value is a secret: only which token it was.
                return new Change(action, message, [UserSubject(token.UserId)], TargetKind.User, token.UserId,
                    JsonSerializer.Serialize(new { token.LoginProvider, token.Name }));
            }

            case IdentityUserLogin<string> login:
                return new Change(AccountActions.AccountChanged,
                    $"External sign-in {login.LoginProvider} {(entry.State == EntityState.Deleted ? "unlinked" : "linked")}.",
                    [UserSubject(login.UserId)], TargetKind.User, login.UserId, JsonSerializer.Serialize(new { login.LoginProvider }));

            case ApplicationUserAgency membership:
            {
                var code = agencies.TryGetValue(membership.AgencyId, out var agency) ? Text(agency.Code) : membership.AgencyId.ToString();
                return new Change(AccountActions.AgencyMembershipChanged,
                    entry.State == EntityState.Deleted ? $"Removed from agency {code}." : $"Added to agency {code}.",
                    [UserSubject(membership.UserId), AuditSubject.ById(AuditSubjects.Agency, membership.AgencyId)],
                    TargetKind.User, membership.UserId, Serialize([("AgencyId", membership.AgencyId)]),
                    AlsoTell: [membership.AgencyId]);
            }

            case RoleAssignment assignment:
                return Describe(entry, assignment, agencies);

            case UserAgencyAttributes attributes:
                return Describe(entry, attributes, agencies);

            case Agency agency:
                return await DescribeRecordAsync(entry, AccountActions.AgencyChanged, $"Agency {Text(agency.Code)}",
                    AuditSubject.ById(AuditSubjects.Agency, agency.Id), TargetKind.Agency, agency.Id.ToString(), cancellationToken);

            case Jurisdiction jurisdiction:
                return await DescribeRecordAsync(entry, AccountActions.JurisdictionChanged, $"Jurisdiction {Text(jurisdiction.Code)}",
                    AuditSubject.ById(AuditSubjects.Jurisdiction, jurisdiction.Id), TargetKind.Jurisdiction, jurisdiction.Id.ToString(), cancellationToken);

            // For every agency, so its row is no one agency's: Super's log holds it.
            case InstallationNotice:
                return await DescribeRecordAsync(entry, AccountActions.InstallationNoticeChanged, "Installation notice", subject: null,
                    TargetKind.None, null, cancellationToken);

            case IdentityRole role:
                return await DescribeRecordAsync(entry, AccountActions.RoleChanged, $"Role {role.Name}", subject: null,
                    TargetKind.None, null, cancellationToken);

            case IdentityRoleClaim<string> roleClaim:
                return new Change(AccountActions.RoleChanged,
                    $"Role {roleNames.GetValueOrDefault(roleClaim.RoleId, roleClaim.RoleId)}: claim {Text(roleClaim.ClaimType)} {verb}.",
                    [], TargetKind.None, null, Serialize([("ClaimType", roleClaim.ClaimType), ("ClaimValue", roleClaim.ClaimValue)]));

            default:
                // Fails closed: a table added to the accounts model later is recorded by name until it is described.
                return new Change(AccountActions.AccountChanged, $"{entry.Metadata.ClrType.Name} {verb}.", [], TargetKind.None, null, "{}");
        }
    }

    /// <summary>
    /// A role given for dates, its last day set nearer, or stopped (roadmap 1.3R, R24): the role by its key and the agency's name
    /// for it, the dates, and the restricted access the request confirmed. For the assignment's own agency only: what somebody
    /// holds in one agency is not another's to read.
    /// </summary>
    private Change Describe(EntityEntry entry, RoleAssignment assignment, IReadOnlyDictionary<Guid, (string Code, Guid JurisdictionId)> agencies)
    {
        var role = assignment.Note?.RoleName is { Length: > 0 } name && name != assignment.RoleKey
            ? $"{assignment.RoleKey} (\"{Text(name)}\")"
            : assignment.RoleKey;
        var days = assignment.EndsOn is { } last
            ? $"from {assignment.StartsOn:yyyy-MM-dd} to {last:yyyy-MM-dd}"
            : $"from {assignment.StartsOn:yyyy-MM-dd}, with no last day";
        var confirmed = assignment.Note?.Confirmed is { Count: > 0 } access ? $" Confirmed: {string.Join(", ", access)}." : "";
        var code = agencies.TryGetValue(assignment.AgencyId, out var agency) ? Text(agency.Code) : assignment.AgencyId.ToString();
        bool Set(string column) => entry.Property(column) is { IsModified: true, CurrentValue: not null };
        var (action, message) = entry.State switch
        {
            EntityState.Added => (AccountActions.RoleGranted, $"Role {role} given in agency {code} {days}.{confirmed}"),
            // Nothing deletes one: should anything, the row says so.
            EntityState.Deleted => (AccountActions.RoleRevoked, $"Role {role} in agency {code}: its assignment {days} was deleted."),
            _ when Set(nameof(RoleAssignment.CancelledAtUtc)) =>
                (AccountActions.RoleRevoked, $"Role {role} in agency {code}, {days}, cancelled."),
            _ when Set(nameof(RoleAssignment.RevokedAtUtc)) =>
                (AccountActions.RoleRevoked, $"Role {role} in agency {code} revoked, from {assignment.StartsOn:yyyy-MM-dd}."),
            _ => (AccountActions.RoleEnded, $"Role {role} in agency {code} now ends {assignment.EndsOn:yyyy-MM-dd}."),
        };
        return new Change(action, message, [UserSubject(assignment.UserId), AuditSubject.ById(AuditSubjects.Agency, assignment.AgencyId)],
            TargetKind.None, null,
            Serialize([
                ("AssignmentId", assignment.Id), ("AgencyId", assignment.AgencyId), ("Role", assignment.RoleKey),
                ("StartsOn", assignment.StartsOn), ("EndsOn", assignment.EndsOn),
                ("EndedBefore", entry.State == EntityState.Modified ? entry.Property(nameof(RoleAssignment.EndsOn)).OriginalValue : null),
                ("Confirmed", assignment.Note?.Confirmed),
            ]),
            AlsoTell: [assignment.AgencyId]);
    }

    /// <summary>
    /// Somebody marked agency or non-agency personnel, or no longer marked (roadmap 1.3R, R27), with what they were marked before. For
    /// that agency only: what it says of its people is not another's to read.
    /// </summary>
    private Change? Describe(EntityEntry entry, UserAgencyAttributes attributes, IReadOnlyDictionary<Guid, (string Code, Guid JurisdictionId)> agencies)
    {
        static string Words(UserAffiliation affiliation) => affiliation == UserAffiliation.Agency ? "agency personnel" : "non-agency personnel";

        var code = agencies.TryGetValue(attributes.AgencyId, out var agency) ? Text(agency.Code) : attributes.AgencyId.ToString();
        UserAffiliation? from = entry.State == EntityState.Added
            ? null
            : (UserAffiliation)entry.Property(nameof(UserAgencyAttributes.Affiliation)).OriginalValue!;
        UserAffiliation? to = entry.State == EntityState.Deleted ? null : attributes.Affiliation;
        if (from == to)
            return null;
        var was = from is { } before ? $" (was {Words(before)})" : "";
        return new Change(AccountActions.AffiliationChanged,
            to is { } now
                ? $"Marked as {Words(now)} in agency {code}{was}."
                : $"No longer marked as agency or non-agency personnel in agency {code}{was}.",
            [UserSubject(attributes.UserId), AuditSubject.ById(AuditSubjects.Agency, attributes.AgencyId)],
            TargetKind.None, null,
            Serialize([("AgencyId", attributes.AgencyId), ("From", from), ("To", to)]),
            AlsoTell: [attributes.AgencyId]);
    }

    /// <summary>An agency, a jurisdiction or a role definition: created, deleted, or which of its columns changed.</summary>
    private async Task<Change?> DescribeRecordAsync(
        EntityEntry entry, string action, string label, AuditSubject? subject, TargetKind target, string? targetId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<AuditSubject> subjects = subject is { } s ? [s] : [];
        switch (entry.State)
        {
            case EntityState.Added:
                return new Change(action, $"{label} created.", subjects, target, targetId, FieldsPayload(entry, p => p.CurrentValue, passwordSet: null));
            case EntityState.Deleted:
                return new Change(action, $"{label} deleted.", subjects, target, targetId, FieldsPayload(entry, p => p.OriginalValue, passwordSet: null),
                    Severity: "Warning");
        }

        var changed = await ChangedAsync(entry, cancellationToken);
        if (changed.Count == 0)
            return null;
        var message = changed is [{ Name: "IsActive" } active]
            ? $"{label} {(Equals(active.To, false) ? "deactivated" : "reactivated")}."
            : $"{label} changed: {string.Join(", ", changed.Select(c => c.Name))}.";
        return new Change(action, message, subjects, target, targetId, DiffPayload(changed));
    }

    // ------------------------------------------------------------------
    // Values
    // ------------------------------------------------------------------

    private static async Task<List<ColumnChange>> ChangedAsync(EntityEntry entry, CancellationToken cancellationToken)
    {
        List<ColumnChange> Diff(Func<PropertyEntry, object?> before) => entry.Properties
            .Where(p => p.IsModified && !Noise.Contains(p.Metadata.Name) && !Equals(before(p), p.CurrentValue))
            .Select(p => new ColumnChange(p.Metadata.Name, before(p), p.CurrentValue))
            .ToList();

        var changed = Diff(p => p.OriginalValue);
        if (changed.Count > 0)
            return changed;

        // Attached rather than loaded (UserStore.UpdateAsync attaches the user and marks every column), so its original
        // values are the ones it was given: the row in the database is what it was.
        var database = await entry.GetDatabaseValuesAsync(cancellationToken);
        return database is null ? [] : Diff(p => database[p.Metadata]);
    }

    private string FieldsPayload(EntityEntry entry, Func<PropertyEntry, object?> value, bool? passwordSet)
    {
        var fields = entry.Properties
            .Where(p => !p.Metadata.IsPrimaryKey() && !Noise.Contains(p.Metadata.Name) && !Secrets.Contains(p.Metadata.Name))
            .Select(p => (p.Metadata.Name, Mask(p.Metadata.Name, value(p))))
            .ToList();
        var payload = JsonNode.Parse(Serialize(fields))!.AsObject();
        if (passwordSet is { } set)
            payload["PasswordSet"] = set;
        return payload.ToJsonString();
    }

    private string DiffPayload(IReadOnlyList<ColumnChange> changed)
    {
        var visible = changed.Where(c => !Secrets.Contains(c.Name)).ToList();
        return new JsonObject
        {
            ["Changed"] = new JsonArray(changed.Select(c => (JsonNode?)JsonValue.Create(c.Name)).ToArray()),
            ["From"] = JsonNode.Parse(Serialize(visible.Select(c => (c.Name, Mask(c.Name, c.From))))),
            ["To"] = JsonNode.Parse(Serialize(visible.Select(c => (c.Name, Mask(c.Name, c.To))))),
        }.ToJsonString();
    }

    /// <summary>
    /// A user name is its token, made with the user-name key (PR 5b) as a name typed at sign-in is, never the identifier
    /// key: the row names the account by its id already, and a user name tokenized with the shared key would let the
    /// investigator's lookup test names, and so the passwords sometimes typed in their place, against the trail. The
    /// criteria serializer already masks an e-mail address and a phone number by their names, and scrubs other text.
    /// </summary>
    private object? Mask(string name, object? value) =>
        name == nameof(ApplicationUser.UserName) && value is string userName
            ? tokenizer.Tokenize(AuditIdentifier.UserName, userName.ToLowerInvariant()) ?? AuditCriteria.Provided
            : value;

    private string Serialize(IEnumerable<(string Name, object? Value)> values) => AuditCriteria.SerializeArguments(values, tokenizer);

    /// <summary>Typed text quoted in a message (an agency's code, a claim's type), scrubbed as the payload's text is.</summary>
    private string Text(string? value) => string.IsNullOrEmpty(value) ? string.Empty : AuditCriteria.ScrubFreeText(value, tokenizer);

    private static AuditSubject UserSubject(string userId) =>
        Guid.TryParse(userId, out var id) ? AuditSubject.ById(AuditSubjects.User, id) : new AuditSubject(AuditSubjects.User, null, null);

    /// <summary>
    /// Leaves out a row removed and added back unchanged in the same save, which is how a service that replaces a
    /// user's agency memberships or roles wholesale saves the ones it keeps: nothing about them changed.
    /// </summary>
    private static List<EntityEntry> WithoutReplacedRows(List<EntityEntry> entries)
    {
        static object? Key(EntityEntry e) => e.Entity switch
        {
            ApplicationUserAgency m => (nameof(ApplicationUserAgency), m.UserId, m.AgencyId.ToString()),
            IdentityUserRole<string> r => (nameof(IdentityUserRole<string>), r.UserId, r.RoleId),
            IdentityUserClaim<string> c => (nameof(IdentityUserClaim<string>), c.UserId, $"{c.ClaimType}\u0001{c.ClaimValue}"),
            _ => null,
        };

        var removed = entries.Where(e => e.State == EntityState.Deleted).Select(Key).OfType<object>().ToHashSet();
        var added = entries.Where(e => e.State == EntityState.Added).Select(Key).OfType<object>().ToHashSet();
        var unchanged = removed.Intersect(added).ToHashSet();
        return unchanged.Count == 0
            ? entries
            : entries.Where(e => e.State is not (EntityState.Added or EntityState.Deleted) || Key(e) is not { } key || !unchanged.Contains(key)).ToList();
    }

    private async Task<IReadOnlyList<string>> RolesOfAsync(string userId, CancellationToken cancellationToken) =>
        await context.Set<IdentityUserRole<string>>().AsNoTracking()
            .Where(ur => ur.UserId == userId)
            .Join(context.Set<IdentityRole>().AsNoTracking(), ur => ur.RoleId, r => r.Id, (_, r) => r.Name ?? r.Id)
            .OrderBy(n => n)
            .ToListAsync(cancellationToken);

    // ------------------------------------------------------------------
    // Lookups
    // ------------------------------------------------------------------

    private async Task<IReadOnlyDictionary<string, string>> RoleNamesAsync(IEnumerable<EntityEntry> entries, CancellationToken cancellationToken)
    {
        var wanted = entries.Select(e => e.Entity switch
        {
            IdentityUserRole<string> r => r.RoleId,
            IdentityRoleClaim<string> c => c.RoleId,
            _ => null,
        }).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (wanted.Count == 0)
            return names;

        foreach (var role in context.ChangeTracker.Entries<IdentityRole>().Select(e => e.Entity).Where(r => wanted.Contains(r.Id)))
            names[role.Id] = role.Name ?? role.Id;

        var missing = wanted.Where(id => !names.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            foreach (var role in await context.Set<IdentityRole>().AsNoTracking()
                         .Where(r => missing.Contains(r.Id)).Select(r => new { r.Id, r.Name }).ToListAsync(cancellationToken))
                names[role.Id] = role.Name ?? role.Id;
        }

        return names;
    }

    private async Task<Dictionary<Guid, (string Code, Guid JurisdictionId)>> AgenciesAsync(
        IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.Where(id => id != Guid.Empty).Distinct().ToList();
        var found = new Dictionary<Guid, (string Code, Guid JurisdictionId)>();
        if (wanted.Count == 0)
            return found;

        foreach (var agency in context.ChangeTracker.Entries<Agency>().Select(e => e.Entity).Where(a => wanted.Contains(a.Id)))
            found[agency.Id] = (agency.Code, agency.JurisdictionId);

        var missing = wanted.Where(id => !found.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            foreach (var agency in await context.Set<Agency>().AsNoTracking()
                         .Where(a => missing.Contains(a.Id)).Select(a => new { a.Id, a.Code, a.JurisdictionId }).ToListAsync(cancellationToken))
                found[agency.Id] = (agency.Code, agency.JurisdictionId);
        }

        return found;
    }

    // ------------------------------------------------------------------
    // Attribution (D19)
    // ------------------------------------------------------------------

    private async Task<IReadOnlyList<AuditAccessEntry>> AttributeAsync(IReadOnlyList<Change> changes, CancellationToken cancellationToken)
    {
        var userAgencies = await UserAgenciesAsync(
            changes.Where(c => c.Target == TargetKind.User).Select(c => c.TargetId!).Distinct(StringComparer.Ordinal).ToList(),
            cancellationToken);
        var jurisdictionAgencies = await JurisdictionAgenciesAsync(
            changes.Where(c => c.Target == TargetKind.Jurisdiction).Select(c => Guid.Parse(c.TargetId!)).Distinct().ToList(),
            cancellationToken);

        var agencyIds = userAgencies.Values.SelectMany(a => a)
            .Concat(jurisdictionAgencies.Values.SelectMany(a => a))
            .Concat(changes.SelectMany(c => c.AlsoTell ?? []))
            .Concat(changes.Where(c => c.Target == TargetKind.Agency).Select(c => Guid.Parse(c.TargetId!)));
        var agencies = await AgenciesAsync(agencyIds, cancellationToken);

        var rows = new List<AuditAccessEntry>();
        foreach (var change in changes)
        {
            IEnumerable<Guid> owners = change.Target switch
            {
                TargetKind.User => userAgencies.GetValueOrDefault(change.TargetId!) ?? [],
                TargetKind.Agency => [Guid.Parse(change.TargetId!)],
                TargetKind.Jurisdiction => jurisdictionAgencies.GetValueOrDefault(Guid.Parse(change.TargetId!)) ?? [],
                _ => [],
            };
            owners = owners.Concat(change.AlsoTell ?? []);
            var attributed = new List<(Guid? Jurisdiction, Guid? Agency)>();
            foreach (var agencyId in owners.Distinct())
            {
                // The agencies table first; for an account's own agency, the account's jurisdiction. An agency with
                // neither is not attributed, since no access row has an agency without its jurisdiction.
                if (agencies.TryGetValue(agencyId, out var known))
                    attributed.Add((known.JurisdictionId, agencyId));
                else if (_ownAgencyJurisdictions.TryGetValue(agencyId, out var own) && own != Guid.Empty)
                    attributed.Add((own, agencyId));
            }
            if (attributed.Count == 0)
                attributed.Add((null, null));

            rows.AddRange(attributed.Select(a => Entry(change, a.Jurisdiction, a.Agency)));
        }

        return rows;
    }

    /// <summary>
    /// Each account's agencies before or after this save: its own agency and its memberships, in the database and in
    /// this save. An account that is Super before and after belongs to none.
    /// </summary>
    private async Task<Dictionary<string, IReadOnlyList<Guid>>> UserAgenciesAsync(IReadOnlyList<string> userIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, IReadOnlyList<Guid>>(StringComparer.Ordinal);
        if (userIds.Count == 0)
            return result;

        var owners = userIds.ToDictionary(id => id, _ => new HashSet<Guid>(), StringComparer.Ordinal);

        var trackedUsers = context.ChangeTracker.Entries<ApplicationUser>().Where(e => owners.ContainsKey(e.Entity.Id)).ToList();
        foreach (var entry in trackedUsers)
        {
            var agency = entry.Property(u => u.AgencyId);
            var jurisdiction = entry.Property(u => u.JurisdictionId);
            owners[entry.Entity.Id].Add(agency.CurrentValue);
            _ownAgencyJurisdictions.TryAdd(agency.CurrentValue, jurisdiction.CurrentValue);
            if (entry.State != EntityState.Added)
            {
                owners[entry.Entity.Id].Add(agency.OriginalValue);
                _ownAgencyJurisdictions.TryAdd(agency.OriginalValue, jurisdiction.OriginalValue);
            }
        }

        var untracked = userIds.Where(id => trackedUsers.TrueForAll(e => e.Entity.Id != id)).ToList();
        if (untracked.Count > 0)
        {
            foreach (var user in await context.Set<ApplicationUser>().AsNoTracking()
                         .Where(u => untracked.Contains(u.Id)).Select(u => new { u.Id, u.AgencyId, u.JurisdictionId }).ToListAsync(cancellationToken))
            {
                owners[user.Id].Add(user.AgencyId);
                _ownAgencyJurisdictions.TryAdd(user.AgencyId, user.JurisdictionId);
            }
        }

        foreach (var membership in await context.Set<ApplicationUserAgency>().AsNoTracking()
                     .Where(m => userIds.Contains(m.UserId)).Select(m => new { m.UserId, m.AgencyId }).ToListAsync(cancellationToken))
            owners[membership.UserId].Add(membership.AgencyId);

        foreach (var membership in context.ChangeTracker.Entries<ApplicationUserAgency>().Select(e => e.Entity).Where(m => owners.ContainsKey(m.UserId)))
            owners[membership.UserId].Add(membership.AgencyId);

        var supers = await SuperThroughoutAsync(userIds, cancellationToken);
        foreach (var (userId, agencies) in owners)
            result[userId] = supers.Contains(userId) ? [] : agencies.Where(a => a != Guid.Empty).ToList();

        return result;
    }

    /// <summary>The accounts that are Super before this save and still are after it.</summary>
    private async Task<HashSet<string>> SuperThroughoutAsync(IReadOnlyList<string> userIds, CancellationToken cancellationToken)
    {
        var superRoleIds = context.ChangeTracker.Entries<IdentityRole>().Select(e => e.Entity)
            .Where(r => r.Name == RoleNames.Super).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var normalized = RoleNames.Super.ToUpperInvariant();
        superRoleIds.UnionWith(await context.Set<IdentityRole>().AsNoTracking()
            .Where(r => r.NormalizedName == normalized).Select(r => r.Id).ToListAsync(cancellationToken));
        if (superRoleIds.Count == 0)
            return [];

        var ids = superRoleIds.ToList();
        var before = (await context.Set<IdentityUserRole<string>>().AsNoTracking()
            .Where(ur => userIds.Contains(ur.UserId) && ids.Contains(ur.RoleId)).Select(ur => ur.UserId)
            .ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);

        foreach (var entry in context.ChangeTracker.Entries<IdentityUserRole<string>>()
                     .Where(e => e.State == EntityState.Deleted && superRoleIds.Contains(e.Entity.RoleId)))
            before.Remove(entry.Entity.UserId);

        return before;
    }

    private async Task<Dictionary<Guid, IReadOnlyList<Guid>>> JurisdictionAgenciesAsync(
        IReadOnlyList<Guid> jurisdictionIds, CancellationToken cancellationToken)
    {
        var result = jurisdictionIds.ToDictionary(id => id, _ => (IReadOnlyList<Guid>)[]);
        if (jurisdictionIds.Count == 0)
            return result;

        var agencies = (await context.Set<Agency>().AsNoTracking()
                .Where(a => jurisdictionIds.Contains(a.JurisdictionId)).Select(a => new { a.Id, a.JurisdictionId }).ToListAsync(cancellationToken))
            .Select(a => (a.Id, a.JurisdictionId))
            .Concat(context.ChangeTracker.Entries<Agency>().Select(e => (e.Entity.Id, e.Entity.JurisdictionId)))
            .Where(a => result.ContainsKey(a.JurisdictionId));

        foreach (var group in agencies.GroupBy(a => a.JurisdictionId))
            result[group.Key] = group.Select(a => a.Id).Distinct().ToList();
        return result;
    }

    private AuditAccessEntry Entry(Change change, Guid? jurisdictionId, Guid? agencyId) => new()
    {
        Category = AuditCategories.Account,
        ActionType = change.Action,
        EventType = change.Action,
        Outcome = change.Outcome,
        Severity = change.Severity,
        OccurredOnUtc = _now,
        JurisdictionId = jurisdictionId,
        AgencyId = agencyId,
        UserId = actor.UserId,
        Source = origin.Source,
        ClientAddress = origin.ClientAddress,
        SessionId = origin.SessionId,
        CorrelationId = _correlationId,
        Subjects = change.Subjects,
        Message = change.Message,
        Payload = change.Payload,
    };

    private static DateTime TruncatedNow()
    {
        var now = DateTime.UtcNow;
        return new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }
}

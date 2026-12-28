using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One agency's version of a role: the permissions its members hold in that agency (roadmap 1.3, migration
/// step 4). A default role the agency has never changed has no row and holds the default bundle from code; a row whose
/// <see cref="Permissions"/> is null has been reset and follows the default again, including permissions later
/// added to it. A row on the legacy basis (<see cref="Basis"/>, 1.3 PR 6, D26) follows the default too, together with what
/// the role held by default before the default role set, so an agency that had data then keeps the access it had.
/// A custom role (<see cref="AgencyRoleKind.Custom"/>, roadmap 1.3R, R1 and R2) is a row the agency made: it always stores
/// its grants and never follows a default. Either kind may carry a name and description of the agency's own and be retired
/// (R4, R5); a retired role grants nothing.
/// </summary>
/// <remarks>
/// The domain stores permission names as data and does not know the catalogue; the application layer checks
/// each name against it, and passes in the role's default so the change can be recorded against the set
/// that was in force.
/// </remarks>
public sealed class AgencyRole : AggregateRoot, IMultiTenant, IAgencyAudited
{
    /// <summary>Separates grants in <see cref="Permissions"/>. Names never contain it.</summary>
    public const char Separator = ' ';

    /// <summary>
    /// Separates a permission from its scope in a grant (roadmap 1.3, PR 5, D24): <c>incident.read@unit</c>. A grant without
    /// one is held at agency scope, so every row stored before scopes keeps meaning what it meant. The application layer
    /// knows the scopes; the domain only keeps one grant per permission.
    /// </summary>
    public const char ScopeSeparator = '@';

    /// <summary>The longest stored permission list; every permission in the catalogue fits several times over.</summary>
    public const int PermissionsMaxLength = 4000;

    /// <summary>
    /// The basis of a role kept on what it held before the default role set (roadmap 1.3 PR 6, D26): it holds its legacy
    /// set (frozen in the application) together with its current default.
    /// </summary>
    public const string LegacyBasis = "Legacy";

    /// <summary>The longest stored basis.</summary>
    public const int BasisMaxLength = 16;

    /// <summary>The longest role key: an Identity role's name (<c>AspNetRoles.Name</c>), which a default role's key is.</summary>
    public const int KeyMaxLength = 256;

    /// <summary>The longest name an agency gives a role (roadmap 1.3R, R4).</summary>
    public const int DisplayNameMaxLength = 60;

    /// <summary>The longest description an agency gives a role (roadmap 1.3R, R4).</summary>
    public const int DescriptionMaxLength = 400;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>
    /// The role's key, which never changes (roadmap 1.3R, R1): a default role's is its code name, which is also the Identity
    /// role users are assigned to; a custom role's is <c>custom-</c> and twelve letters and digits, never an Identity role.
    /// </summary>
    public string RoleName { get; private set; } = string.Empty;

    /// <summary>A default role's or a custom one (R1, R2); set at creation and never changed.</summary>
    public AgencyRoleKind Kind { get; private set; }

    /// <summary>The name the agency gave the role (R4); null on a default role keeping the code's name.</summary>
    public string? DisplayName { get; private set; }

    /// <summary>The agency's description of the role (R4); null on a default role keeping the code's.</summary>
    public string? Description { get; private set; }

    /// <summary>
    /// The default role a custom role was made from (R3): the default the source was, or was based on; null on a default role
    /// and on a custom role made empty. Never a custom key.
    /// </summary>
    public string? BasedOn { get; private set; }

    /// <summary>When the role was retired (R5); null while it is active. A retired role grants nothing and keeps its grants.</summary>
    public DateTime? RetiredAtUtc { get; private set; }

    /// <summary>
    /// The default grants the row was last saved against, as stored (R9): a default role's own default, a custom role's
    /// <see cref="BasedOn"/> default; null on a custom role based on none, and on a row last saved before 1.3R (read against
    /// the defaults frozen as 1.3R shipped them).
    /// </summary>
    public string? DefaultsSeen { get; private set; }

    /// <summary>
    /// The grants the agency chose, sorted and space-separated: each a permission name, or a name and a scope
    /// (<see cref="ScopeSeparator"/>); null to follow the default.
    /// </summary>
    public string? Permissions { get; private set; }

    /// <summary>
    /// What a role that follows its default falls back to beside it: null for the default alone, <see cref="LegacyBasis"/>
    /// for the default together with the role's legacy set (D26). Set once, by the upgrade, on a role an agency with data
    /// had not changed; any change the agency makes to the role (a list of its own, or a reset to the default) ends it.
    /// Meaningless while <see cref="Permissions"/> holds a list of its own.
    /// </summary>
    public string? Basis { get; private set; }

    private AgencyRole() { } // EF

    private AgencyRole(Guid jurisdictionId, Guid agencyId, string roleName)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        RoleName = roleName;
    }

    /// <summary>The first change an agency makes to the default role <paramref name="roleName"/>; until then it holds the default.</summary>
    public static AgencyRole Create(Guid jurisdictionId, Guid agencyId, string roleName)
    {
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("A role belongs to a jurisdiction.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("A role belongs to an agency.", nameof(agencyId));
        if (string.IsNullOrWhiteSpace(roleName))
            throw new ArgumentException("A role has a name.", nameof(roleName));

        return new AgencyRole(jurisdictionId, agencyId, roleName.Trim());
    }

    /// <summary>
    /// A role the agency makes (roadmap 1.3R, R1 to R3), holding exactly <paramref name="grants"/>, which it always stores and
    /// never exchanges for a default (R2). The application generates <paramref name="key"/>, checks the name (R4) and what the
    /// creator may grant (D37, R10).
    /// </summary>
    /// <param name="basedOnDefaults">The grants of <paramref name="basedOn"/>'s default now, recorded as what the role was saved
    /// against (R9); ignored when <paramref name="basedOn"/> is null.</param>
    /// <param name="copiedFrom">The role whose grants were copied, for the audit row; null when made empty or from grants given.</param>
    /// <param name="confirmed">The restricted-access permissions whose widening the request confirmed (R10), for the audit row.</param>
    public static AgencyRole CreateCustom(
        Guid jurisdictionId,
        Guid agencyId,
        string key,
        string displayName,
        string? description,
        string? basedOn,
        IReadOnlyCollection<string> grants,
        IReadOnlyCollection<string>? basedOnDefaults,
        string? copiedFrom = null,
        IReadOnlyCollection<string>? confirmed = null)
    {
        ArgumentNullException.ThrowIfNull(grants);
        var role = Create(jurisdictionId, agencyId, key);
        if (role.RoleName.Length > KeyMaxLength)
            throw new ArgumentException("A role key is at most 256 characters.", nameof(key));
        role.Kind = AgencyRoleKind.Custom;
        role.DisplayName = RequiredName(displayName);
        role.Description = OptionalDescription(description);
        role.BasedOn = string.IsNullOrWhiteSpace(basedOn) ? null : basedOn.Trim();
        if (role.BasedOn is { Length: > KeyMaxLength })
            throw new ArgumentException("A role key is at most 256 characters.", nameof(basedOn));

        var chosen = Normalize(grants);
        role.Permissions = Stored(chosen);
        role.DefaultsSeen = role.BasedOn is null ? null : Stored(Normalize(basedOnDefaults ?? []));

        role.AddDomainEvent(new AgencyRoleCreatedDomainEvent(
            role.Id, jurisdictionId, agencyId, role.RoleName, role.DisplayName, role.BasedOn,
            string.IsNullOrWhiteSpace(copiedFrom) ? null : copiedFrom.Trim(),
            chosen.Order(StringComparer.Ordinal).ToArray(),
            Sorted(confirmed)));
        return role;
    }

    /// <summary>True when the agency made this role (R2).</summary>
    public bool IsCustom => Kind == AgencyRoleKind.Custom;

    /// <summary>True when the role is retired (R5): it grants nothing until reinstated.</summary>
    public bool IsRetired => RetiredAtUtc is not null;

    /// <summary>
    /// True when the role no longer follows the default: the agency changed it, or made it (a custom role always stores its
    /// grants, R2).
    /// </summary>
    public bool IsCustomized => Permissions is not null;

    /// <summary>
    /// Gives the role the agency's own name and description (roadmap 1.3R, R4); the key and grants are unchanged. On a default
    /// role a null or blank name or description restores the code's; a custom role always has a name. Records the name and
    /// description before and after; a change that changes nothing records nothing. The application checks the name against
    /// the agency's roles and the code's defaults.
    /// </summary>
    public void Rename(string? displayName, string? description)
    {
        var name = IsCustom ? RequiredName(displayName) : OptionalName(displayName);
        var text = OptionalDescription(description);
        if (name == DisplayName && text == Description)
            return;

        var previousName = DisplayName;
        var previousDescription = Description;
        DisplayName = name;
        Description = text;
        AddDomainEvent(new AgencyRoleRenamedDomainEvent(
            Id, JurisdictionId, AgencyId, RoleName, previousName, DisplayName, previousDescription, Description));
    }

    /// <summary>
    /// Retires the role (roadmap 1.3R, R5): it grants nothing and is offered nowhere, and keeps its grants and history. The
    /// application refuses <c>Admin</c>, a role someone holds and one a setting names.
    /// </summary>
    public void Retire(DateTime retiredAtUtc)
    {
        if (IsRetired)
            throw new InvalidOperationException("The role is already retired.");
        if (retiredAtUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("A retirement is a UTC instant.", nameof(retiredAtUtc));
        RetiredAtUtc = retiredAtUtc;
        AddDomainEvent(new AgencyRoleRetiredDomainEvent(Id, JurisdictionId, AgencyId, RoleName, DisplayName));
    }

    /// <summary>
    /// Reinstates a retired role (roadmap 1.3R, R5): it grants again what it kept. Reinstating a role someone holds is a grant
    /// to them, which the application checks (D37, R10); <paramref name="confirmed"/> names the restricted-access permissions
    /// the request confirmed, and <paramref name="changesEditorsOwnAccess"/> says the editor holds the role (R24), for the
    /// audit row.
    /// </summary>
    public void Reinstate(IReadOnlyCollection<string>? confirmed = null, bool changesEditorsOwnAccess = false)
    {
        if (!IsRetired)
            throw new InvalidOperationException("The role is not retired.");
        RetiredAtUtc = null;
        AddDomainEvent(new AgencyRoleReinstatedDomainEvent(
            Id, JurisdictionId, AgencyId, RoleName, DisplayName, Sorted(confirmed), changesEditorsOwnAccess));
    }

    /// <summary>True when the role follows its default together with its legacy set (<see cref="Basis"/>, D26).</summary>
    public bool IsLegacy => Permissions is null && Basis == LegacyBasis;

    /// <summary>The default grants the row was last saved against (R9), as stored; null when it records none.</summary>
    public IReadOnlySet<string>? DefaultsSeenGrants => DefaultsSeen is null ? null : Parse(DefaultsSeen);

    /// <summary>
    /// Keeps a role that follows its default on its legacy basis (roadmap 1.3 PR 6, D26): from then on it holds its legacy
    /// set together with its default. <paramref name="kept"/> names, as stored grants, what that gives beyond the default
    /// now, for the change row. Only a role that follows its default; a role already on it, or with a list of its own,
    /// is left as it is (false).
    /// </summary>
    public bool KeepOnLegacyBasis(IReadOnlyCollection<string> kept)
    {
        ArgumentNullException.ThrowIfNull(kept);
        if (Permissions is not null || Basis is not null || IsCustom)
            return false;
        Basis = LegacyBasis;
        AddDomainEvent(new AgencyRoleKeptOnLegacyBasisDomainEvent(
            Id, JurisdictionId, AgencyId, RoleName, kept.Order(StringComparer.Ordinal).ToArray()));
        return true;
    }

    /// <summary>The grants the role holds (a permission, with its scope where narrower than agency), given the default it falls back to.</summary>
    public IReadOnlySet<string> EffectiveGrants(IReadOnlyCollection<string> defaults)
        => Permissions is null ? Normalize(defaults) : Parse(Permissions);

    /// <summary>The permissions the role holds, at whatever scope, given the default it falls back to.</summary>
    public IReadOnlySet<string> EffectivePermissions(IReadOnlyCollection<string> defaults)
        => EffectiveGrants(defaults).Select(PermissionOf).ToHashSet(StringComparer.Ordinal);

    /// <summary>The permission a grant is for, whatever its scope.</summary>
    public static string PermissionOf(string grant)
    {
        var at = grant.IndexOf(ScopeSeparator);
        return at < 0 ? grant : grant[..at];
    }

    /// <summary>
    /// Gives the role exactly <paramref name="permissions"/>: grants, each a permission name or a name and a scope. On a default
    /// role, choosing the default set, as a reset does, stores no list, so the role follows the default from then on; a custom
    /// role always stores its list, an empty one included, and never follows a default (roadmap 1.3R, R2). Records the grants
    /// added and removed (a scope changed is the old grant removed and the new one added), and on an editor's save the default
    /// the row was saved against (<see cref="DefaultsSeen"/>, R9); a choice that changes nothing records nothing. Refuses two grants of one
    /// permission.
    /// </summary>
    /// <param name="defaults">The role's default grants now: a custom role's <see cref="BasedOn"/> default (empty when based on
    /// none), which it never follows.</param>
    /// <param name="fallback">
    /// What the role holds now while it follows its default: its default together with its legacy set for a role on the
    /// legacy basis (D26); <paramref name="defaults"/> when null. Any choice ends the legacy basis, apart from one that
    /// changes nothing.
    /// </param>
    /// <param name="confirmed">The restricted-access permissions whose widening the request confirmed (R10), for the audit row.</param>
    /// <param name="savedByEditor">True for an editor's save, made against the default shown to them, which moves
    /// <see cref="DefaultsSeen"/> to <paramref name="defaults"/> (R9); false for a change no editor saw the defaults for (a
    /// data step, the demo, an import), which leaves what the row was last saved against, but for
    /// <paramref name="defaultsSeen"/>.</param>
    /// <param name="reset">True for a reset to the default (R8): a default role then follows it, which its row says already;
    /// a custom role's row says it was given its <see cref="BasedOn"/> default.</param>
    /// <param name="changesEditorsOwnAccess">True when the editor holds the role (R24), for the audit row.</param>
    /// <param name="defaultsSeen">For a change no editor saw the defaults for but the agency decided (an import): the default
    /// grants the row was last saved against, as the application reads them. A permission of the default that the change takes
    /// away counts as seen from then on, so it is not offered back as one the default gained (R9). Null leaves
    /// <see cref="DefaultsSeen"/> as it is.</param>
    public void SetPermissions(
        IReadOnlyCollection<string> permissions,
        IReadOnlyCollection<string> defaults,
        IReadOnlyCollection<string>? fallback = null,
        IReadOnlyCollection<string>? confirmed = null,
        bool savedByEditor = false,
        bool reset = false,
        bool changesEditorsOwnAccess = false,
        IReadOnlyCollection<string>? defaultsSeen = null)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(defaults);

        var chosen = Normalize(permissions);
        var defaultSet = Normalize(defaults);
        var previous = EffectiveGrants(IsLegacy && fallback is not null ? fallback : defaults);
        var wasCustomized = IsCustomized;
        var wasLegacy = IsLegacy;

        // Saving a legacy role exactly as it stands (the Roles page's Save with nothing changed) keeps it on its basis, unless
        // that is the default as well (a role whose legacy set adds nothing): choosing the default is a reset, which ends it.
        if (wasLegacy && chosen.SetEquals(previous) && !chosen.SetEquals(defaultSet))
            return;

        var stored = !IsCustom && chosen.SetEquals(defaultSet) ? null : Stored(chosen);
        var added = chosen.Except(previous, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var removed = previous.Except(chosen, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (added.Length == 0 && removed.Length == 0 && wasCustomized == (stored is not null) && !wasLegacy)
            return;

        Permissions = stored;
        Basis = null;
        if (savedByEditor)
            DefaultsSeen = IsCustom && BasedOn is null ? null : Stored(defaultSet);
        else if (defaultsSeen is not null)
        {
            var taken = removed.Select(PermissionOf).Except(chosen.Select(PermissionOf), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            var takenFromDefault = defaultSet.Where(g => taken.Contains(PermissionOf(g))).ToList();
            if (takenFromDefault.Count > 0)
                DefaultsSeen = Stored(Normalize([.. defaultsSeen.Where(g => !taken.Contains(PermissionOf(g))), .. takenFromDefault]));
        }

        AddDomainEvent(new AgencyRolePermissionsChangedDomainEvent(
            Id, JurisdictionId, AgencyId, RoleName, added, removed, FollowsDefault: !IsCustomized, DisplayName, Sorted(confirmed),
            Reset: reset && IsCustom, BasedOn: reset && IsCustom ? BasedOn : null,
            ChangesEditorsOwnAccess: changesEditorsOwnAccess));
    }

    /// <summary>
    /// Gives the role <paramref name="accepted"/>, permissions its default gained since the row was last saved (roadmap 1.3R,
    /// R9), beside the grants it stores, which stay as they are. <see cref="DefaultsSeen"/> moves to the default now less
    /// <paramref name="stillPending"/>, so what was not accepted stays pending. A default role that then holds exactly its
    /// default stores no list and follows it from then on, as in <see cref="SetPermissions"/>. The application decides what
    /// is pending and who may accept it. Refuses a role that stores no list: it follows its default, so nothing is pending.
    /// </summary>
    /// <param name="accepted">The accepted grants, each at the default's scope.</param>
    /// <param name="defaults">The role's default grants now: its own, or a custom role's <see cref="BasedOn"/> default.</param>
    /// <param name="stillPending">The permissions (names) the default gained that this acceptance leaves pending.</param>
    /// <param name="confirmed">The restricted-access permissions the request confirmed (R10), for the audit row.</param>
    /// <param name="withoutHolding">Of the accepted permissions, those the editor does not hold and accepted as the code's grant
    /// (R9's exception to D37), for the audit row.</param>
    /// <param name="changesEditorsOwnAccess">True when the editor holds the role (R24), for the audit row.</param>
    public void AcceptDefaults(
        IReadOnlyCollection<string> accepted,
        IReadOnlyCollection<string> defaults,
        IReadOnlyCollection<string> stillPending,
        IReadOnlyCollection<string>? confirmed = null,
        IReadOnlyCollection<string>? withoutHolding = null,
        bool changesEditorsOwnAccess = false)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(stillPending);
        if (Permissions is null)
            throw new InvalidOperationException("The role follows its default, so none of the default's permissions is pending.");

        var given = Normalize(accepted);
        var defaultSet = Normalize(defaults);
        if (given.Count == 0 || !given.IsSubsetOf(defaultSet))
            throw new ArgumentException("Only grants of the role's default are accepted.", nameof(accepted));

        // A stored grant the release no longer reads (a scope the permission may not be held at) gives way to the default's.
        var previous = Parse(Permissions);
        var permissions = given.Select(PermissionOf).ToHashSet(StringComparer.Ordinal);
        var chosen = Normalize(previous.Where(g => !permissions.Contains(PermissionOf(g))).Concat(given));
        var added = chosen.Except(previous, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var removed = previous.Except(chosen, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        Permissions = !IsCustom && chosen.SetEquals(defaultSet) ? null : Stored(chosen);
        DefaultsSeen = Stored(defaultSet.Where(g => !stillPending.Contains(PermissionOf(g), StringComparer.Ordinal)));

        AddDomainEvent(new AgencyRolePermissionsChangedDomainEvent(
            Id, JurisdictionId, AgencyId, RoleName, added, removed, FollowsDefault: !IsCustomized, DisplayName, Sorted(confirmed),
            AcceptedFromDefault: true, AcceptedWithoutHolding: Sorted(withoutHolding), ChangesEditorsOwnAccess: changesEditorsOwnAccess));
    }

    private static HashSet<string> Normalize(IEnumerable<string> permissions)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var permission in permissions)
        {
            var name = permission?.Trim();
            if (string.IsNullOrEmpty(name) || name.Contains(Separator) || PermissionOf(name).Length == 0)
                throw new ArgumentException($"\"{permission}\" is not a permission name.", nameof(permissions));
            set.Add(name);
        }
        var twice = set.GroupBy(PermissionOf, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
            throw new ArgumentException($"\"{twice.Key}\" is granted twice: a role holds a permission at one scope.", nameof(permissions));
        return set;
    }

    private static HashSet<string> Parse(string stored)
        => new(stored.Split(Separator, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    // A list as stored, refused when it would not fit the column.
    private static string Stored(IEnumerable<string> grants)
    {
        var stored = Join(grants);
        if (stored.Length > PermissionsMaxLength)
            throw new ArgumentException("Too many permissions for one role.", nameof(grants));
        return stored;
    }

    private static string[] Sorted(IReadOnlyCollection<string>? permissions)
        => permissions is null ? [] : permissions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static string RequiredName(string? name)
        => OptionalName(name) ?? throw new ArgumentException("A custom role has a name.", nameof(name));

    private static string? OptionalName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (trimmed.Length > DisplayNameMaxLength)
            throw new ArgumentException($"A role's name is at most {DisplayNameMaxLength} characters.", nameof(name));
        if (UnsafeCharacter(trimmed) is { } unsafeName)
            throw new ArgumentException($"A role's name cannot hold {unsafeName}.", nameof(name));
        return trimmed;
    }

    private static string? OptionalDescription(string? description)
    {
        var trimmed = description?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (trimmed.Length > DescriptionMaxLength)
            throw new ArgumentException($"A role's description is at most {DescriptionMaxLength} characters.", nameof(description));
        if (UnsafeCharacter(trimmed) is { } unsafeText)
            throw new ArgumentException($"A role's description cannot hold {unsafeText}.", nameof(description));
        return trimmed;
    }

    /// <summary>
    /// What in <paramref name="text"/> a role's name or description may not hold (roadmap 1.3R, R4), in words, or null: a
    /// double quote, or a quotation mark that reads as one (<see cref="DoubleQuoteLookAlikes"/>), since the audit rows put a
    /// name and a description between double quotes (<c>Officer ("Deputy")</c>), so one inside could make a row read as other
    /// text; or a control, format, separator, private-use or unassigned character (a line break, a tab, a right-to-left
    /// override, a zero-width space), or a letter that draws nothing (a Hangul filler), which could hide or reorder what a row
    /// or a screen shows; or a combining mark at the start
    /// or after a space, which belongs on no letter and over a space can draw a quote. A single quotation mark or
    /// apostrophe closes no double quote, so a description may hold one (a name may not: <c>AgencyRoleNames.NameRefusal</c>).
    /// </summary>
    public static string? UnsafeCharacter(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
                return "a double quote (\")";
            if (DoubleQuoteLookAlikes.Contains(c))
                return $"a quotation mark (U+{(int)c:X4})";
            if (Invisible.Contains(c))
                return $"an invisible character (U+{(int)c:X4})";
            if (char.IsSurrogate(c))
            {
                // A pair is one character outside the basic plane (an emoji); half of one is not text.
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    var codePoint = char.ConvertToUtf32(c, text[i + 1]);
                    if (DoubleQuoteLookAlikes.Contains(codePoint))
                        return $"a quotation mark (U+{codePoint:X4})";
                    var category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(text, i);
                    if (category is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.PrivateUse
                        or System.Globalization.UnicodeCategory.OtherNotAssigned)
                        return $"a control or formatting character (U+{codePoint:X4})";
                    if (IsMark(category) && (i == 0 || text[i - 1] == ' '))
                        return $"a combining mark that is not on a letter (U+{codePoint:X4})";
                    i++;
                    continue;
                }
                return "half of a character";
            }
            // A combining mark belongs on a letter: at the start, or on a space, it can draw a quote or hide what follows.
            if (IsMark(char.GetUnicodeCategory(c)) && (i == 0 || text[i - 1] == ' '))
                return $"a combining mark that is not on a letter (U+{(int)c:X4})";
            switch (char.GetUnicodeCategory(c))
            {
                case System.Globalization.UnicodeCategory.Control:
                case System.Globalization.UnicodeCategory.Format:
                case System.Globalization.UnicodeCategory.LineSeparator:
                case System.Globalization.UnicodeCategory.ParagraphSeparator:
                case System.Globalization.UnicodeCategory.PrivateUse:
                case System.Globalization.UnicodeCategory.OtherNotAssigned:
                    return $"a control or formatting character (U+{(int)c:X4})";
            }
        }
        return null;
    }

    private static bool IsMark(System.Globalization.UnicodeCategory category)
        => category is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark
            or System.Globalization.UnicodeCategory.EnclosingMark;

    /// <summary>
    /// The double quotation marks other than <c>"</c>, and the marks drawn like one (double primes, double apostrophes and
    /// accents, the ditto mark, gershayim, the quotation ornaments, the full-width quote), by code point, which a reader could
    /// take for the end of an audit row's quotes (roadmap 1.3R, R4). With them, a combining mark that starts the text or
    /// follows a space is refused (<see cref="UnsafeCharacter"/>), since one over a space can draw a quote.
    /// </summary>
    public static readonly IReadOnlySet<int> DoubleQuoteLookAlikes = new HashSet<int>
    {
        0x00AB, 0x00BB, 0x02BA, 0x02DD, 0x02EE, 0x02F5, 0x02F6, 0x05F4, 0x201C, 0x201D, 0x201E, 0x201F, 0x2033, 0x2036,
        0x275D, 0x275E, 0x2760, 0x2E42, 0x3003, 0x301D, 0x301E, 0x301F, 0xFF02, 0x1F676, 0x1F677, 0x1F678,
    };

    /// <summary>
    /// Letters and marks that draw nothing, though they are neither format nor separator characters (the Hangul fillers, the
    /// Khmer inherent vowels, the Braille blank, the combining grapheme joiner): a name of them looks empty, or like another.
    /// </summary>
    private static readonly HashSet<int> Invisible = [0x034F, 0x115F, 0x1160, 0x17B4, 0x17B5, 0x2800, 0x3164, 0xFFA0];

    private static string Join(IEnumerable<string> permissions)
        => string.Join(Separator, permissions.Order(StringComparer.Ordinal));
}

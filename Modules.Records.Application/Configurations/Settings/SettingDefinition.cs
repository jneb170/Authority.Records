using System.Text.Json.Serialization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>The input a setting takes, which chooses its control on the settings page and its shape in the API (a string there).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SettingKind>))]
public enum SettingKind
{
    Text,
    WholeNumber,
    Choice,
    ChoiceList,
    NumberFormat,
    TimeZone,
    StateCode,
    Coordinates,

    /// <summary>A parsed list with its own syntax, such as the solvability weights.</summary>
    Structured,

    /// <summary>A keyboard shortcut, such as <c>Alt+N</c> or <c>F2</c> (roadmap 3.11, D18).</summary>
    KeyCombination,
}

/// <summary>Who owns a setting's value.</summary>
public enum SettingScope
{
    /// <summary>The agency's choice: shown, changed, reset and exported.</summary>
    Agency,

    /// <summary>Written by the application, not by an administrator: not shown, not exported, refused by the set command.</summary>
    System,

    /// <summary>
    /// The audit log's own settings (roadmap 1.4, D20; CJIS AU-9(4)): written only by <c>SetAuditSettingsCommand</c>, which
    /// needs <see cref="Permissions.AuditManage"/>, and read by <c>GetAuditSettingsQuery</c>. Not on the agency settings
    /// page, never exported or imported, and refused by the agency settings commands (set, reset, delete) whatever the
    /// caller holds, so changing one is always an audit-read row only audit managers see.
    /// </summary>
    Audit,
}

/// <summary>One allowed value of a <see cref="SettingKind.Choice"/> or <see cref="SettingKind.ChoiceList"/> setting.</summary>
public sealed record SettingChoice(string Code, string Label);

/// <summary>
/// What a setting's agency-dependent rules need: the agency's state (legal floors follow it) and what its
/// roles hold (<see cref="ConfigurationKeys.LockTakeoverRoles"/> may name only roles that edit records).
/// </summary>
/// <param name="NibrsCargoTheftLocked">
/// A submission the agency sent, or has preparing or prepared, uses the 0088 Administrative Segment (roadmap 1.15, D8), so it
/// can no longer stop reporting cargo theft; false where the caller does not change that setting.
/// </param>
public sealed record SettingContext(StateProfile State, Guid AgencyId, IAgencyRolePermissions Roles, bool NibrsCargoTheftLocked = false);

/// <summary>How the loosening of a setting waits (roadmap 1.11, D27; <see cref="SettingWaits"/>).</summary>
/// <param name="WaitingKey">The setting, the application's own, that holds the change until it takes effect.</param>
/// <param name="KeptMeanwhile">
/// The value in use while a change from the first value to the second waits, each as <see cref="SettingDefinition.Resolve"/> gives it:
/// the second itself when the change loosens nothing, the first when it only loosens, and otherwise what it tightens alone.
/// </param>
public sealed record LooseningWait(string WaitingKey, Func<string, string, AgencySettings, string> KeptMeanwhile);

/// <summary>Fixed words printed around a setting's value (<see cref="SettingDefinition.FixedWordsFor"/>).</summary>
/// <param name="Where">Where they stand on the paper.</param>
/// <param name="Text">The words.</param>
/// <param name="Law">The law they follow; null where none is on file.</param>
public sealed record SettingWords(string Where, string Text, string? Law);

/// <summary>
/// One agency setting, declared once in <see cref="SettingsCatalog"/> (roadmap 1.26): its key, where it is
/// shown, what it accepts, its recommended default and what the application uses for a stored value.
/// The set command's validation, the settings view, the settings page and the API are built from this declaration, and
/// export, import and new-agency setup are to be (roadmap 1.26, PRs 4 and 5).
/// </summary>
public sealed record SettingDefinition
{
    /// <summary>The <see cref="ConfigurationKeys"/> constant. Never changes once shipped: it is the stored and exported key.</summary>
    public required string Key { get; init; }

    /// <summary>One of <see cref="SettingAreas"/>.</summary>
    public required string Area { get; init; }

    public required string Title { get; init; }

    /// <summary>What the setting does, what its values mean and when a change takes effect.</summary>
    public required string Description { get; init; }

    public required SettingKind Kind { get; init; }

    /// <summary>For <see cref="SettingKind.WholeNumber"/>: the lowest value any agency may set (the state may raise it).</summary>
    public int? Minimum { get; init; }

    /// <summary>For <see cref="SettingKind.WholeNumber"/>: the highest value.</summary>
    public int? Maximum { get; init; }

    /// <summary>The state's own lowest value, where the law sets one above <see cref="Minimum"/>; null otherwise.</summary>
    public Func<StateProfile, int?>? StateMinimum { get; init; }

    /// <summary>For <see cref="SettingKind.Text"/>: the longest value, where <see cref="Check"/> allows less than the column holds.</summary>
    public int? MaxLength { get; init; }

    /// <summary>For <see cref="SettingKind.Choice"/> and <see cref="SettingKind.ChoiceList"/>; for <see cref="SettingKind.Structured"/>, the codes it takes.</summary>
    public IReadOnlyList<SettingChoice> AllowedValues { get; init; } = [];

    /// <summary>
    /// The value lists roles of the agency by key (roadmap 1.3R, R16; <see cref="NamedRoles"/>), its own roles among them:
    /// <see cref="AllowedValues"/> holds the default roles alone, and an agency's choices are <see cref="AllowedValuesFor"/>'s. A role
    /// may be given by its name (<see cref="Keyed"/>), and another agency's own roles mean nothing here (<see cref="PartUsableHere"/>).
    /// </summary>
    public bool NamesRoles { get; init; }

    /// <summary>The values an agency chooses from: its active roles by name where the setting <see cref="NamesRoles"/>, else <see cref="AllowedValues"/>.</summary>
    public IReadOnlyList<SettingChoice> AllowedValuesFor(SettingContext context) =>
        NamesRoles ? NamedRoles.Choices(context.Roles, context.AgencyId) : AllowedValues;

    /// <summary>A value somebody gave, with each role named by what the agency calls it put as its key; any other setting's as it is.</summary>
    public string Keyed(string value, SettingContext context) =>
        NamesRoles ? NamedRoles.Keyed(value, context.Roles, context.AgencyId) : value;

    /// <summary>
    /// What this agency can use of a value from another's configuration file, where the rest means nothing here (another agency's
    /// own roles); null is nothing of it.
    /// </summary>
    internal string? PartUsableHere(string value, SettingContext context) =>
        NamesRoles ? NamedRoles.KnownHere(value, context.Roles, context.AgencyId) : value;

    /// <summary>
    /// For <see cref="SettingKind.ChoiceList"/>: the value lists the codes left out rather than those chosen, so a code
    /// added in a later version is chosen for every agency until it leaves it out (the print sections). The settings
    /// page still ticks the chosen codes: every allowed code the value does not list.
    /// </summary>
    public bool ListsLeftOut { get; init; }

    /// <summary>What an unset value means when it is not a value of its own, such as "The agency's name"; shown instead of "Not used".</summary>
    public string? UnsetMeans { get; init; }

    /// <summary>The recommended value for an agency in the state, or null when unset means "not used".</summary>
    public required Func<StateProfile, string?> DefaultFor { get; init; }

    /// <summary>Null, or why the value is refused. Gets the canonical value. Rules that need the agency go in <see cref="CheckForAgency"/>.</summary>
    public Func<string, string?> Check { get; init; } = _ => null;

    /// <summary>Rules that depend on the agency's state or roles, run by the set handler, import and setup after <see cref="Check"/>.</summary>
    public Func<string, SettingContext, string?>? CheckForAgency { get; init; }

    /// <summary>
    /// What the application uses for a stored value (null when unset): the readers act on this answer, so it says so where a
    /// value stored before a rule existed is honored although <see cref="Check"/> would refuse it. Unset: a stored value that passes
    /// <see cref="Check"/> (canonical), otherwise the default.
    /// </summary>
    public Func<string?, StateProfile, string?>? ResolveWith { get; init; }

    /// <summary>
    /// The stored form of a value: trimmed; a whole number in plain form ("060" as "60"); a code list with proper-case
    /// codes and no duplicates (the incident and citation lists in code order, "None" when empty); coordinates written
    /// plainly; "tx" as "TX"; a Windows zone as its IANA id. Readers parse every one of these the same as before.
    /// </summary>
    public Func<string, string> ToCanonical { get; init; } = v => v;

    /// <summary>Can be changed but never unset: an unset value would silently fall back to Texas or Central time (#125).</summary>
    public bool Required { get; init; }

    /// <summary>
    /// For a setting whose loosening waits before it takes effect (roadmap 1.11, D27): what stays in use meanwhile. Null for every other
    /// setting, whose changes take effect at once. Every path that writes one goes through <see cref="SettingWaits"/>.
    /// </summary>
    public LooseningWait? Loosening { get; init; }

    /// <summary>The law or CJIS Security Policy section that bounds the value in the state, shown beside the input; null if none.</summary>
    public Func<StateProfile, string?>? LegalBasisFor { get; init; }

    /// <summary>
    /// The fixed words the application prints around this setting's value in the state, shown with it for the agency's attorney to read;
    /// null for a setting that has none. They are no part of the value and nothing changes them.
    /// </summary>
    public Func<StateProfile, IReadOnlyList<SettingWords>>? FixedWordsFor { get; init; }

    /// <summary>The permission needed to change it.</summary>
    public string Permission { get; init; } = Permissions.AdminConfig;

    /// <summary>
    /// A permission needed besides <see cref="Permission"/> to move the value the application uses from the first value to
    /// the second (each as <see cref="Resolve"/> gives it), or null when none is. Changing <c>OrganizationScope</c> back to
    /// <c>AgencyWide</c> widens every unit and division grant to the whole agency at once, so it also needs
    /// <c>admin.roles</c>, as widening a role's grant does (roadmap 1.3, PR 5; the owner's decision of 6 December 2026).
    /// Every path that changes a stored value asks it: setting, resetting and deleting it, and the configuration import.
    /// </summary>
    public Func<string?, string?, string?>? AlsoNeedsToChange { get; init; }

    /// <summary>The permission <see cref="AlsoNeedsToChange"/> names for moving the value from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public string? PermissionToMove(string? from, string? to)
        => AlsoNeedsToChange is { } rule && !string.Equals(from, to, StringComparison.Ordinal) ? rule(from, to) : null;

    public SettingScope Scope { get; init; } = SettingScope.Agency;

    /// <summary>
    /// Whether changing it is a privileged function, which asks for the password again (roadmap 1.5 PR 7b, D19): the sign-in and
    /// session limits, how long records are kept (roadmap 1.20R), the audit trail's settings, and any other that takes the permission of a
    /// privileged function to change, or takes a second permission for some of its moves (<see cref="AlsoNeedsToChange"/>), as a grant to a
    /// role does.
    /// </summary>
    public bool IsPrivileged =>
        Area is SettingAreas.SignInAndSessions or SettingAreas.RecordsRetention || Scope == SettingScope.Audit || AlsoNeedsToChange is not null
        || PrivilegedPermissions.All.Contains(Permission);

    /// <summary>
    /// The layers that may hold a value (roadmap 3.11, D4): the agency alone unless the setting says otherwise. Which
    /// settings may never take the region is <see cref="SettingLayerRules"/>'s, held by a catalog test (D5).
    /// </summary>
    public SettingLayers Layers { get; init; } = SettingLayers.Agency;

    /// <summary>
    /// A rule (the default) or an experience setting (D3). Only an experience setting may be held by a
    /// <see cref="SettingLayers.Role"/> or a <see cref="SettingLayers.User"/>; both kinds may be held by the region and the agency.
    /// </summary>
    public SettingPurpose Purpose { get; init; } = SettingPurpose.Rule;

    /// <summary>
    /// For a <see cref="SettingKind.ChoiceList"/> whose order is the point (<c>RoleOrder</c>): the same codes in another order are
    /// another value.
    /// </summary>
    public bool Ordered { get; init; }

    /// <summary>
    /// For an experience setting whose value names a screen (roadmap 3.11, D20): the permissions any one of which opens it, by
    /// value. A value the person can open none of is passed over for them, so a setting never sends anyone to a page they would
    /// be refused. A value left out is open to everyone.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> OpenedBy { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>A value as a person reads it: its label where the setting lists its values, else the value itself.</summary>
    internal string? Shown(string? value) => AllowedValues.FirstOrDefault(a => a.Code == value)?.Label ?? value;

    /// <summary>As <see cref="Shown(string?)"/>, with an agency's roles by the names it gave them where the setting <see cref="NamesRoles"/>.</summary>
    /// <param name="namesElsewhere">What the roles the agency does not have are called where the value comes from, by key.</param>
    internal string? Shown(string? value, SettingContext context, IReadOnlyDictionary<string, string>? namesElsewhere = null) =>
        NamesRoles && value is not null ? NamedRoles.Shown(value, context.Roles, context.AgencyId, namesElsewhere) : Shown(value);

    /// <summary>Whether somebody who holds what <paramref name="holds"/> answers can open the screen <paramref name="value"/> names; true where it names none.</summary>
    internal bool CanOpen(string value, Func<string, bool> holds) => !OpenedBy.TryGetValue(value, out var permissions) || permissions.Any(holds);

    /// <summary>
    /// For a whole number bounded by law or by the CJIS Security Policy: which way is stricter (roadmap 3.11, D8), so a
    /// region can tighten it and never loosen it. Null for every other setting.
    /// </summary>
    public Stricter? StricterIs { get; init; }

    /// <summary>
    /// With <see cref="StricterIs"/>: the value that means "no limit of the agency's own" (<c>ReleaseResponseDays</c> 0, where
    /// the law's date applies), the loosest value whichever way is stricter. Null where every value is a limit.
    /// </summary>
    public int? NoLimit { get; init; }

    /// <summary>
    /// Whether <paramref name="value"/> is at least as strict as <paramref name="than"/> (roadmap 3.11, D8). Only for a
    /// setting that declares <see cref="StricterIs"/>.
    /// </summary>
    public bool IsAtLeastAsStrict(int value, int than)
    {
        if (StricterIs is not { } stricter)
            throw new InvalidOperationException($"{Key} declares no stricter direction, so no value of it is stricter than another.");
        if (NoLimit is { } none && (value == none || than == none))
            return than == none;
        return stricter == Stricter.Lower ? value <= than : value >= than;
    }

    /// <summary>
    /// The value names or identifies this one agency, such as its ORI (sent to the state and FBI) or its report heading:
    /// never exported, and an import leaves it as it is, so a file from another agency cannot change who this agency is.
    /// </summary>
    public bool IdentifiesAgency { get; init; }

    /// <summary>
    /// Whether the setting means anything for an agency in the state (null: everywhere). A setting for one state's
    /// form, such as the Texas citation's notice, is not shown to, and cannot be set by, an agency elsewhere.
    /// </summary>
    public Func<StateProfile, bool>? AppliesIn { get; init; }

    public bool Applies(StateProfile state) => AppliesIn?.Invoke(state) ?? true;

    public string? Default(StateProfile state) => DefaultFor(state);

    public string Canonical(string value) => ToCanonical(value);

    /// <summary>The rules that need no agency: null when the value is accepted.</summary>
    public string? Validate(string value) => Titled(Check(Canonical(value)));

    /// <summary>
    /// <see cref="Validate(string)"/> for a value somebody gave, before the agency is known: what may be the name of one of its roles
    /// is not judged here. The agency's rules judge it once it is <see cref="Keyed"/>.
    /// </summary>
    public string? ValidateGiven(string value) =>
        !NamesRoles ? Validate(value) : NamedRoles.WithoutNames(value) is { } rest ? Validate(rest) : null;

    /// <summary>Every rule, the agency's included: null when the value is accepted.</summary>
    public string? Validate(string value, SettingContext context)
    {
        var canonical = Canonical(value);
        return Titled(Check(canonical) ?? NotApplicable(context.State) ?? CheckForAgency?.Invoke(canonical, context));
    }

    /// <summary>
    /// A refusal as a person reads it: one that opens with the key ("AdultCriminalAge must be ...") opens with the
    /// setting's title instead ("Adult criminal age must be ..."). The key stays the field name of a validation error.
    /// </summary>
    private string? Titled(string? message)
    {
        if (message is null || !message.StartsWith(Key, StringComparison.Ordinal) || message.Length == Key.Length)
            return message;
        var next = message[Key.Length];
        return next is ' ' or ':' ? Title + message[Key.Length..] : message;
    }

    /// <summary>Why the setting cannot be set in the state, or null when it applies there.</summary>
    public string? NotApplicable(StateProfile state) =>
        Applies(state) ? null : $"{Key} is not used by an agency in {state.Name}, so it cannot be set.";

    /// <summary>The value the application uses, given the stored value (null when unset).</summary>
    public string? Resolve(string? stored, StateProfile state)
    {
        if (ResolveWith is not null)
            return ResolveWith(stored, state);
        if (stored is null)
            return Default(state);
        var canonical = Canonical(stored);
        return Check(canonical) is null ? canonical : Default(state);
    }

    /// <summary>
    /// The value an agency uses and the layer it came from (roadmap 3.11, D6): the value is <see cref="Resolve"/>'s to the
    /// character. The agency's stored value is the source when every rule accepts it (a value equal to the default
    /// included: it is pinned), or when the reader takes it anyway, so that the value differs from what the agency would
    /// use without it (a lenient reader, D6). A refused value the reader replaces is not the source: what replaced it is.
    /// </summary>
    public SettingInUse InUse(string? stored, SettingContext context)
    {
        var value = Resolve(stored, context.State);
        if (stored is not null
            && (Validate(stored, context) is null || !string.Equals(value, Resolve(null, context.State), StringComparison.Ordinal)))
            return new SettingInUse(value, SettingSource.Agency);
        return new SettingInUse(value, InheritedSource(context.State));
    }

    /// <summary>
    /// The value an agency uses and its layer, with the region's value between the agency's and the state's (roadmap 3.11,
    /// D6 to D9), for a rule setting. The agency's stored value when every rule accepts it and the region's lock does not
    /// stop it (<see cref="LocksOut"/>); else the region's. A region's value that does not count for this agency
    /// (<see cref="RegionCounts"/>) is skipped, and its lock with it: the answer is then the one with no region value, so a
    /// region never takes an agency's stricter value away with a value the agency may not use.
    /// </summary>
    public SettingInUse InUse(string? stored, RegionSetting? region, SettingContext context)
    {
        if (region is null || !RegionCounts(region.Value, context))
            return InUse(stored, context);
        return stored is not null && Validate(stored, context) is null && !LocksOut(region, stored, context.State)
            ? new SettingInUse(Resolve(stored, context.State), SettingSource.Agency)
            : new SettingInUse(Resolve(region.Value, context.State), SettingSource.Region);
    }

    /// <summary>
    /// Whether a region's value is one this agency may use (roadmap 3.11, D8 and D9): every rule accepts it, the agency's
    /// state's floor included, and, where the setting is bounded, it is no looser than what the agency would have without
    /// its region. So a region tightens a bounded setting and never loosens it. A bounded setting with no value of its own
    /// in the agency's state sets no bound there, so any value the rules accept tightens it.
    /// </summary>
    public bool RegionCounts(string value, SettingContext context) =>
        Validate(value, context) is null
        && (StricterIs is null || Resolve(null, context.State) is null
            || IsAtLeastAsStrict(Whole(value, context.State), Whole(null, context.State)));

    /// <summary>
    /// Whether the region's lock stops <paramref name="own"/>, an agency's value the rules accept (roadmap 3.11, D7 and D8):
    /// any value, or on a bounded setting only a looser one. Asked only where the region's value counts for the agency.
    /// </summary>
    public bool LocksOut(RegionSetting region, string own, StateProfile state) =>
        region.Locked && (StricterIs is null || !IsAtLeastAsStrict(Whole(own, state), Whole(region.Value, state)));

    /// <summary>What a region's lock on this setting means for an agency's own value (D7 and D8).</summary>
    public RegionLock LockMeans => StricterIs is null ? RegionLock.Fixed : RegionLock.Limit;

    /// <summary>A bounded setting's value as its reader takes it, to compare with another (D8): bounded settings are whole numbers.</summary>
    private int Whole(string? stored, StateProfile state) =>
        int.Parse(Resolve(stored, state)!, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Where the value comes from when the agency stores none, or stores one the reader replaces: the state when its default
    /// makes the value differ from the product's (<see cref="StateProfile.Unknown"/>, no state's rules), or when the value is
    /// the state's floor (<see cref="StateMinimum"/>), which the agency cannot go below whatever the product's default is;
    /// otherwise the product. A state floor the product's default is above is the product's.
    /// </summary>
    public SettingSource InheritedSource(StateProfile state)
    {
        var value = Resolve(null, state);
        if (IsStateFloor(value, state))
            return SettingSource.State;
        return string.Equals(value, Resolve(null, StateProfile.Unknown), StringComparison.Ordinal)
            ? SettingSource.Default
            : SettingSource.State;
    }

    /// <summary>
    /// Whether a value is the state's floor (<see cref="StateMinimum"/>): "Set by" then says "&lt;State&gt; minimum", not
    /// "&lt;State&gt; default".
    /// </summary>
    public bool IsStateFloor(string? value, StateProfile state) =>
        StateMinimum?.Invoke(state) is { } floor
        && string.Equals(value, floor.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string? LegalBasis(StateProfile state) => LegalBasisFor?.Invoke(state);

    /// <summary>
    /// Whether a stored value is the default for the state: the same canonical value, or for a list the same codes in
    /// any order ("Admin,Supervisor" is the default "Supervisor,Admin").
    /// </summary>
    public bool IsDefault(string stored, StateProfile state) => SameValue(stored, Default(state));

    /// <summary>
    /// Whether two values mean the same: the same canonical form, or for a list the same codes in any order unless the order is
    /// the point (<see cref="Ordered"/>). A value is never the same as none.
    /// </summary>
    public bool SameValue(string? a, string? b)
    {
        if (a is null || b is null)
            return false;
        var (first, second) = (Canonical(a), Canonical(b));
        if (Kind != SettingKind.ChoiceList || Ordered)
            return string.Equals(first, second, StringComparison.Ordinal);
        static HashSet<string> Codes(string v) => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        return Codes(first).SetEquals(Codes(second));
    }

    /// <summary>The lowest value an agency in the state may set: the state's floor where there is one.</summary>
    public int? MinimumFor(StateProfile state) => StateMinimum?.Invoke(state) is { } floor ? Math.Max(floor, Minimum ?? floor) : Minimum;
}

/// <summary>Where a setting is shown, in page order.</summary>
public static class SettingAreas
{
    public const string AgencyAndState = "Agency and state";
    public const string Time = "Time";
    public const string Numbering = "Numbering";
    public const string RecordLocks = "Record locks";
    public const string Incidents = "Incidents";
    public const string Names = "Names";

    /// <summary>The Master Location Index (roadmap 1.12): what a location must carry.</summary>
    public const string Locations = "Locations";
    public const string Arrests = "Arrests";
    public const string Property = "Property";

    /// <summary>Evidence custody (roadmap 1.11, D27): tag numbers, intake witnesses and retention classes.</summary>
    public const string Evidence = "Property and evidence";
    public const string Vehicles = "Vehicles";

    /// <summary>Files on records (roadmap 1.8): the kinds accepted, the limits and whether a type is required.</summary>
    public const string Attachments = "Attachments";
    public const string ProtectionOrders = "Protection orders";
    public const string Warrants = "Warrants";
    public const string Cases = "Cases";
    public const string Citations = "Citations";

    /// <summary>The four keyboard shortcuts (roadmap 5.3 and 3.11): changed on the Keyboard shortcuts page, not on the settings page.</summary>
    public const string KeyboardShortcuts = "Keyboard shortcuts";

    /// <summary>How the product looks for a person (roadmap 3.11, D26): their own choices, never on the settings page.</summary>
    public const string Display = "Display";

    /// <summary>Field interviews and stops (roadmap 1.17): the basis, the review, juveniles and retention.</summary>
    public const string FieldContacts = "Field contacts";
    public const string PrintsAndExports = "Prints and exports";
    public const string RecordsRelease = "Records release";
    public const string CourtOrders = "Court orders";

    /// <summary>
    /// How long records are kept and who approves their destruction (roadmap 1.20R, D5 and D6). Changing one needs
    /// <c>retention.approve</c> besides <c>admin.config</c>, and asks for the password again.
    /// </summary>
    public const string RecordsRetention = "Records retention";

    /// <summary>The monthly NIBRS submission to the state program (roadmap 1.15).</summary>
    public const string NibrsSubmission = "NIBRS submission";
    /// <summary>The interface engine (roadmap 1G.0, D34): content, keys, tries, alerts and who puts a change live.</summary>
    public const string Interfaces = "Interfaces";

    /// <summary>State and national lookups (roadmap 1G.1): the reason, the waits, the hold and the limits.</summary>
    public const string Lookups = "Lookups";

    public const string Reports = "Reports";
    public const string Maps = "Maps";
    public const string Notices = "Notices";

    /// <summary>The search box across the indices and reports (roadmap 1.14, D19).</summary>
    public const string Search = "Search";

    /// <summary>Each user's own list of the records they opened lately (roadmap 5.1).</summary>
    public const string RecentRecords = "Recent records";

    /// <summary>What the home page tells each user (roadmap 4.4).</summary>
    public const string HomePage = "Home page";

    /// <summary>The agency's people, their units and their roles (roadmap 1.3R).</summary>
    public const string UsersAndRoles = "Users and roles";

    /// <summary>
    /// How long a session lasts (roadmap 1.5): CJIS bounds every value, and changing one needs <c>admin.users</c> besides
    /// <c>admin.config</c> (D9), because it decides who stays signed in.
    /// </summary>
    public const string SignInAndSessions = "Sign-in and sessions";

    /// <summary>
    /// The audit log's own settings (<see cref="SettingScope.Audit"/>): never on the settings page; read through
    /// <c>GetAuditSettingsQuery</c>, which no screen shows yet (roadmap 1.4 PR 6's audit viewer is the place).
    /// </summary>
    public const string Audit = "Audit";

    public const string System = "System";

    public static readonly IReadOnlyList<string> All =
        [AgencyAndState, Time, Numbering, RecordLocks, Incidents, Arrests, Names, Locations, Property, Evidence, Vehicles, Attachments, ProtectionOrders, Warrants, Cases, Citations, FieldContacts, PrintsAndExports, RecordsRelease, CourtOrders, RecordsRetention, NibrsSubmission, Interfaces, Lookups, Reports, Maps, Notices, Search, HomePage, RecentRecords, UsersAndRoles, SignInAndSessions, KeyboardShortcuts, Display, Audit, System];
}

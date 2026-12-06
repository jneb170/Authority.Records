using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>The values of <see cref="ConfigurationKeys.PseudonymOnScreens"/> (roadmap 1.27).</summary>
public static class PseudonymScreens
{
    public const string On = "On";
    public const string Off = "Off";

    /// <summary>The value in its stored form, any case; null when it is neither.</summary>
    public static string? Parse(string? value) => value?.Trim() switch
    {
        { } v when v.Equals(On, StringComparison.OrdinalIgnoreCase) => On,
        { } v when v.Equals(Off, StringComparison.OrdinalIgnoreCase) => Off,
        _ => null,
    };

    /// <summary>
    /// What the application uses: the stored value, unless it is unreadable or turns off what the state's law requires
    /// (<see cref="StateProfile.RequiresPseudonymOnInternalRecords"/>), when it is the default.
    /// </summary>
    public static string Resolve(string? stored, StateProfile state)
    {
        var parsed = Parse(stored);
        if (state.RequiresPseudonymOnInternalRecords)
            return On;
        return parsed ?? Off;
    }

    /// <summary>Why a change to text shown with a victim's details replaced is refused (roadmap 1.27).</summary>
    public const string TextWithheldMessage =
        "This text names a victim who has a pseudonym, so it is shown with their details replaced. Only a user who may see the victim's name can change it.";

    /// <summary>Whether the agency's internal screens show victim pseudonyms in place of the names.</summary>
    public static async Task<bool> IsOnAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.PseudonymOnScreens) == On;
}

/// <summary>
/// The victim pseudonyms an internal screen honours (roadmap 1.27; Texas: Code Crim. Proc. arts. 58.103(d)(1),
/// 58.153(c)(1), 58.253(c)(1)). Where the agency's screens show pseudonyms (<see cref="PseudonymScreens"/>), a query that
/// ties a person to an incident on which they have a pseudonym in force, in any role, shows the pseudonym in place of
/// their name, withholds their date of birth, address and phone, gives no id that leads to their name record, and has
/// their name replaced in free text, all as the internal prints do (<see cref="PrintPseudonyms"/>, which finds them). A
/// user holding <see cref="Permissions.RecordsPseudonym"/> (by default those assisting the investigation and the records
/// unit) sees the true name with the pseudonym beside it, and each pseudonym whose victim's true name a request showed
/// them is named on that request's audit row (<see cref="AuditScope.RecordProtectedShown"/>).
/// </summary>
/// <remarks>
/// Enforced in the queries, so the Blazor pages, the React screens and the HTTP API show the same. Read to decide, as the
/// prints are: what decides is never shown, only the pseudonym. The citation form and the prosecutor's filing packet keep
/// the true name (the owner's ruling of 6 December 2026): they do not use this.
/// </remarks>
internal sealed class ScreenPseudonyms
{
    /// <summary>Nothing to honour: the screens show true names, or no incident given has a pseudonym in force.</summary>
    public static readonly ScreenPseudonyms None = new(PrintPseudonyms.None, seesTrueName: true);

    private readonly PrintPseudonyms _pseudonyms;
    private readonly bool _seesTrueName;

    private ScreenPseudonyms(PrintPseudonyms pseudonyms, bool seesTrueName)
    {
        _pseudonyms = pseudonyms;
        _seesTrueName = seesTrueName;
    }

    /// <summary>No incident read has a pseudonym in force, or the agency's screens show true names.</summary>
    public bool IsEmpty => _pseudonyms.IsEmpty;

    /// <summary>The pseudonyms in force on <paramref name="incidentIds"/>, where the agency's screens show them.</summary>
    public static async Task<ScreenPseudonyms> LoadAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<Guid?> incidentIds, CancellationToken cancellationToken)
    {
        var ids = incidentIds.OfType<Guid>().Distinct().ToList();
        // Most records have none: one read decides that before the agency's setting is read.
        if (ids.Count == 0
            || !await db.VictimPseudonyms.AsNoTracking().ReadToDecide(db.Access)
                .AnyAsync(x => x.OwnerType == InvolvementOwnerTypes.Incident && ids.Contains(x.OwnerId) && x.WithdrawnAtUtc == null, cancellationToken)
            || !await PseudonymScreens.IsOnAsync(db, db.Access.AgencyId, cancellationToken))
            return None;
        var pseudonyms = await PrintPseudonyms.LoadAsync(db, ids.Cast<Guid?>(), cancellationToken);
        return pseudonyms.IsEmpty ? None : new ScreenPseudonyms(pseudonyms, user.HasPermission(Permissions.RecordsPseudonym));
    }

    /// <summary>What a screen about <paramref name="incidentIds"/> shows: every victim with a pseudonym on any of them.</summary>
    public ScreenSubstitution For(IEnumerable<Guid?> incidentIds) =>
        IsEmpty ? ScreenSubstitution.Nothing : new ScreenSubstitution(_pseudonyms.For(incidentIds), _seesTrueName);

    /// <inheritdoc cref="For(IEnumerable{Guid?})"/>
    public ScreenSubstitution For(Guid? incidentId) => For([incidentId]);

    /// <summary>
    /// The incidents on which the person <paramref name="nameId"/> names (resolved through merges) has a pseudonym in
    /// force, among those read.
    /// </summary>
    public IReadOnlySet<Guid> IncidentsProtecting(Guid nameId) => _pseudonyms.IncidentsProtecting(nameId);

    /// <summary>
    /// The incidents whose pseudonyms a record's people and text are shown under: an incident itself, or the incidents an
    /// arrest or citation is linked to, whatever the caller can see (the prints read them the same way).
    /// </summary>
    public static async Task<IReadOnlyList<Guid?>> IncidentsOfAsync(
        IApplicationDbContext db, string? ownerType, Guid ownerId, CancellationToken cancellationToken) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => [ownerId],
        InvolvementOwnerTypes.Arrest => (await PrintPseudonyms.IncidentsOfArrestsAsync(db, [ownerId], cancellationToken))[ownerId].Cast<Guid?>().ToList(),
        InvolvementOwnerTypes.Citation => (await PrintPseudonyms.IncidentsOfCitationsAsync(db, [ownerId], cancellationToken))[ownerId].Cast<Guid?>().ToList(),
        _ => [],
    };

    /// <summary>The incidents whose pseudonyms a narrative is shown under: those of every record it is written on.</summary>
    public static async Task<IReadOnlyList<Guid?>> IncidentsOfNarrativeAsync(
        IApplicationDbContext db, Guid narrativeId, CancellationToken cancellationToken)
    {
        var owners = await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.NarrativeId == narrativeId)
            .Select(l => new { l.OwnerType, l.OwnerId })
            .ToListAsync(cancellationToken);
        var incidents = new List<Guid?>();
        foreach (var owner in owners.Distinct())
            incidents.AddRange(await IncidentsOfAsync(db, owner.OwnerType, owner.OwnerId, cancellationToken));
        return incidents.Distinct().ToList();
    }

    /// <summary>
    /// The text to save in place of <paramref name="stored"/> when a user sends <paramref name="submitted"/> (roadmap
    /// 1.27). A screen shows a caller who may not see a victim's name the text with it replaced, so what they send back is
    /// that copy: unchanged, the stored text is kept; changed, it is refused, since saving it would put the replacements
    /// into the record and lose what they hid. Anyone else's text is saved as sent.
    /// </summary>
    /// <param name="field">The request property named in the refusal, so the form shows it on the field.</param>
    public static async Task<string?> TextToSaveAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<Guid?> incidentIds, string? stored, string? submitted,
        string field, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(stored) || string.Equals(stored, submitted, StringComparison.Ordinal))
            return submitted;
        var screen = (await LoadAsync(db, user, incidentIds, cancellationToken)).For(incidentIds);
        if (screen.SeesTrueName)
            return submitted;
        var shown = screen.Text(stored);
        if (string.Equals(shown, stored, StringComparison.Ordinal))
            return submitted;
        // What the form sends back may differ from what it was shown by line endings or surrounding spaces only.
        static string Plain(string? text) => (text ?? "").Replace("\r\n", "\n").Trim();
        if (Plain(shown) == Plain(submitted))
            return stored;
        throw new FluentValidation.ValidationException([new FluentValidation.Results.ValidationFailure(field, PseudonymScreens.TextWithheldMessage)]);
    }

    /// <summary>
    /// The person <paramref name="nameId"/> names is a victim with a pseudonym in force on <paramref name="incidentIds"/>
    /// whom the screens hide from this caller (roadmap 1.27): their row came to the caller with no name id, so a save that
    /// sends none back keeps the link rather than removing it.
    /// </summary>
    public static async Task<bool> HidesPersonAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<Guid?> incidentIds, Guid nameId, CancellationToken cancellationToken)
    {
        var screen = (await LoadAsync(db, user, incidentIds, cancellationToken)).For(incidentIds);
        return !screen.SeesTrueName && screen.Matches(nameId);
    }

}

/// <summary>What one screen shows in place of a pseudonym victim (<see cref="ScreenPseudonyms.For(IEnumerable{Guid?})"/>).</summary>
internal sealed class ScreenSubstitution
{
    public static readonly ScreenSubstitution Nothing = new(PseudonymSubstitution.Nothing, seesTrueName: true);

    private readonly PseudonymSubstitution _substitution;

    internal ScreenSubstitution(PseudonymSubstitution substitution, bool seesTrueName)
    {
        _substitution = substitution;
        SeesTrueName = seesTrueName;
    }

    /// <summary>The caller holds <see cref="Permissions.RecordsPseudonym"/>: true names are shown, and audited.</summary>
    public bool SeesTrueName { get; }

    /// <summary>
    /// The person a row names is a pseudonym victim here (by name record, resolved through merges, or by a printed full name
    /// whose date of birth does not show someone else): their pseudonym, and whether the row must hide them. A row shown
    /// to a user who sees the true name is recorded on the request's audit row. Null when they are not one.
    /// </summary>
    public Shown? Person(Guid? nameId, string? printedName = null, DateTime? dateOfBirth = null)
    {
        if (_substitution.VictimOf(nameId, printedName, dateOfBirth) is not { } victim)
            return null;
        if (SeesTrueName)
            Record(victim);
        return new Shown(victim.Pseudonym, Hide: !SeesTrueName, victim.NameCell);
    }

    /// <summary>
    /// The text as the screen shows it: the victims' names, phones, street lines and dates of birth replaced, or, for a
    /// user who sees the true name, as written, recorded on the audit row when it holds one of them. Null stays null.
    /// </summary>
    public string? Text(string? text)
    {
        if (text is null || _substitution.IsNothing)
            return text;
        var replaced = _substitution.Text(text);
        if (!SeesTrueName)
            return replaced;
        if (!string.Equals(replaced, text, StringComparison.Ordinal))
            foreach (var victim in _substitution.Victims)
                Record(victim);
        return text;
    }

    /// <summary>The person <paramref name="nameId"/> names is a pseudonym victim here; nothing is recorded on the audit row.</summary>
    public bool Matches(Guid nameId) => _substitution.VictimOf(nameId) is not null;

    /// <summary>The location or address is a victim's here, and the caller may not see it.</summary>
    public bool HidesAddress(Guid? locationId, string? address) => !SeesTrueName && _substitution.IsVictimAddress(locationId, address);

    /// <summary>The phone is a victim's here, and the caller may not see it.</summary>
    public bool HidesPhone(string? phone) => !SeesTrueName && _substitution.IsVictimPhone(phone);

    /// <summary>A person's name as matched against a victim's full names: first, middle and last, or null.</summary>
    public static string? PrintedName(string? first, string? middle, string? last) =>
        string.Join(' ', new[] { first, middle, last }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim())) is { Length: > 0 } name
            ? name
            : null;

    private static void Record(PrintPseudonyms.Victim victim)
    {
        foreach (var id in victim.PseudonymIds)
            AuditScope.Current?.RecordProtectedShown(AuditSubject.ById(AuditSubjects.VictimPseudonym, id));
    }

    /// <param name="Pseudonym">The pseudonym in force, shown beside a true name or in its place.</param>
    /// <param name="Hide">The row shows <paramref name="NameCell"/> and withholds the date of birth, address and phone.</param>
    /// <param name="NameCell">What the row shows for the name: "A.B. (pseudonym)".</param>
    public sealed record Shown(string Pseudonym, bool Hide, string NameCell);
}

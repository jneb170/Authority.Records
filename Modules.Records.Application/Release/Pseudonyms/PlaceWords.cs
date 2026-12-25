using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FluentValidation;
using FluentValidation.Results;
using FluentValidation.Validators;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>What somebody typed about a location, which can name a person: its names, its description, its comments and its one-line address.</summary>
/// <param name="FirstName">The location's <c>CommonPlaceName</c>.</param>
/// <param name="Street">Its street's name and <paramref name="City"/> its city, to tell them from what was typed in the one-line address.</param>
/// <param name="HasOtherNames">The location has names behind the first. Only a caller that has read them says so; a location has none without a first.</param>
/// <param name="HasUnreadPoint">The text of its coordinates is not a point (recorded before 1.12): it can say anything.</param>
internal readonly record struct PlaceTyped(
    Guid Id, string? FirstName, string? Description, string? Comments, string? Address, string? Street, string? City,
    bool HasOtherNames = false, bool HasUnreadPoint = false)
{
    public static PlaceTyped Of(LocationReadModel l) =>
        new(l.Id, l.CommonPlaceName, l.PlaceDescription, l.Comments, l.Address, l.StreetAddress, l.City,
            HasUnreadPoint: l.Latitude is null && !string.IsNullOrWhiteSpace(l.Coordinates));

    public static PlaceTyped Of(Location l) =>
        new(l.Id, l.CommonPlaceName, l.PlaceDescription, l.Comments, l.Address, l.StreetAddress, l.City,
            HasUnreadPoint: l.Latitude is null && !string.IsNullOrWhiteSpace(l.Coordinates));

    /// <param name="l">The location as recorded, with its names.</param>
    public static PlaceTyped Of(LocationDto l) =>
        new(l.Id, l.CommonPlaceName, l.PlaceDescription, l.Comments, l.Address, l.StreetAddress, l.City,
            HasOtherNames: l.PlaceNames.Count > 0, HasUnreadPoint: l.Latitude is null && !string.IsNullOrWhiteSpace(l.Coordinates));

    /// <summary>Something else typed about a location, which shows it as its comments (<see cref="PlaceWords.Text"/>), whatever they say.</summary>
    public static PlaceTyped Saying(Guid id, string text) => new(id, null, null, text, null, null, null);

    /// <summary>False for a plain address, which needs no look at who is protected there.</summary>
    public bool MayNameSomebody => HasOtherNames || HasUnreadPoint || !string.IsNullOrWhiteSpace(FirstName) || !string.IsNullOrWhiteSpace(Description)
        || !string.IsNullOrWhiteSpace(Comments) || AddressLines.MayHoldAPlaceName(Address, City);
}

/// <summary>
/// What the screens show one caller of what somebody typed about some places (<see cref="ScreenPseudonyms.ForPlacesAsync(Abstractions.IApplicationDbContext, Domain.Abstractions.ICurrentUserContext, IEnumerable{PlaceTyped}, CancellationToken, NameSearchScreen?)"/>;
/// roadmap 1.12, 1.27). At a protected person's own place, for a caller who may not see who they are:
/// <list type="bullet">
/// <item>a name the place has for them is left out, without a mark: the index of locations is open to many, and a mark there would point out the
/// home. The place's next name is shown first;</item>
/// <item>in its description, its comments and what is typed of its one-line address, their name is replaced by <see cref="PseudonymText.Withheld"/>, as in any
/// other text. The street, the unit, the city and the point are always shown (the owner's ruling of 7 December 2026);</item>
/// <item>in the one line that says where the place is, which stands beside whoever lives there, nothing is marked (<see cref="TextInLine"/>,
/// <see cref="AddressInLine"/>).</item>
/// </list>
/// For a caller who may see the name, everything is as recorded, and each protected person it names is recorded on the audit row.
/// <para>A save from a copy so shown goes through <see cref="SaveOf"/>, which loses nothing that was not shown.</para>
/// </summary>
internal sealed partial class PlaceWords
{
    /// <summary>Everything as recorded: the places name nobody protected, or the answer is not for a screen.</summary>
    public static readonly PlaceWords AsRecorded = new(new Dictionary<Guid, Place>(), showsNone: false);

    /// <summary>Nothing of what was typed: the caller works in no agency, whose pseudonyms decide.</summary>
    public static PlaceWords NoneShown(IEnumerable<PlaceTyped> places) => new(
        places.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => new Place([], [], [], p.Street, p.City)), showsNone: true);

    private readonly IReadOnlyDictionary<Guid, Place> _places;
    private readonly bool _showsNone;

    /// <param name="places">The places that are somebody's who is protected.</param>
    internal PlaceWords(IReadOnlyDictionary<Guid, Place> places) : this(places, showsNone: false) { }

    private PlaceWords(IReadOnlyDictionary<Guid, Place> places, bool showsNone) => (_places, _showsNone) = (places, showsNone);

    /// <param name="Names">Every name of the place, as recorded; read where somebody is hidden.</param>
    /// <param name="Hidden">The names of each protected person of the place whom the caller may not know .</param>
    /// <param name="ShownToHolder">Those of each whom they may, with the pseudonyms that protect them.</param>
    /// <param name="Street">Its street's name, which is always shown, as <paramref name="City"/> is.</param>
    internal sealed record Place(
        IReadOnlyList<string> Names, IReadOnlyList<ScreenPseudonyms.NamesAtPlace> Hidden,
        IReadOnlyList<(ScreenPseudonyms.NamesAtPlace Names, IReadOnlyList<Guid> PseudonymIds)> ShownToHolder,
        string? Street = null, string? City = null)
    {
        public bool Hides(string? text) => Hidden.Any(person => person.AreIn(text));
    }

    /// <summary>The name the place is shown by first: the first that is not hidden.</summary>
    /// <param name="commonPlaceName">The first as recorded.</param>
    public string? FirstName(Guid id, string? commonPlaceName)
    {
        if (string.IsNullOrWhiteSpace(commonPlaceName))
            return commonPlaceName;
        if (_showsNone)
            return null;
        return Recorded(id, _places.TryGetValue(id, out var place) && place.Hides(commonPlaceName)
            ? place.Names.FirstOrDefault(name => !place.Hides(name))
            : commonPlaceName);
    }

    /// <summary>The place's names without those hidden.</summary>
    public IReadOnlyList<string> Names(Guid id, IReadOnlyList<string> names)
    {
        var shown = NamesShown(id, names);
        foreach (var name in shown)
            Recorded(id, name);
        return shown;
    }

    private IReadOnlyList<string> NamesShown(Guid id, IReadOnlyList<string> names) =>
        _showsNone ? [] : _places.TryGetValue(id, out var place) ? names.Where(name => !place.Hides(name)).ToList() : names;

    /// <summary>A description or comment with the names in it replaced.</summary>
    public string? Text(Guid id, string? text) => Recorded(id, TextShown(id, text));

    /// <summary>
    /// The description as the line that says where the place is leads with it. That line stands beside people, on the page of whoever lives there first
    /// of all, where a mark would say that this is who is protected: a description with something replaced is left out, as a name of the place is.
    /// </summary>
    public string? TextInLine(Guid id, string? text) => InLine(text, Text(id, text));

    /// <inheritdoc cref="TextInLine"/>
    /// <param name="recorded">The description as recorded: one with nothing replaced is given whole, a mark that somebody typed included.</param>
    /// <param name="shown">The same as <see cref="Text"/> shows it.</param>
    internal static string? InLine(string? recorded, string? shown) => string.Equals(recorded, shown, StringComparison.Ordinal) ? shown : null;

    private string? TextShown(Guid id, string? text) =>
        string.IsNullOrWhiteSpace(text) ? text
        : _showsNone ? PseudonymText.Withheld
        : _places.TryGetValue(id, out var place) ? Without(text, place)
        : text;

    /// <summary>
    /// The one-line address: its street, unit and city as they are, and what else it says as <see cref="Text"/> shows it. Where it begins with a
    /// hidden name of the place, that is left out as the name itself is.
    /// </summary>
    public string? Address(Guid id, string? address)
    {
        var shown = AddressShown(id, address).Shown;
        if (shown is not null && _places.TryGetValue(id, out var place))
            foreach (var part in TypedIn(shown, place))
                Recorded(id, shown[part.Start..part.End]);
        return shown;
    }

    /// <summary>
    /// The one-line address in the line that says where the place is, which has no mark either (<see cref="TextInLine"/>): without a hidden name it begins
    /// with, and what it plainly says (<see cref="PlainAddress"/>) where something behind that names somebody. Null where that is neither a street nor a point,
    /// a city alone: the line then gives the street recorded for the place.
    /// </summary>
    public string? AddressInLine(Guid id, string? address)
    {
        var (shown, leftOut) = AddressShown(id, address);
        return string.Equals(shown, leftOut.Length == 0 ? address : address![leftOut.Length..].Trim(), StringComparison.Ordinal)
            ? Address(id, address)
            : PlainAddress(id, address) is { } plain && AddressLines.HasStreetOrPoint(plain) ? plain : null;
    }

    /// <summary>The address as shown, and the hidden names it began with ("Rhea's place, "). Records nothing on the audit row: for a save.</summary>
    internal (string? Shown, string LeftOut) AddressShown(Guid id, string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || !_places.TryGetValue(id, out var place))
            return (address, "");
        var typed = TypedIn(address, place);
        if (!_showsNone && !typed.Any(t => place.Hides(address[t.Start..t.End])))
            return (address, "");

        var hiddenNames = place.Names.Where(place.Hides).Select(KeyOf).ToHashSet();
        var shown = new StringBuilder();
        int start = 0, at = 0;
        foreach (var part in typed)
        {
            var text = address[part.Start..part.End];
            if (address[start..part.Start].Trim() is "" && hiddenNames.Contains(KeyOf(text)))
            {
                start = at = AddressLines.NextStart(address, part);
                continue;
            }
            shown.Append(address, at, part.Start - at).Append(_showsNone ? PseudonymText.Withheld : Without(text, place));
            at = part.End;
        }
        var result = shown.Append(address, at, address.Length - at).ToString().Trim();
        return (result.Length == 0 ? null : result, address[..start]);
    }

    /// <summary>
    /// What a one-line address says plainly: its street, unit, point, city and what follows the city, without anything that was typed about the place, a name that
    /// reads as a street or a city included. Null when it says nothing else.
    /// </summary>
    public string? PlainAddress(Guid id, string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || !_places.TryGetValue(id, out var place))
            return address;
        var typed = TypedIn(address, place);
        var plain = AddressLines.Parts(address).Except(typed).Select(p => address[p.Start..p.End].Trim()).Where(p => p.Length > 0).ToList();
        return plain.Count == 0 ? null : string.Join(", ", plain);
    }

    /// <summary>
    /// The street of a one-line address, from what it says plainly (<see cref="PlainAddress"/>); null when that has none with a house number. One without can be
    /// what the home is called ("Rhea Place").
    /// </summary>
    public string? StreetInAddress(Guid id, string? address) => PlainAddress(id, address) is { } plain
        && AddressLines.Parts(plain).FirstOrDefault(p => p is { IsStreet: true, HasHouseNumber: true }) is { } street ? plain[street.Start..street.End].Trim() : null;

    /// <summary>A text in the form a match key has, whole: a key is cut to what its column holds.</summary>
    private static string KeyOf(string? text) => string.Join(' ', LocationMatchKeyBuilder.Words(text));

    /// <summary>
    /// The parts of a one-line address that can name somebody: what was typed, and each part that reads as a street or a city and is not the place's
    /// own, since a home can be called "Rhea Place" or "Rhea Farm" as well as "Rhea's place". The place's own street and city are always shown.
    /// </summary>
    private static List<AddressLines.Part> TypedIn(string address, Place place)
    {
        var parts = AddressLines.Parts(address);
        string KeyAt(AddressLines.Part part) => KeyOf(address[part.Start..part.End]);

        var streetKey = LocationMatchKeyBuilder.Street(null, place.Street, null, null);
        bool IsOnIt(AddressLines.Part part) => part.IsStreet
            && IsOnStreet(LocationMatchKeyBuilder.Street(null, address[part.Start..part.End], null, null), place.Street);
        // With no house number, only one that says no more than the street: "Rhea Harborview Place" is a home on Harborview Ln.
        bool IsIt(AddressLines.Part part) => IsOnIt(part)
            && Crossings(address[part.Start..part.End]).Any(crossing => IsStreetAlone(LocationMatchKeyBuilder.Street(null, crossing, null, null), streetKey));
        var street = parts.FirstOrDefault(p => p.HasHouseNumber && IsOnIt(p)) ?? parts.LastOrDefault(IsIt)
            ?? parts.FirstOrDefault(p => p.IsStreet && p.HasHouseNumber);
        var city = parts.LastOrDefault(p => p != street && AddressLines.IsCityOf(address[p.Start..p.End], place.City));

        // With no street or city of its own to tell it from, a part is a name only where the place has that name.
        var names = place.Names.SelectMany(name => name.Split(',')).Select(KeyOf).ToHashSet();
        return parts.Where(p => p != street && p != city && (p.IsTyped
            || (p.IsStreet && (street is not null || streetKey is not null || names.Contains(KeyAt(p))))
            || (p.IsCity && (!string.IsNullOrWhiteSpace(place.City) || names.Contains(KeyAt(p)))))).ToList();
    }

    /// <summary>A street, with its house number or without, is this place's: with a direction or type that the place's street says elsewhere, or not at all.</summary>
    /// <param name="key"><see cref="LocationMatchKeyBuilder.Street"/> of the street as it is written in an address.</param>
    /// <param name="street">The name of the place's street.</param>
    internal static bool IsOnStreet(string? key, string? street) =>
        LocationMatchKeyBuilder.Street(null, street, null, null) is { } its && $" {key} ".Contains($" {its} ", StringComparison.Ordinal);

    /// <summary>The street without the unit on its end, and each of its streets where two cross ("15th St &amp; K Ave").</summary>
    private static IEnumerable<string> Crossings(string text)
    {
        var street = AddressLines.StreetBeforeUnit(text) ?? text;
        var words = LocationMatchKeyBuilder.Words(street);
        var and = words.ToList().IndexOf("AND");
        return and < 0 ? [street] : [street, string.Join(' ', words.Take(and)), string.Join(' ', words.Skip(and + 1))];
    }

    /// <summary>The street, with nothing before or behind its name but directions, street types and numbers.</summary>
    private static bool IsStreetAlone(string? key, string? street) =>
        street is not null && $" {key} ".Split($" {street} ", 2) is [var before, var behind]
        && $"{before} {behind}".Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            char.IsAsciiDigit(word[0]) || AddressWords.DirectionForms(word).Count > 0 || AddressWords.StreetTypeForms(word).Count > 0);

    /// <summary>The location as this caller is shown it.</summary>
    public LocationDto Shown(LocationDto location)
    {
        var names = Names(location.Id, location.PlaceNames);
        var shown = location with
        {
            CommonPlaceName = names.Count > 0 ? names[0] : null,
            PlaceNames = names,
            PlaceDescription = Text(location.Id, location.PlaceDescription),
            Comments = Text(location.Id, location.Comments),
            Address = Address(location.Id, location.Address),
            Coordinates = Text(location.Id, location.Coordinates),
        };
        if (names.Count == location.PlaceNames.Count
            && (shown.PlaceDescription, shown.Comments, shown.Address, shown.Coordinates)
                == (location.PlaceDescription, location.Comments, location.Address, location.Coordinates))
            return location;
        shown = shown with { HidesWords = true };
        return shown with { Version = location.Version == Guid.Empty ? Guid.Empty : VersionShown(location.Version, shown) };
    }

    /// <summary>
    /// The version a copy that hides something is given (<see cref="LocationDto.HidesWords"/>): it stands for the location's version and for what was shown of it. A save sends it
    /// back, so one made after more of the location came to be shown (a pseudonym withdrawn, a permission given) is refused as stale and
    /// does not take away what its form never held.
    /// </summary>
    public static Guid VersionShown(Guid contentVersion, LocationDto shown) =>
        VersionShown(contentVersion, shown.PlaceNames, shown.PlaceDescription, shown.Comments, shown.Address, shown.Coordinates);

    private static Guid VersionShown(
        Guid contentVersion, IReadOnlyList<string> names, string? description, string? comments, string? address, string? coordinates) =>
        VersionShown(contentVersion, string.Join('\u001f', new[] { description, comments, address, coordinates }.Concat(names)));

    /// <summary>The same for a copy of any record, of which <paramref name="shown"/> is what was shown in place of the words that hold a name.</summary>
    public static Guid VersionShown(Guid contentVersion, string shown)
    {
        var text = $"{contentVersion:N}\u001f{shown}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16);
        // A random version's own marks (RFC 9562, version 4), so that the version does not tell that something is hidden.
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>
    /// The version of another record that says something of a place, a hazard note, as this caller is given it: its own, or where something of
    /// <paramref name="text"/> is hidden the one that stands for what was shown (<see cref="VersionShown(Guid, string)"/>).
    /// </summary>
    internal Guid VersionOf(Guid placeId, Guid contentVersion, string? text)
    {
        var shown = TextShown(placeId, text);
        return string.Equals(shown, text, StringComparison.Ordinal) ? contentVersion : VersionShown(contentVersion, shown ?? "");
    }

    /// <summary>
    /// What to store of such a text when this caller sends it back: kept where something in it is hidden from them and it comes back as shown,
    /// and refused when they changed it. After the version was checked.
    /// </summary>
    internal string? TextToSave(Guid placeId, string? stored, string? sent, string field)
    {
        var texts = new TextsSent();
        var text = texts.Text(stored, TextShown(placeId, stored), sent, field);
        texts.EnsureNoneRefused();
        return text;
    }

    /// <summary>What a save by this caller stores of the words of <paramref name="location"/>.</summary>
    /// <param name="location">The location as it is recorded, with its names.</param>
    public Save SaveOf(Location location) => new(this, location);

    /// <summary>
    /// What to store when a caller sends a location's words back. Of what they were not shown nothing is lost: a hidden name stays at its place
    /// in the list; a text with something replaced is kept when it comes back as shown, and is not changed otherwise, since the replacement
    /// would then be stored (<see cref="PseudonymScreens.TextWithheldMessage"/>).
    /// </summary>
    internal sealed class Save(PlaceWords words, Location location)
    {
        private readonly TextsSent _texts = new();
        private bool _tooManyNames;
        private readonly IReadOnlyList<string> _namesShown = words.NamesShown(location.Id, location.AllPlaceNames);

        /// <summary>
        /// The location has names, and the caller was shown none of them: only then may a named place come without one. Anyone who was shown a name
        /// is asked for one, as at any place.
        /// </summary>
        public bool ShowsNoName => _namesShown.Count == 0 && location.AllPlaceNames.Count > 0;

        /// <summary>
        /// The names sent hold one, as a match compares them, that is none of those the caller was shown. Never decided by what is stored of them (<see cref="Names"/>): a name sent that is also a
        /// hidden one changes nothing there, and to treat it otherwise than a wrong guess would confirm it.
        /// </summary>
        public bool AddsAName(IReadOnlyList<string> sent) =>
            sent.Select(LocationMatchKeyBuilder.Text).Except(_namesShown.Select(LocationMatchKeyBuilder.Text)).Any(key => key is not null);

        /// <summary>The names to store. One sent that is also a hidden one is not taken for another: a guess at it is neither refused nor answered.</summary>
        public IReadOnlyList<string> Names(IReadOnlyList<string> sent)
        {
            var recorded = location.AllPlaceNames;
            var hidden = recorded.Except(_namesShown).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (hidden.Count == 0)
                return sent;
            // A guess counts as a name of its own: were only the right one to leave room for the rest, a full list would tell which it is.
            if (sent.Select(name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() + hidden.Count > LocationPlaceName.MaxPerLocation)
            {
                _tooManyNames = true;
                return recorded;
            }
            var kept = sent.Where(name => !hidden.Contains(name.Trim())).ToList();
            for (var i = 0; i < recorded.Count; i++)
                if (hidden.Contains(recorded[i]))
                    kept.Insert(Math.Min(i, kept.Count), recorded[i]);
            return kept;
        }

        /// <summary>
        /// The same for a form that shows and sends the first name alone: the first the caller was shown is the one it replaces. Null where they were
        /// shown every name: the location itself then knows which is the first.
        /// </summary>
        public IReadOnlyList<string>? NamesWithFirst(string? sent) =>
            _namesShown.Count == location.AllPlaceNames.Count ? null : Names(Location.WithFirstName(sent, _namesShown.Skip(1)));

        public string? Description(string? sent) => _texts.Text(
            location.PlaceDescription, words.TextShown(location.Id, location.PlaceDescription), sent, nameof(LocationContent.PlaceDescription));

        public string? Comments(string? sent) => _texts.Text(
            location.Comments, words.TextShown(location.Id, location.Comments), sent, nameof(LocationContent.Comments));

        public string? Address(string? sent) =>
            _texts.Address(location.Address, sent, address => words.AddressShown(location.Id, address), nameof(LocationContent.Address));

        /// <summary>
        /// The text of its coordinates that nobody could read: kept when it comes back as shown. A point can take its place, any other text is
        /// refused as unreadable, and it is not cleared by who was not shown all of it.
        /// </summary>
        public string? Coordinates(string? sent)
        {
            var shown = words.TextShown(location.Id, location.Coordinates);
            if (string.Equals(location.Coordinates, shown, StringComparison.Ordinal))
                return sent;
            if (string.IsNullOrWhiteSpace(sent))
                return _texts.Text(location.Coordinates, shown, sent, nameof(LocationContent.Coordinates));
            return ScreenPseudonyms.IsSentBack(shown, sent) ? location.Coordinates : sent;
        }

        /// <summary>
        /// The version to check the location at. Where something is hidden from this caller only the one of a copy that hid it is the location's
        /// (<see cref="VersionShown(Guid, LocationDto)"/>): a form opened before the pseudonym was recorded holds the location's own, and its
        /// names are not those this save would put the hidden ones back among.
        /// </summary>
        public Guid? Version(Guid? sent)
        {
            var (description, comments, address, coordinates) = (
                words.TextShown(location.Id, location.PlaceDescription), words.TextShown(location.Id, location.Comments),
                words.AddressShown(location.Id, location.Address).Shown, words.TextShown(location.Id, location.Coordinates));
            if (sent is null || (_namesShown.Count == location.AllPlaceNames.Count
                    && (description, comments, address, coordinates) == (location.PlaceDescription, location.Comments, location.Address, location.Coordinates)))
                return sent;
            return sent == VersionShown(location.ContentVersion, _namesShown, description, comments, address, coordinates) ? location.ContentVersion
                // One that is no version of the location.
                : Guid.NewGuid();
        }

        /// <summary>Refuses the save for too many names, and for each text that was changed and could not be. After the lock and the version were checked.</summary>
        public void EnsureNoneRefused()
        {
            if (_tooManyNames)
                throw new HiddenPlaceNamesException();
            _texts.EnsureNoneRefused();
        }
    }

    /// <summary>What to store of the texts a caller sends back after some of them were shown without a protected person's name.</summary>
    internal sealed class TextsSent
    {
        private readonly List<ValidationFailure> _refused = [];

        /// <summary>Refuses the save for each text that was changed and could not be. After the lock and the version were checked.</summary>
        public void EnsureNoneRefused()
        {
            if (_refused.Count > 0)
                throw new ValidationException(_refused);
        }

        /// <summary>A text with something replaced: kept when it comes back as shown, and refused when it was changed.</summary>
        public string? Text(string? stored, string? shown, string? sent, string field)
        {
            if (string.Equals(stored, shown, StringComparison.Ordinal))
                return AsSent(sent, field);
            if (!ScreenPseudonyms.IsSentBack(shown, sent))
                _refused.Add(new ValidationFailure(field, PseudonymScreens.TextWithheldMessage) { ErrorCode = PseudonymScreens.TextWithheldCode });
            return stored;
        }

        /// <summary>As <see cref="Text"/>, for a one-line address: one that was shown without the names it begins with can be changed, and begins with them again.</summary>
        /// <param name="shownOf">An address as the caller is shown it, and the hidden names it began with (<see cref="AddressShown"/>).</param>
        public string? Address(string? stored, string? sent, Func<string?, (string? Shown, string LeftOut)> shownOf, string field)
        {
            var (shown, leftOut) = shownOf(stored);
            // Only names of the place were left out, before it: a changed address begins with them again, once where a guess at them was sent too.
            if (leftOut.Length > 0 && stored![leftOut.Length..].Trim() == (shown ?? "") && !ScreenPseudonyms.IsSentBack(shown, sent))
                return string.IsNullOrWhiteSpace(sent) ? sent
                    : string.Join(", ", new[] { leftOut, sent[shownOf(sent).LeftOut.Length..] }.Select(p => p.Trim().TrimEnd(','))
                        .Where(p => p.Length > 0)) is { Length: <= LocationFieldRules.TextMaxLength } whole ? whole
                    : AsSent(sent, field);
            return Text(stored, shown, sent, field);
        }

        /// <summary>A text with nothing replaced, stored as it was sent: one that the validator let pass for the marks in it (<see cref="LocationFieldRules"/>) is too long.
        /// It is refused under the validator's own code (<c>Must</c>): the audit row of any other text too long keeps that.</summary>
        public string? AsSent(string? sent, string field)
        {
            if (sent?.Length > LocationFieldRules.TextMaxLength)
                _refused.Add(new ValidationFailure(field, $"The text must not exceed {LocationFieldRules.TextMaxLength} characters.")
                {
                    ErrorCode = nameof(PredicateValidator<object, object>),
                });
            return sent;
        }
    }

    /// <summary>Records each protected person whom <paramref name="shown"/> names to a caller who may know them.</summary>
    private string? Recorded(Guid id, string? shown)
    {
        if (shown is not null && _places.TryGetValue(id, out var place))
            foreach (var person in place.ShownToHolder)
                if (person.Names.AreIn(shown))
                    foreach (var pseudonym in person.PseudonymIds)
                        AuditScope.Current?.RecordProtectedShown(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonym));
        return shown;
    }

    /// <summary>
    /// The text with each hidden name in it replaced: the whole names first, then any words that hold one as a place's name would
    /// (<see cref="ScreenPseudonyms.NamesAtPlace.AreIn"/>). A text in which one is still found, spelled in a way this does not take apart, is withheld whole.
    /// </summary>
    private static string Without(string text, Place place)
    {
        if (!place.Hides(text))
            return text;

        var words = Word().Matches(text);
        var marked = new bool[words.Count];
        for (var size = LongestName; size > 0; size--)
            Mark(size, window => place.Hidden.Any(person => person.Are(window)));
        for (var size = 1; size <= LongestName; size++)
            Mark(size, place.Hides);

        var shown = new StringBuilder(text.Length);
        var at = 0;
        for (var i = 0; i < words.Count; i++)
        {
            if (!marked[i])
                continue;
            shown.Append(text, at, words[i].Index - at).Append(PseudonymText.Withheld);
            while (i + 1 < words.Count && marked[i + 1] && !Between(i).Contains('\n'))
                i++;
            at = words[i].Index + words[i].Length;
        }
        var result = shown.Append(text, at, text.Length - at).ToString();
        // A digit where a replacement stands, so that the words around it are not read as one.
        return place.Hides(result.Replace(PseudonymText.Withheld, " 0 ", StringComparison.Ordinal)) ? PseudonymText.Withheld : result;

        string Between(int i) => text[(words[i].Index + words[i].Length)..words[i + 1].Index];

        void Mark(int size, Func<string, bool> names)
        {
            for (var i = 0; i + size <= words.Count; i++)
                if (!marked.AsSpan(i, size).Contains(true) && names(text[words[i].Index..(words[i + size - 1].Index + words[i + size - 1].Length)]))
                    marked.AsSpan(i, size).Fill(true);
        }
    }

    /// <summary>How many words of a text are read together as one name ("de la Cruz Garcia").</summary>
    private const int LongestName = 4;

    /// <summary>A word, with what is written inside it: "O'Neil", "Garcia-Lopez". Not a full stop, which can part two sentences.</summary>
    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+(?:['\u2019\-][\p{L}\p{M}\p{N}]+)*")]
    private static partial Regex Word();
}

using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>An address that a record copied with a person.</summary>
/// <param name="NameId">The person's name record, where the copy says which.</param>
/// <param name="LocationId">The location it was copied from, where the copy says which.</param>
internal readonly record struct CopiedAddress(Guid? NameId, Guid? LocationId, string? Text);

/// <summary>
/// What the screens show one caller of the addresses that records copied with their people (<see cref="ScreenPseudonyms.ForCopiedAddressesAsync(Abstractions.IApplicationDbContext, Domain.Abstractions.ICurrentUserContext, IEnumerable{CopiedAddress}, CancellationToken)"/>;
/// roadmap 1.12, 1.27). A copy begins with the name of the place, and somebody else can live in the home of a protected person: that
/// person's name is left out of the copy as <see cref="PlaceWords"/> leaves it out of the place's own address. The person a copy is of keeps their own name.
/// <para>
/// A copy is decided by the location it says it was taken from and by every place it plainly is, whoever's copy it is: the page keeps the location beside an address
/// that was typed over with another one. One that says no location is also decided by those the person's name record has as an address, now or before; for one that
/// does, another home of the person's could take the city of this one for a name.
/// </para>
/// <para>A save from a copy so shown goes through <see cref="SaveOf"/>, which loses nothing that was not shown.</para>
/// </summary>
/// <param name="places">The places of each copy, beside the location that it says.</param>
internal sealed class CopiedAddressWords(PlaceWords words, ILookup<CopiedAddress, Guid> places)
{
    /// <summary>Every copy as it was taken: no copy names anybody protected, or the answer is not for a screen.</summary>
    public static readonly CopiedAddressWords AsRecorded = new(PlaceWords.AsRecorded, Array.Empty<Guid>().ToLookup(_ => default(CopiedAddress)));

    /// <summary>
    /// The places of a copy, in an order of their own: first the one whose hidden name <paramref name="address"/> begins with, so that it is left out whole and no
    /// second record of the same address marks a word of it.
    /// </summary>
    private IEnumerable<Guid> PlacesOf(CopiedAddress copy, string? address) =>
        (copy.LocationId is { } location ? places[copy].Append(location) : places[copy]).Distinct()
            .OrderByDescending(place => words.AddressShown(place, address).LeftOut.Length).ThenBy(place => place);

    /// <summary>The address as shown. Each protected person whom it names to a caller who may know them is recorded on the audit row.</summary>
    public string? Address(CopiedAddress copy) => Address(copy, copy.Text);

    /// <summary>The same for what a record's own pseudonyms leave of the address.</summary>
    /// <param name="copy">The copy as it is recorded.</param>
    public string? Address(CopiedAddress copy, string? left) => PlacesOf(copy, left).Aggregate(left, (shown, place) => words.Address(place, shown));

    /// <summary>An arrest's or a citation's copy of its person as shown.</summary>
    /// <returns>The copy, and what stands for its addresses in the version it is given (<see cref="PlaceWords.VersionShown(Guid, string)"/>); null where it hides nothing.</returns>
    public (NameSnapshotDto? Copy, string? AddressesShown) Shown(NameSnapshotDto? copy)
    {
        if (copy is null)
            return (null, null);
        var shown = copy with { PrimaryAddress = Of(copy.PrimaryAddress), SecondaryAddress = Of(copy.SecondaryAddress) };
        return shown == copy ? (copy, null) : (shown, InVersion(shown.PrimaryAddress?.Address, shown.SecondaryAddress?.Address));

        NameSnapshotAddressDto? Of(NameSnapshotAddressDto? address)
        {
            if (address is null || Address(new CopiedAddress(copy.SourceNameId, address.LocationId, address.Address)) is var text && text == address.Address)
                return address;
            // Nothing is left of one that was only the hidden name: no address, as the copy says of any other without one.
            return text is null && address.LocationId is null && address.LocationRecordNumber is null ? null : address with { Address = text };
        }
    }

    private static string InVersion(string? primary, string? secondary) => $"{primary}\u001f{secondary}";

    /// <summary>An address as shown where the copy is, and the hidden names it began with. Records nothing on the audit row.</summary>
    private (string? Shown, string LeftOut) ShownOf(CopiedAddress copy, string? address)
    {
        var (shown, leftOut) = (address, "");
        foreach (var place in PlacesOf(copy, address))
        {
            var (next, names) = words.AddressShown(place, shown);
            if (names.Length > 0)
                // Up to where they end in the whole address.
                leftOut = address!.EndsWith(shown!, StringComparison.Ordinal) ? address[..(address.Length - shown!.Length + names.Length)] : leftOut + names;
            shown = next;
        }
        return (shown, leftOut);
    }

    /// <summary>What a save by this caller stores of the addresses on a record's copy of its person.</summary>
    /// <param name="stored">The copy as it is recorded; null when the record has none yet.</param>
    public Save SaveOf(NameSnapshotDto? stored) => new(this, stored);

    /// <inheritdoc cref="SaveOf"/>
    /// <param name="user">Who saves. One who is not known is taken for somebody who may see nobody's name.</param>
    public static async Task<Save> SaveOfAsync(
        IApplicationDbContext db, ICurrentUserContext? user, NameSnapshotDto? stored, CancellationToken cancellationToken) =>
        (stored is null ? AsRecorded : await ScreenPseudonyms.ForCopiedAddressesAsync(
            db, user ?? new NullCurrentUserContext(), new[] { stored }, cancellationToken)).SaveOf(stored);

    /// <summary>
    /// What to store when a caller sends a copy's addresses back, as the arrest and citation pages do with every save. Of what they were not shown nothing is
    /// lost (<see cref="PlaceWords.TextsSent"/>): an address that comes back as shown is kept, and one that was corrected begins with the hidden name again.
    /// </summary>
    internal sealed class Save(CopiedAddressWords words, NameSnapshotDto? stored)
    {
        private readonly PlaceWords.TextsSent _texts = new();

        /// <summary>
        /// The version to check the record at. Where something is hidden from this caller only the one of a copy that hid it is the record's, as on a
        /// location (<see cref="PlaceWords.Save.Version"/>): a form opened before the pseudonym was recorded, or before it was withdrawn, holds another address
        /// than the one this save would take its own for.
        /// </summary>
        public Guid? Version(Guid contentVersion, Guid? sent)
        {
            string? Shown(NameSnapshotAddressDto? address) => words.ShownOf(CopyOf(address), address?.Address).Shown;
            var (primary, secondary) = (Shown(stored?.PrimaryAddress), Shown(stored?.SecondaryAddress));
            if (sent is null || (primary, secondary) == (stored?.PrimaryAddress?.Address, stored?.SecondaryAddress?.Address))
                return sent;
            return sent == PlaceWords.VersionShown(contentVersion, InVersion(primary, secondary)) ? contentVersion
                // One that is no version of the record.
                : Guid.NewGuid();
        }

        /// <summary>The copy to store.</summary>
        public NameSnapshotInput Kept(NameSnapshotInput sent) => sent with
        {
            PrimaryAddress = Address(stored?.PrimaryAddress, sent.PrimaryAddress, nameof(NameSnapshotInput.PrimaryAddress)),
            SecondaryAddress = Address(stored?.SecondaryAddress, sent.SecondaryAddress, nameof(NameSnapshotInput.SecondaryAddress)),
        };

        /// <inheritdoc cref="PlaceWords.TextsSent.EnsureNoneRefused"/>
        public void EnsureNoneRefused() => _texts.EnsureNoneRefused();

        private CopiedAddress CopyOf(NameSnapshotAddressDto? address) => new(stored?.SourceNameId, address?.LocationId, address?.Address);

        private NameSnapshotAddressDto? Address(NameSnapshotAddressDto? was, NameSnapshotAddressDto? sent, string which)
        {
            // The path the validator gives the same field (NameSnapshotInputValidator).
            var field = $"AtTimeOfName.{which}.{nameof(NameSnapshotAddressDto.Address)}";
            // An address of another location, or of none, is another address: all there is to say of it was sent.
            var text = was is null || sent?.LocationId != was.LocationId || IsElsewhere(words.ShownOf(CopyOf(was), was.Address).Shown, sent?.Address)
                ? _texts.AsSent(sent?.Address, field)
                : _texts.Address(was.Address, sent?.Address, address => words.ShownOf(CopyOf(was), address), field);
            return sent is not null ? sent with { Address = text } : text is null ? null : was;
        }

        /// <summary>
        /// The address was typed over with one that says neither its street nor its number ("77 Oak St, Allen", "General Delivery, Plano"). The form keeps the
        /// location it came from beside it, but the name of that place in front of it would say something untrue. Where either is still there, it is taken for a correction.
        /// One that had neither ("Allen, TX") is told by what it began with: behind it stands the city, which another address can have too.
        /// </summary>
        /// <param name="shown">The address as the caller was shown it: what is hidden of it decides nothing that they could notice.</param>
        private static bool IsElsewhere(string? shown, string? sent)
        {
            if (string.IsNullOrWhiteSpace(sent) || sent.Contains(PseudonymText.Withheld, StringComparison.Ordinal))
                return false;
            var street = AddressLines.StreetNames(shown).ToHashSet();
            if (street.Count == 0)
                return !FirstWords(shown).Intersect(FirstWords(sent)).Any();
            var streetSent = AddressLines.StreetNames(sent).ToList();
            // One with no street that it is plainly ("Harborview, Plano") can still say its name.
            return !street.Overlaps(streetSent.Count > 0 ? streetSent
                : AddressLines.Parts(sent).Where(p => p.IsTyped).SelectMany(p => LocationMatchKeyBuilder.Words(sent[p.Start..p.End])));
        }

        private static IReadOnlyList<string> FirstWords(string? address) => AddressLines.Parts(address).FirstOrDefault() is { } first
            ? AddressLines.TellingWords(address![first.Start..first.End].Replace(PseudonymText.Withheld, " ", StringComparison.Ordinal)) : [];
    }
}

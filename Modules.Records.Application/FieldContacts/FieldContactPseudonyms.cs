using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// Victim pseudonyms on field contacts (roadmap 1.27; 1.17, D18). A contact has no victim of its own, but it says which
/// incidents it is linked to, so someone on it who is a victim with a pseudonym in force on one of them is shown by the
/// pseudonym wherever the contact is shown: its own view, a list row, a report's section and a name's links. The same answer
/// everywhere, or one screen would give the name another replaces. A vehicle that leads back to them (the owner's ruling of 23
/// December 2026) is shown without its record, plate or VIN, and no search by them finds the contact. As on every screen, a holder of
/// <see cref="Permissions.RecordsPseudonym"/> whose scope covers those incidents sees the true name, which is audited.
/// </summary>
internal static class FieldContactPseudonyms
{
    /// <summary>
    /// Why a change of who is identified on the contact is refused while someone on it is hidden from the caller: the same
    /// answer whoever is named, so a guess at the hidden person is never confirmed.
    /// </summary>
    public const string PeopleWithheldMessage =
        "Someone on this contact is a victim who has a pseudonym. Only a user who may see the victim's name can change which name records its people are linked to.";

    /// <summary>
    /// Why a change of which vehicle records are on the contact, or of a hidden vehicle's plate, is refused while a vehicle on it is
    /// hidden from the caller: the same answer whichever is sent.
    /// </summary>
    public const string VehiclesWithheldMessage =
        "A vehicle on this contact leads back to a victim who has a pseudonym. Only a user who may see the victim's name can change the vehicle records on it, or that vehicle's plate.";

    /// <summary>Why a save is refused that leaves out a line holding what was hidden from the caller, or does not say which line is it.</summary>
    public const string LineHeldMessage =
        "A victim on this contact has a pseudonym, and what is left out here holds details of theirs that you were not shown. Only a user who may see the victim's name can remove it.";

    /// <summary>The code of a refusal that a pseudonym is the reason for (<see cref="TieHeldMessage"/>, and a move of anyone on the contact).</summary>
    public const string HeldCode = "field-contact.pseudonym";

    public const string TieHeldMessage =
        "A victim on this incident has a pseudonym, which the contact shows because it is linked to it. Only a user who may see the victim's name can take the link away.";

    /// <summary>
    /// The incidents whose pseudonyms the contact is shown under: those it is linked to, whatever the caller can see. Not those
    /// of an arrest it is linked to: an arrest's own screen shows its arrestee's name beside its incidents (the ruling of 6
    /// December 2026), and the contact names the arrest only.
    /// </summary>
    public static IReadOnlyList<Guid?> IncidentsOf(FieldContact contact) => contact.Links
        .Where(l => l.RecordType == InvolvementOwnerTypes.Incident).Select(l => (Guid?)l.RecordId).ToList();

    public static async Task<ScreenSubstitution> ForAsync(
        IApplicationDbContext db, ICurrentUserContext user, FieldContact contact, CancellationToken cancellationToken)
    {
        var incidents = IncidentsOf(contact);
        return (await ScreenPseudonyms.LoadAsync(db, user, incidents, cancellationToken)).For(incidents);
    }

    /// <summary>How <paramref name="person"/> is shown under <paramref name="screen"/>, found by their name record or the copy kept of it.</summary>
    public static ScreenSubstitution.Shown? ShownAs(ScreenSubstitution screen, FieldContactPerson person) =>
        screen.Person(person.NameId,
            person.Snapshot is { } copy ? ScreenSubstitution.PrintedName(copy.FirstName, copy.MiddleName, copy.LastOrBusinessName) : null,
            person.Snapshot?.DateOfBirth);

    /// <summary>
    /// Whether <paramref name="vehicle"/> is withheld under <paramref name="screen"/>: the records tie it to a victim shown by a
    /// pseudonym (<see cref="ScreenSubstitution.HidesVehicle"/>), or someone hidden on this contact was in it, by the copy kept of them alone too.
    /// </summary>
    /// <param name="people">Everyone on the contact.</param>
    public static bool HidesVehicle(ScreenSubstitution screen, IEnumerable<FieldContactPerson> people, FieldContactVehicle vehicle) =>
        screen.HidesVehicle(vehicle.VehicleId, vehicle.PlateNumber, vehicle.Snapshot?.Vin)
        || people.Any(p => p.InVehicleLineId == vehicle.Id && ShownAs(screen, p) is { Hide: true });

    /// <summary>The lines of a contact that a pseudonym hides from the caller.</summary>
    internal sealed record HiddenLines(IReadOnlySet<Guid> Persons, IReadOnlySet<Guid> Vehicles);

    /// <summary>
    /// Those of <paramref name="contacts"/> that hide someone, or a vehicle that leads back to them, from the caller, each with the
    /// lines hidden (roadmap 1.17 PR 4c). A lookup by who or what is on a contact takes it before it counts or pages: a contact
    /// found by the person it would then show by a pseudonym, or by the vehicle they were in, would say who the pseudonym stands for.
    /// </summary>
    /// <param name="contacts">Contacts the caller may see (<c>WhereVisibleTo</c>).</param>
    public static async Task<IReadOnlyDictionary<Guid, HiddenLines>> HiddenLinesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IQueryable<FieldContact> contacts, CancellationToken cancellationToken)
    {
        var hidden = new Dictionary<Guid, HiddenLines>();
        // Few contacts are tied to an incident that hides anyone from the caller, so only those are read.
        if (await ScreenPseudonyms.IncidentsHidingTextAsync(db, user, cancellationToken) is not { } hiding)
            return hidden;
        var held = contacts.Where(c => c.Links.Any(l => l.RecordType == InvolvementOwnerTypes.Incident && hiding.Contains(l.RecordId)));
        var people = (await held.SelectMany(c => c.Persons, (c, p) => p).ToListAsync(cancellationToken)).ToLookup(p => p.FieldContactId);
        var vehicles = (await held.SelectMany(c => c.Vehicles, (c, v) => v).ToListAsync(cancellationToken)).ToLookup(v => v.FieldContactId);
        var ids = people.Select(p => p.Key).Union(vehicles.Select(v => v.Key)).ToList();
        if (ids.Count == 0)
            return hidden;
        // With every incident it is linked to, as its own view and its row are shown (IncidentsOf).
        var incidents = (await contacts.Where(c => ids.Contains(c.Id))
                .SelectMany(c => c.Links, (c, l) => new { l.FieldContactId, l.RecordType, l.RecordId })
                .Where(l => l.RecordType == InvolvementOwnerTypes.Incident).ToListAsync(cancellationToken))
            .ToLookup(l => l.FieldContactId, l => (Guid?)l.RecordId);
        var screens = await ScreenPseudonyms.LoadAsync(db, user, incidents.SelectMany(i => i), cancellationToken);
        foreach (var contact in ids)
        {
            var screen = screens.For(incidents[contact]);
            // A caller who sees the true names here hides nobody, and nothing is recorded as shown until a row shows it.
            if (screen.IsNothing || screen.SeesTrueName)
                continue;
            var lines = new HiddenLines(
                people[contact].Where(p => ShownAs(screen, p) is { Hide: true }).Select(p => p.Id).ToHashSet(),
                vehicles[contact].Where(v => HidesVehicle(screen, people[contact], v)).Select(v => v.Id).ToHashSet());
            if (lines.Persons.Count > 0 || lines.Vehicles.Count > 0)
                hidden[contact] = lines;
        }
        return hidden;
    }

    /// <summary>
    /// Whether an incident's pseudonyms hold the contact's tie to it for the caller: they may not see the true names there, so
    /// they may not take away what hides them here either (<see cref="TieHeldMessage"/>). Asked of the incident alone, so the
    /// answer says nothing of who is on the contact.
    /// </summary>
    public static bool HoldsTie(ScreenPseudonyms pseudonyms, Guid incidentId) => !pseudonyms.For(incidentId).SeesTrueName;

    /// <summary>Refuses to take away a tie to an incident that <see cref="HoldsTie"/>.</summary>
    public static async Task EnsureMayUnlinkAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid incidentId, CancellationToken cancellationToken)
    {
        if (HoldsTie(await ScreenPseudonyms.LoadAsync(db, user, [incidentId], cancellationToken), incidentId))
            throw new DomainException(HeldCode, TieHeldMessage);
    }

    /// <summary>
    /// What a save keeps of a contact shown to the caller with a victim's details replaced. A text sent back as shown keeps what
    /// is stored, and a changed one is refused; a person hidden from them and sent back with no name record keeps it
    /// (<see cref="HiddenNameIds"/>); nobody else on the contact is linked to another record; a vehicle that leads back to the
    /// victim keeps its record and plate (<see cref="Holds(FieldContactVehicle)"/>); and no line that holds what was hidden is left
    /// out (<see cref="EnsureLinesKept"/>).
    /// </summary>
    internal sealed class Kept(ScreenSubstitution screen, IReadOnlyList<FieldContactPerson> hidden, IReadOnlyList<FieldContactVehicle> hiddenVehicles)
    {
        /// <summary>For a contact that hides nothing from the caller, or one being made.</summary>
        public static readonly Kept AsSent = new(ScreenSubstitution.Nothing, [], []);

        /// <summary>
        /// The line is a vehicle the caller was shown without its record and plate: a save keeps both, since
        /// <see cref="EnsureVehiclesUnchanged"/> has refused any sent for it.
        /// </summary>
        public bool Holds(FieldContactVehicle line) => hiddenVehicles.Contains(line);

        /// <summary>Name records on the contact that a pseudonym hides from the caller.</summary>
        public IReadOnlySet<Guid> HiddenNameIds { get; } = hidden.Where(p => p.NameId is not null).Select(p => p.NameId!.Value).ToHashSet();

        /// <summary>The text to save for <paramref name="submitted"/>, where <paramref name="stored"/> is what the same line holds.</summary>
        /// <param name="field">Its path in the entry, for a refusal.</param>
        public string? Text(string? stored, string? submitted, string field) =>
            ScreenPseudonyms.TextToSave(screen, stored, submitted, $"{nameof(UpdateFieldContactCommand.Details)}.{field}");

        /// <summary>
        /// Refuses a save that would lose what the caller was not shown: a hidden person or vehicle, or a person, vehicle or action
        /// whose text names the victim, that <paramref name="saved"/> no longer has, or a hidden person taken out of a hidden vehicle
        /// they were in, which may be all that hides it. A line sent without its id that its record does not
        /// find either is a new one, and the old one is gone with what it held.
        /// </summary>
        public void EnsureLinesKept(FieldContact existing, FieldContactDetails saved)
        {
            if (screen.IsNothing || screen.SeesTrueName)
                return;
            bool Screened(string? text) => !string.Equals(screen.Text(text), text, StringComparison.Ordinal);
            void Ensure(bool kept, string field)
            {
                if (!kept)
                    throw new ValidationException([new ValidationFailure($"{nameof(UpdateFieldContactCommand.Details)}.{field}", LineHeldMessage)]);
            }
            Ensure(existing.Persons.Where(l => hidden.Contains(l) || Screened(l.DescriptionAtTime)).All(l => saved.Persons.Any(p => p.LineId == l.Id)),
                nameof(FieldContactEntry.Persons));
            Ensure(hidden.Where(l => hiddenVehicles.Any(v => v.Id == l.InVehicleLineId)).All(l =>
                    saved.Persons.Any(p => p.LineId == l.Id && p.VehicleNumber is { } n && saved.Vehicles.ElementAtOrDefault(n - 1)?.LineId == l.InVehicleLineId)),
                nameof(FieldContactEntry.Persons));
            Ensure(existing.Vehicles.Where(l => hiddenVehicles.Contains(l) || Screened(l.Description)).All(l => saved.Vehicles.Any(v => v.LineId == l.Id)), nameof(FieldContactEntry.Vehicles));
            // Stop data goes with the kind (FieldContact.Update), so a stop that holds hidden words stays one.
            Ensure(existing.StopData is not { } stop || saved.Kind == FieldContactKind.MotorVehicleStop
                || !(Screened(stop.ContrabandDescription) || Screened(stop.OffenseText)), nameof(FieldContactEntry.Kind));
            Ensure(existing.Actions.Where(l => Screened(l.Basis)).All(l => saved.Actions.Any(a => a.ActionId == l.ActionId)), nameof(FieldContactEntry.Actions));
        }
    }

    /// <summary>What <paramref name="entry"/> may not change of what was hidden; refuses one that links someone to another record meanwhile.</summary>
    public static async Task<Kept> KeepHiddenAsync(
        IApplicationDbContext db, ICurrentUserContext user, FieldContact contact, FieldContactEntry entry, CancellationToken cancellationToken)
    {
        var screen = await ForAsync(db, user, contact, cancellationToken);
        if (screen.IsNothing || screen.SeesTrueName)
            return Kept.AsSent;
        var hidden = contact.Persons.Where(p => ShownAs(screen, p) is { Hide: true }).ToList();
        if (hidden.Count > 0)
            EnsurePeopleUnchanged(contact, hidden, entry);
        var vehicles = contact.Vehicles.Where(v => HidesVehicle(screen, contact.Persons, v)).ToList();
        if (vehicles.Count > 0)
            EnsureVehiclesUnchanged(contact, vehicles, entry);
        return new Kept(screen, hidden, vehicles);
    }

    /// <summary>
    /// The stop data to save for what the caller sent, as <see cref="Kept.Text"/> has it: a text shown with a victim's details
    /// replaced and sent back so keeps what is recorded, and a change of it is refused.
    /// </summary>
    public static async Task<FieldContactStopData> KeepHiddenAsync(
        IApplicationDbContext db, ICurrentUserContext user, FieldContact contact, FieldContactStopData sent, CancellationToken cancellationToken)
    {
        var screen = await ForAsync(db, user, contact, cancellationToken);
        return screen.IsNothing || screen.SeesTrueName ? sent : sent with
        {
            ContrabandDescription = ScreenPseudonyms.TextToSave(screen, contact.StopData?.ContrabandDescription, sent.ContrabandDescription,
                $"{FieldContactStopData.Part}.{nameof(sent.ContrabandDescription)}"),
            OffenseText = ScreenPseudonyms.TextToSave(screen, contact.StopData?.OffenseText, sent.OffenseText,
                $"{FieldContactStopData.Part}.{nameof(sent.OffenseText)}"),
        };
    }

    /// <summary>
    /// Whether the caller may move the contact's person <paramref name="lineId"/> to another name record: false for one hidden
    /// from them, who is to be answered as not there. While someone else on it is hidden nobody is moved, whichever record is
    /// named (<see cref="PeopleWithheldMessage"/>), since "already on this contact" would confirm a guess at who that is.
    /// </summary>
    public static async Task<bool> MayMoveAsync(
        IApplicationDbContext db, ICurrentUserContext user, FieldContact contact, Guid lineId, CancellationToken cancellationToken)
    {
        var screen = await ForAsync(db, user, contact, cancellationToken);
        var hidden = contact.Persons.Where(p => ShownAs(screen, p) is { Hide: true }).Select(p => p.Id).ToList();
        if (hidden.Contains(lineId))
            return false;
        return hidden.Count == 0 ? true : throw new DomainException(HeldCode, PeopleWithheldMessage);
    }

    /// <summary>Every name record sent is one the contact shows the caller, on the line it was on.</summary>
    private static void EnsurePeopleUnchanged(FieldContact contact, List<FieldContactPerson> hidden, FieldContactEntry entry)
    {
        for (var i = 0; i < entry.Persons.Count; i++)
        {
            var sent = entry.Persons[i];
            if (sent.NameId is { } nameId
                && !contact.Persons.Any(l => l.NameId == nameId && !hidden.Contains(l) && (sent.LineId is null || sent.LineId == l.Id)))
                throw new ValidationException([new ValidationFailure(
                    $"{nameof(UpdateFieldContactCommand.Details)}.{nameof(entry.Persons)}[{i}].{nameof(sent.NameId)}", PeopleWithheldMessage)]);
        }
    }

    /// <summary>
    /// Every vehicle record sent is one the contact shows the caller, on the line it was on, and a hidden vehicle is sent back with
    /// no plate, as it was shown.
    /// </summary>
    private static void EnsureVehiclesUnchanged(FieldContact contact, List<FieldContactVehicle> hidden, FieldContactEntry entry)
    {
        for (var i = 0; i < entry.Vehicles.Count; i++)
        {
            var sent = entry.Vehicles[i];
            var field = hidden.Any(l => l.Id == sent.LineId) && !(string.IsNullOrWhiteSpace(sent.PlateNumber) && string.IsNullOrWhiteSpace(sent.PlateStateCode))
                ? nameof(sent.PlateNumber)
                : sent.VehicleId is { } vehicleId
                    && !contact.Vehicles.Any(l => l.VehicleId == vehicleId && !hidden.Contains(l) && (sent.LineId is null || sent.LineId == l.Id))
                    ? nameof(sent.VehicleId) : null;
            if (field is not null)
                throw new ValidationException([new ValidationFailure(
                    $"{nameof(UpdateFieldContactCommand.Details)}.{nameof(entry.Vehicles)}[{i}].{field}", VehiclesWithheldMessage)]);
        }
    }
}

using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// Victim pseudonyms on field contacts (roadmap 1.27; 1.17, D18). A contact has no victim of its own, but it says which
/// incidents, arrests and citations it is linked to, so someone on it who is a victim with a pseudonym in force on one of those incidents, or on
/// an incident one of those arrests or citations is on (the owner's rulings of 23 and 24 December 2026), is shown by the
/// pseudonym wherever the contact is shown: its own view, a list row, a report's section and a name's links. The same answer
/// everywhere, or one screen would give the name another replaces. A vehicle that leads back to them (the owner's ruling of 23
/// December 2026) is shown without its record, plate or VIN, and no search by them finds the contact. As on every screen, a holder of
/// <see cref="Permissions.RecordsPseudonym"/> whose scope covers those incidents sees the true name, which is audited.
/// </summary>
/// <remarks>
/// Whoever may change a contact may be unable to open the incident, and is then told of no pseudonym (1.27, D26). So what refuses a save of the
/// contact speaks, as its screen does, of someone who is not shown, and never of a victim or a pseudonym.
/// </remarks>
internal static class FieldContactPseudonyms
{
    /// <summary>
    /// Why a change of who is identified on the contact is refused while someone on it is hidden from the caller: the same
    /// answer whoever is named, so a guess at the hidden person is never confirmed.
    /// </summary>
    public const string PeopleWithheldMessage =
        "Someone on this contact is not shown to you. Only a user who may see their name can change which name records its people are linked to.";

    /// <summary>
    /// Why a change of which vehicle records are on the contact, or of a hidden vehicle's plate, is refused while a vehicle on it is
    /// hidden from the caller: the same answer whichever is sent.
    /// </summary>
    public const string VehiclesWithheldMessage =
        "A vehicle on this contact leads back to someone who is not shown to you. Only a user who may see their name can change the vehicle records on it, or that vehicle's plate.";

    /// <summary>Why a save is refused that leaves out a line holding what was hidden from the caller, or does not say which line is it.</summary>
    public const string LineHeldMessage =
        "What is left out here holds details of someone who is not shown to you. Only a user who may see their name can remove it.";

    /// <summary>Why a change to a text shown with a victim's details replaced is refused.</summary>
    public const string TextWithheldMessage =
        "This text names someone who is not shown to you, so it is shown in part. Only a user who may see their name can change it.";

    /// <summary>The code of a refusal that a pseudonym is the reason for (<see cref="TieHeldMessage"/>, and a move of anyone on the contact).</summary>
    public const string HeldCode = "field-contact.pseudonym";

    public const string TieHeldMessage =
        "A victim on this incident has a pseudonym, which the contact shows because it is linked to it. Only a user who may see the victim's name can take the link away.";

    /// <summary>
    /// As <see cref="TieHeldMessage"/>, for an arrest or a citation. The caller may read that record and not the incident, so it speaks of what the
    /// contact already says is kept from them, whether a person, a vehicle or a detail in a text, and never of a report. A detail in the
    /// reason of a lock takeover is kept from them by the notice and the audit log, not by the contact's page.
    /// </summary>
    public const string RecordTieHeldMessage =
        "Something on this contact is kept from you, and this link is what keeps it so. Only a user who may see it can take the link away.";

    /// <summary>
    /// The incidents whose pseudonyms the contact is shown under, whatever the caller can see: those it is linked to and those of the
    /// arrests and citations it is linked to (<see cref="PrintPseudonyms.IncidentsOfContactsAsync"/>).
    /// </summary>
    public static Task<IReadOnlyList<Guid?>> IncidentsOfAsync(IApplicationDbContext db, FieldContact contact, CancellationToken cancellationToken) =>
        ScreenPseudonyms.IncidentsOfAsync(db, FieldContact.RecordType, contact.Id, cancellationToken);

    public static async Task<ScreenSubstitution> ForAsync(
        IApplicationDbContext db, ICurrentUserContext user, FieldContact contact, CancellationToken cancellationToken)
    {
        var incidents = await IncidentsOfAsync(db, contact, cancellationToken);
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
    /// <param name="contacts">Contacts the caller may see (<c>WhereVisibleTo</c>), or could but that one is deleted (<c>WhereReadableDeletedOrNot</c>).</param>
    public static async Task<IReadOnlyDictionary<Guid, HiddenLines>> HiddenLinesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IQueryable<FieldContact> contacts, CancellationToken cancellationToken)
    {
        var hidden = new Dictionary<Guid, HiddenLines>();
        if (await TiedToHidingAsync(db, user, contacts, cancellationToken) is not { } held)
            return hidden;
        var people = (await held.SelectMany(c => c.Persons, (c, p) => p).ToListAsync(cancellationToken)).ToLookup(p => p.FieldContactId);
        var vehicles = (await held.SelectMany(c => c.Vehicles, (c, v) => v).ToListAsync(cancellationToken)).ToLookup(v => v.FieldContactId);
        var ids = people.Select(p => p.Key).Union(vehicles.Select(v => v.Key)).ToList();
        if (ids.Count == 0)
            return hidden;
        var screens = await ScreensAsync(db, user, ids, cancellationToken);
        foreach (var contact in ids)
        {
            var screen = screens(contact);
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
    /// Those of <paramref name="contacts"/> whose own page keeps anything from the caller (<see cref="Withholds"/>), a victim's details in a text included. For
    /// an answer that says something of a contact beside a name, as a court order does: whichever part the page replaces, that name would say who it stands for.
    /// </summary>
    /// <param name="contacts">As <see cref="HiddenLinesAsync"/> has it.</param>
    public static async Task<IReadOnlySet<Guid>> WithholdingAsync(
        IApplicationDbContext db, ICurrentUserContext user, IQueryable<FieldContact> contacts, CancellationToken cancellationToken)
    {
        if (await TiedToHidingAsync(db, user, contacts, cancellationToken) is not { } held)
            return new HashSet<Guid>();
        var found = await held.ToListAsync(cancellationToken);
        if (found.Count == 0)
            return new HashSet<Guid>();
        var screens = await ScreensAsync(db, user, found.Select(c => c.Id).ToList(), cancellationToken);
        // Why its lock was taken over is not on its page, so what that keeps back is not asked; why it was put on hold is.
        var holds = await HoldReasonsAsync(db, found.Select(c => c.Id).ToList(), cancellationToken);
        return found.Where(c => Withholds(screens(c.Id), c, holds[c.Id])).Select(c => c.Id).ToHashSet();
    }

    /// <summary>What each of <paramref name="contacts"/> is shown under: every incident its own view and its row are.</summary>
    private static async Task<Func<Guid, ScreenSubstitution>> ScreensAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<Guid> contacts, CancellationToken cancellationToken)
    {
        var incidents = await PrintPseudonyms.IncidentsOfContactsAsync(db, contacts, cancellationToken);
        var screens = await ScreenPseudonyms.LoadAsync(db, user, incidents.Values.SelectMany(i => i).Cast<Guid?>(), cancellationToken);
        return contact => screens.For(incidents[contact].Cast<Guid?>());
    }

    /// <summary>
    /// Those of <paramref name="contacts"/> tied to an incident that hides anyone from the caller, or to an arrest or a citation on one: few are, so only
    /// those are read. Null when no incident does.
    /// </summary>
    private static async Task<IQueryable<FieldContact>?> TiedToHidingAsync(
        IApplicationDbContext db, ICurrentUserContext user, IQueryable<FieldContact> contacts, CancellationToken cancellationToken)
    {
        if (await ScreenPseudonyms.IncidentsHidingTextAsync(db, user, cancellationToken) is not { } hiding)
            return null;
        var arrests = (await db.IncidentArrestLinks.AsNoTracking().Where(l => hiding.Contains(l.IncidentId))
                .Select(l => l.ArrestId).ToListAsync(cancellationToken))
            .Union(await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
                .Where(a => a.PrimaryIncidentId != null && hiding.Contains(a.PrimaryIncidentId.Value)).Select(a => a.Id).ToListAsync(cancellationToken))
            .ToList();
        var citations = await db.IncidentCitationLinks.AsNoTracking().Where(l => hiding.Contains(l.IncidentId))
            .Select(l => l.CitationId).Distinct().ToListAsync(cancellationToken);
        return contacts.Where(c => c.Links.Any(l => (l.RecordType == InvolvementOwnerTypes.Incident && hiding.Contains(l.RecordId))
            || (l.RecordType == InvolvementOwnerTypes.Arrest && arrests.Contains(l.RecordId))
            || (l.RecordType == InvolvementOwnerTypes.Citation && citations.Contains(l.RecordId))));
    }

    /// <summary>
    /// The contact's ties that a pseudonym holds for the caller: they may not see the true names on an incident, so they may not take away
    /// what hides them here either (<see cref="TieHeldMessage"/>). A tie to an incident is held whoever is on the contact. One to an arrest or
    /// a citation is held only while it is what keeps something on the contact from the caller: nothing else ties the contact to that incident, and
    /// <see cref="Withholds"/>. The caller may be unable to open the incident, and a hold on a contact that keeps nothing from them would say
    /// that the record is on one with a victim to protect (1.27, D26).
    /// </summary>
    /// <param name="pseudonyms">Loaded for every incident the contact is shown under (<see cref="IncidentsOfAsync"/>).</param>
    public static async Task<IReadOnlySet<(string RecordType, Guid RecordId)>> HeldTiesAsync(
        IApplicationDbContext db, ScreenPseudonyms pseudonyms, FieldContact contact, CancellationToken cancellationToken)
    {
        if (pseudonyms.IsEmpty)
            return new HashSet<(string, Guid)>();
        var under = await UnderAsync(db, [contact], cancellationToken);
        var beside = await ReasonsBesideAsync(db, [contact.Id], cancellationToken);
        bool Holds(FieldContactLink tie) => under(tie).Any(incident => tie.RecordType == InvolvementOwnerTypes.Incident
            ? !pseudonyms.For(incident).SeesTrueName
            : Withholds(pseudonyms.For(incident), contact, beside[contact.Id]) && !contact.Links.Any(other => other != tie && under(other).Contains(incident)));
        return contact.Links.Where(Holds).Select(l => (l.RecordType, l.RecordId)).ToHashSet();
    }

    /// <summary>The incidents each tie of <paramref name="contacts"/> puts its contact under (<see cref="PrintPseudonyms.IncidentsOfLinksAsync"/>).</summary>
    private static async Task<Func<FieldContactLink, IReadOnlyList<Guid>>> UnderAsync(
        IApplicationDbContext db, IReadOnlyCollection<FieldContact> contacts, CancellationToken cancellationToken)
    {
        var incidentsOf = await PrintPseudonyms.IncidentsOfLinksAsync(
            db, contacts.SelectMany(c => c.Links).Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken);
        return tie => incidentsOf(tie.RecordType, tie.RecordId);
    }

    /// <summary>Refuses to take away a tie that a pseudonym holds (<see cref="HeldTiesAsync"/>).</summary>
    public static async Task EnsureMayUnlinkAsync(
        IApplicationDbContext db, ICurrentUserContext user, FieldContact contact, string recordType, Guid recordId, CancellationToken cancellationToken)
    {
        var pseudonyms = await ScreenPseudonyms.LoadAsync(db, user, await IncidentsOfAsync(db, contact, cancellationToken), cancellationToken);
        if ((await HeldTiesAsync(db, pseudonyms, contact, cancellationToken)).Contains((recordType, recordId)))
            throw new DomainException(HeldCode, recordType == InvolvementOwnerTypes.Incident ? TieHeldMessage : RecordTieHeldMessage);
    }

    /// <summary>
    /// What taking an arrest or a citation off <paramref name="incidentIds"/> asks of the contacts linked to it, before the caller saves
    /// (<c>ArrestPseudonyms.LeaveIncidentsAsync</c>, <c>CitationPseudonyms.LeaveIncidentsAsync</c>): those that keep something from the caller under one of those incidents, and that
    /// nothing else ties to it, would then show it, so they are answered and the caller is to be refused. With none, a form loaded from a contact that leaves an incident
    /// with it is stale from here on; a contact something else ties to all of them is only held as it was read, so that a save at the same moment which takes that other tie away conflicts with this one.
    /// </summary>
    /// <param name="pseudonyms">Loaded for the incidents left.</param>
    /// <returns>The contacts that hold the record where it is.</returns>
    public static async Task<IReadOnlyList<Guid>> LeaveIncidentsAsync(
        IApplicationDbContext db, ScreenPseudonyms pseudonyms, string recordType, Guid recordId, IReadOnlyCollection<Guid> incidentIds,
        CancellationToken cancellationToken)
    {
        // Whatever the caller can read, a deleted one too: whoever may delete it may restore it.
        var contacts = await db.FieldContacts.ReadToDecide(db.Access)
            .Where(c => c.Links.Any(l => l.RecordType == recordType && l.RecordId == recordId)).ToListAsync(cancellationToken);
        if (contacts.Count == 0)
            return [];
        var under = await UnderAsync(db, contacts, cancellationToken);
        var leaves = contacts.ToDictionary(c => c, c => incidentIds
            .Where(id => !c.Links.Any(l => l.RecordId != recordId && under(l).Contains(id))).ToList());
        var beside = await ReasonsBesideAsync(db, contacts.Select(c => c.Id).ToList(), cancellationToken);
        var holding = contacts.Where(c => leaves[c].Any(id => Withholds(pseudonyms.For(id), c, beside[c.Id]))).Select(c => c.Id).ToList();
        if (holding.Count > 0)
            return holding;
        foreach (var contact in contacts)
            if (leaves[contact].Any(id => !pseudonyms.For(id).IsNothing))
                contact.MarkContentChanged();
            else
                db.TouchConcurrencyToken(contact);
        return [];
    }

    /// <summary>
    /// Whether the caller sees any of the contacts that hold a record where it is (<see cref="LeaveIncidentsAsync"/>): a refusal speaks of
    /// a field contact only then.
    /// </summary>
    public static Task<bool> ShowsAnyAsync(IApplicationDbContext db, IReadOnlyList<Guid> holding, CancellationToken cancellationToken) =>
        db.FieldContacts.AsNoTracking().WhereVisibleTo(db.Access).AnyAsync(c => holding.Contains(c.Id) && !c.IsDeleted, cancellationToken);

    /// <summary>
    /// The reasons typed about each of the contacts that are kept beside it, by its id, whatever the caller may read of them: only to decide,
    /// never to show. Why its lock was taken over (<see cref="LockTakeoverRows.ReasonsAsync"/>): whoever lost it is told that under the same
    /// pseudonyms (<c>GetLockTakeoverNoticeHandler</c>), and the audit log withholds it. And why it was put on hold or let go
    /// (<see cref="HoldReasonsAsync"/>), which its page and the retention queue show under them.
    /// </summary>
    private static async Task<ILookup<Guid, string>> ReasonsBesideAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> contacts, CancellationToken cancellationToken)
    {
        var takeovers = await LockTakeoverRows.ReasonsAsync(db, contacts, cancellationToken);
        var holds = await HoldReasonsAsync(db, contacts, cancellationToken);
        return contacts.SelectMany(id => takeovers[id].Concat(holds[id]), (id, reason) => (id, reason)).ToLookup(r => r.id, r => r.reason);
    }

    /// <summary>The reasons typed on the holds of each of the contacts, released ones included (D19).</summary>
    private static async Task<ILookup<Guid, string>> HoldReasonsAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> contacts, CancellationToken cancellationToken) =>
        (await db.FieldContactHolds.AsNoTracking().Where(h => contacts.Contains(h.FieldContactId))
            .Select(h => new { h.FieldContactId, h.Reason, h.ReleaseReason }).ToListAsync(cancellationToken))
        .SelectMany(h => new[] { h.Reason, h.ReleaseReason }, (h, reason) => (h.FieldContactId, reason))
        .Where(r => !string.IsNullOrEmpty(r.reason)).ToLookup(r => r.FieldContactId, r => r.reason!);

    /// <summary>What is typed on the contact and its lines, which a screen shows with a victim's details replaced.</summary>
    internal static IEnumerable<string?> TextsOn(FieldContact contact) =>
    [
        contact.LocationDetail, contact.LegalBasis, contact.Narrative, contact.ReturnReason, contact.DeleteReason,
        contact.StopData?.ContrabandDescription, contact.StopData?.OffenseText,
        .. contact.Persons.Select(p => p.DescriptionAtTime), .. contact.Actions.Select(a => a.Basis),
        .. contact.Vehicles.SelectMany(v => new[] { v.Description, v.Snapshot?.Features }),
    ];

    /// <summary>
    /// Whether the contact, shown under <paramref name="screen"/>, keeps anything from the caller: a person, a vehicle, or a victim's details in a
    /// text or on someone else's copy.
    /// </summary>
    /// <param name="reasonsBeside">The reasons typed about the contact that are kept beside it (<see cref="ReasonsBesideAsync"/>).</param>
    private static bool Withholds(ScreenSubstitution screen, FieldContact contact, IEnumerable<string> reasonsBeside)
    {
        if (screen.IsNothing || screen.SeesTrueName)
            return false;
        var texts = TextsOn(contact).Concat(reasonsBeside);
        return texts.Any(screen.MatchesText)
            || contact.Persons.Any(p => ShownAs(screen, p) is { Hide: true }
                // As the copy is shown (GetReportPersonsHandler.Screen): an address that is not the victim's may be shown in part.
                || !string.Equals(screen.Address(p.Snapshot?.Address), p.Snapshot?.Address, StringComparison.Ordinal) || screen.HidesPhone(p.Snapshot?.Phone))
            || contact.Vehicles.Any(v => HidesVehicle(screen, contact.Persons, v));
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
            ScreenPseudonyms.TextToSave(screen, stored, submitted, $"{nameof(UpdateFieldContactCommand.Details)}.{field}", TextWithheldMessage);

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
                $"{FieldContactStopData.Part}.{nameof(sent.ContrabandDescription)}", TextWithheldMessage),
            OffenseText = ScreenPseudonyms.TextToSave(screen, contact.StopData?.OffenseText, sent.OffenseText,
                $"{FieldContactStopData.Part}.{nameof(sent.OffenseText)}", TextWithheldMessage),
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

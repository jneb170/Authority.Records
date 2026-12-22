using FluentValidation;
using FluentValidation.Results;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// Victim pseudonyms on field contacts (roadmap 1.27; 1.17, D18). A contact has no victim of its own, but it says which
/// incidents it is linked to, so someone on it who is a victim with a pseudonym in force on one of them is shown by the
/// pseudonym wherever the contact is shown: its own view, a list row, a report's section and a name's links. The same answer
/// everywhere, or one screen would give the name another replaces. As on every screen, a holder of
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
    /// What a save keeps of a contact shown to the caller with a victim's details replaced. A text sent back as shown keeps what
    /// is stored, and a changed one is refused; a person hidden from them and sent back with no name record keeps it
    /// (<paramref name="HiddenNameIds"/>); and nobody else on the contact is linked to another record.
    /// </summary>
    public sealed record Kept(FieldContactEntry Entry, IReadOnlySet<Guid> HiddenNameIds);

    public static async Task<Kept> KeepHiddenAsync(
        IApplicationDbContext db, ICurrentUserContext user, FieldContact contact, FieldContactEntry entry, CancellationToken cancellationToken)
    {
        var screen = await ForAsync(db, user, contact, cancellationToken);
        if (screen.IsNothing || screen.SeesTrueName)
            return new Kept(entry, new HashSet<Guid>());

        const string Details = nameof(UpdateFieldContactCommand.Details);
        string? Text(string? stored, string? submitted, string field) =>
            ScreenPseudonyms.TextToSave(screen, stored, submitted, $"{Details}.{field}");

        var hidden = contact.Persons.Where(p => ShownAs(screen, p) is { Hide: true }).ToList();
        if (hidden.Count > 0)
            EnsurePeopleUnchanged(contact, hidden, entry);

        return new Kept(entry with
        {
            LocationDetail = Text(contact.LocationDetail, entry.LocationDetail, nameof(entry.LocationDetail)),
            LegalBasis = Text(contact.LegalBasis, entry.LegalBasis, nameof(entry.LegalBasis)),
            Narrative = Text(contact.Narrative, entry.Narrative, nameof(entry.Narrative)),
            Persons = entry.Persons.Select((p, i) => p with
            {
                DescriptionAtTime = Text(contact.Persons.FirstOrDefault(l => l.Id == p.LineId)?.DescriptionAtTime, p.DescriptionAtTime,
                    $"{nameof(entry.Persons)}[{i}].{nameof(p.DescriptionAtTime)}"),
            }).ToList(),
            Vehicles = entry.Vehicles.Select((v, i) => v with
            {
                Description = Text(contact.Vehicles.FirstOrDefault(l => l.Id == v.LineId)?.Description, v.Description,
                    $"{nameof(entry.Vehicles)}[{i}].{nameof(v.Description)}"),
            }).ToList(),
            Actions = entry.Actions.Select((a, i) => a with
            {
                Basis = Text(contact.Actions.FirstOrDefault(l => l.ActionId == a.ActionId)?.Basis, a.Basis,
                    $"{nameof(entry.Actions)}[{i}].{nameof(a.Basis)}"),
            }).ToList(),
        }, hidden.Where(p => p.NameId is not null).Select(p => p.NameId!.Value).ToHashSet());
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
}

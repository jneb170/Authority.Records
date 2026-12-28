using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Application.Warrants;

/// <summary>
/// Victim pseudonyms on warrants (roadmap 1.27 and 1.16). A warrant has no victim of its own, but it says which incident, case, citation or arrest it goes
/// with, so what somebody typed on it about a victim with a pseudonym in force there is shown under that pseudonym, by the rule every screen goes by
/// (<see cref="ScreenPseudonyms"/>). Two things stand whoever reads it, because an officer serves it: the person wanted is always named, and where they are a
/// victim there themselves the warrant does not say which incident or case it came from (<see cref="ScreenPseudonyms.ForNaming"/>); and a street stays in a
/// caution, in the bond's note and in where service was tried. The numbers the court gave stay too: whoever confirms the warrant with the court asks by them.
/// </summary>
/// <remarks>
/// The arrest that served it and the citation it came from stay named even then: their own screens name that person already (the owner's rulings of 6 and
/// 7 December 2026). Whoever may change a warrant may be unable to open the incident, and is then told of no pseudonym (1.27, D26): what refuses a save speaks of
/// someone who is not shown.
/// </remarks>
internal sealed class WarrantPseudonyms
{
    /// <summary>The code of each refusal here that is not of one field.</summary>
    public const string HeldCode = "warrant.pseudonym";

    /// <summary>Why a link is refused: the same answer whoever the warrant is for, so that no guess at whom a pseudonym stands for is confirmed.</summary>
    public const string LinkMessage =
        "Someone on that record is not shown to you. Only a user who may see their name can link a warrant to it.";

    public const string UnlinkMessage =
        "Something on this warrant is kept from you, and this link is what keeps it so. Only a user who may see it can take the link away.";

    /// <summary>Why the person wanted is not changed: the same answer whoever is named, as <see cref="LinkMessage"/>.</summary>
    public const string SubjectMessage =
        "Someone on a record this warrant goes with is not shown to you. Only a user who may see their name can change whom the warrant is for.";

    /// <summary>Why a change to a text shown with a victim's details replaced is refused.</summary>
    public const string TextMessage =
        "This text names someone who is not shown to you, so it is shown in part. Only a user who may see their name can change it.";

    public const string ChargeMessage =
        "A charge on this warrant names someone who is not shown to you, so it is shown in part. Only a user who may see their name can change it or take it off.";

    private readonly TiedPseudonyms _tied;

    private WarrantPseudonyms(TiedPseudonyms tied) => _tied = tied;

    /// <param name="alsoLinks">Links a save would add, to be asked about with <see cref="HidesAnyone(string, Guid)"/>.</param>
    public static async Task<WarrantPseudonyms> LoadAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<Warrant> warrants, CancellationToken cancellationToken,
        IEnumerable<(string RecordType, Guid RecordId)>? alsoLinks = null) =>
        new(await TiedPseudonyms.LoadAsync(db, user, [.. warrants.SelectMany(LinksOf), .. alsoLinks ?? []], warrants.Select(w => w.SubjectNameId), cancellationToken));

    /// <summary>Every record that a warrant says it goes with, one of an entry since withdrawn too: it is still shown.</summary>
    private static IEnumerable<(string RecordType, Guid RecordId)> LinksOf(Warrant warrant)
    {
        if (warrant.IncidentId is { } incident)
            yield return (InvolvementOwnerTypes.Incident, incident);
        if (warrant.CitationId is { } citation)
            yield return (InvolvementOwnerTypes.Citation, citation);
        if (warrant.CaseId is { } onCase)
            yield return (AttachmentOwnerTypes.Case, onCase);
        foreach (var arrest in warrant.Services.Select(s => s.ArrestId).OfType<Guid>().Distinct())
            yield return (InvolvementOwnerTypes.Arrest, arrest);
    }

    /// <summary>How the warrant is shown to the caller.</summary>
    /// <param name="isTold"><inheritdoc cref="ScreenPseudonyms.ForNaming" path="/param[@name='isTold']"/></param>
    public Shown For(Warrant warrant, bool isTold = true) => Under(warrant, _tied.IncidentsOf(LinksOf(warrant)), isTold);

    private Shown Under(Warrant warrant, IEnumerable<Guid> incidents, bool isTold = false) => new(_tied, _tied.ForNaming(incidents,
        [(warrant.SubjectNameId, warrant.SubjectNameAsOnWarrant, warrant.SubjectDateOfBirthOnWarrant?.ToDateTime(TimeOnly.MinValue))], [], isTold));

    /// <summary>The record leads to an incident on which a victim's name is hidden from the caller.</summary>
    public bool HidesAnyone(string recordType, Guid recordId) => _tied.HidesAnyone([(recordType, recordId)]);

    /// <summary>As <see cref="HidesAnyone(string, Guid)"/>, of any record the warrant goes with.</summary>
    public bool HidesAnyone(Warrant warrant) => _tied.HidesAnyone(LinksOf(warrant));

    /// <summary>What a warrant shows one caller under the pseudonyms.</summary>
    internal sealed class Shown(TiedPseudonyms tied, NamingScreen screen)
    {
        /// <summary>
        /// The link leads to an incident that hides the person wanted, so the warrant does not show it; never one to a record whose own screens name them.
        /// </summary>
        public bool Hides(string recordType, Guid recordId) =>
            recordType is InvolvementOwnerTypes.Incident or AttachmentOwnerTypes.Case && screen.HidesAny(tied.IncidentsOf(recordType, recordId));

        /// <summary>What somebody typed.</summary>
        public string? Text(string? text) => screen.Typed.Text(text);

        /// <summary>What tells the officer who serves it what to expect, and where, or where the person must not go on bond: as <see cref="Text"/>, but a street stays.</summary>
        public string? Caution(string? text) => screen.Typed.KeepingStreets.Text(text);

        /// <summary>Where service was tried or made: the address stays, and what else is typed there is as in <see cref="Caution"/>.</summary>
        public string? Place(string? address) => screen.Typed.KeepingStreets.Address(address);

        /// <summary>A case number that somebody typed beside a charge, which can be the number of the report that the warrant does not say it goes with.</summary>
        public string? Number(string? number) => screen.Numbered.Text(number);

        /// <summary>The text to save for one that the caller was shown as <paramref name="shownAs"/> gives it.</summary>
        internal string? ToSave(string? stored, string? submitted, string field, Func<string?, string?> shownAs) => ScreenPseudonyms.TextToSave(
            screen.Typed, stored, submitted, $"{nameof(UpdateWarrantCommand.Details)}.{field}", TextMessage, PseudonymScreens.TextWithheldCode, shownAs);

        /// <summary>Something typed on the warrant is not shown to the caller as it stands.</summary>
        /// <param name="takeovers">Why its lock was taken over, which is kept beside it.</param>
        public bool Withholds(Warrant w, IEnumerable<string> takeovers)
        {
            if (screen.Typed.IsNothing || screen.Typed.SeesTrueName)
                return false;
            var entries = w.Confirmations.Concat<WarrantHistoryEntry>(w.ServiceAttempts).Concat(w.Locates).Concat(w.Services).Concat(w.StatusEntries)
                .Concat(w.SecondPartyChecks).Concat(w.Validations).Concat(w.StateFileEntries);
            string?[] texts =
            [
                w.ExtraditionLimits, w.NotEnteredReason, w.PaperLocation, w.Notes, w.SealedReason, w.DeleteReason,
                .. w.Charges.Select(c => c.OffenseText), .. entries.Select(e => e.WithdrawReason),
                .. w.Confirmations.SelectMany(c => new[] { c.WithWhom, c.Note }), .. w.Locates.SelectMany(l => new[] { l.HoldingReference, l.Pickup }),
                .. w.Services.Select(s => s.Note), .. w.StatusEntries.Select(s => s.Note), .. w.SecondPartyChecks.Select(c => c.Note),
                .. w.Validations.SelectMany(v => new[] { v.Contact, v.Note }), .. w.StateFileEntries.Select(e => e.Note),
                .. w.SubjectRelinks.Select(r => r.Reason), .. takeovers,
            ];
            return texts.Any(t => t != Text(t)) || w.Charges.Any(c => c.OriginalCaseNumber != Number(c.OriginalCaseNumber))
                || w.ServiceAttempts.Select(a => a.Note).Append(w.CautionNote).Append(w.BondNote).Any(t => t != Caution(t))
                || w.ServiceAttempts.Select(a => a.AddressTried).Concat(w.Services.Select(s => s.Place)).Any(t => t != Place(t));
        }
    }

    /// <summary>
    /// The details to save where the caller was shown the warrant with a victim's details replaced: a text sent back as it was shown keeps what is recorded,
    /// and a changed one is refused (<see cref="ScreenPseudonyms.TextToSave"/>). While anybody is hidden from the caller on a record the warrant goes with, the
    /// person wanted is changed to nobody else: the warrant would stop saying where it came from for the right name, and only for that.
    /// </summary>
    public static async Task<WarrantDetails> KeepHiddenAsync(
        IApplicationDbContext db, ICurrentUserContext user, Warrant warrant, WarrantDetails sent, CancellationToken cancellationToken)
    {
        var pseudonyms = await LoadAsync(db, user, [warrant], cancellationToken);
        if (!pseudonyms.HidesAnyone(warrant))
            return sent;
        if (sent.SubjectNameId != warrant.SubjectNameId || !ScreenPseudonyms.IsSentBack(warrant.SubjectNameAsOnWarrant, sent.SubjectNameAsOnWarrant)
            || sent.SubjectDateOfBirthOnWarrant != warrant.SubjectDateOfBirthOnWarrant)
            throw new DomainException(HeldCode, SubjectMessage);
        var shown = pseudonyms.For(warrant, isTold: false);
        return sent with
        {
            Charges = Charges(shown, warrant, sent.Charges),
            BondNote = shown.ToSave(warrant.BondNote, sent.BondNote, nameof(sent.BondNote), shown.Caution),
            CautionNote = shown.ToSave(warrant.CautionNote, sent.CautionNote, nameof(sent.CautionNote), shown.Caution),
            ExtraditionLimits = shown.ToSave(warrant.ExtraditionLimits, sent.ExtraditionLimits, nameof(sent.ExtraditionLimits), shown.Text),
            // Kept only while the warrant is not entered in the state file: whoever says that it is sends none.
            NotEnteredReason = sent.StateFileOwner == WarrantStateFileOwner.NotEntered
                ? shown.ToSave(warrant.NotEnteredReason, sent.NotEnteredReason, nameof(sent.NotEnteredReason), shown.Text)
                : sent.NotEnteredReason,
            PaperLocation = shown.ToSave(warrant.PaperLocation, sent.PaperLocation, nameof(sent.PaperLocation), shown.Text),
            Notes = shown.ToSave(warrant.Notes, sent.Notes, nameof(sent.Notes), shown.Text),
        };
    }

    /// <summary>
    /// The charges to save. One sent names no charge of the warrant's, so one whose offense or case number was shown with something replaced is found by what was
    /// shown of both, and every such charge must come back: one left out, or with another offense or number, would lose what the caller was not shown.
    /// </summary>
    private static IReadOnlyList<WarrantChargeInput> Charges(Shown shown, Warrant warrant, IReadOnlyList<WarrantChargeInput> sent)
    {
        var saved = sent.ToList();
        var replaced = warrant.Charges.OrderBy(c => c.Sequence)
            .Select(c => (Charge: c, Offense: shown.Text(c.OffenseText), Number: shown.Number(c.OriginalCaseNumber)))
            .Where(c => c.Offense != c.Charge.OffenseText || c.Number != c.Charge.OriginalCaseNumber);
        foreach (var alike in replaced.GroupBy(c => (ScreenPseudonyms.Plain(c.Offense), ScreenPseudonyms.Plain(c.Number)), c => c.Charge))
        {
            var charges = alike.ToList();
            var back = Enumerable.Range(0, sent.Count)
                .Where(i => (ScreenPseudonyms.Plain(sent[i].OffenseText), ScreenPseudonyms.Plain(sent[i].OriginalCaseNumber)) == alike.Key).ToList();
            if (back.Count < charges.Count)
                throw Refused(ChargeMessage);
            // Several can be shown alike. Sent in another order, their codes tell which is which; once those of one are changed, only the order does, which a form keeps.
            foreach (var (charge, place) in charges.Zip(ByCodes(charges, back) ?? back))
                saved[place] = saved[place] with { OffenseText = charge.OffenseText, OriginalCaseNumber = charge.OriginalCaseNumber };
        }
        // Something was replaced when the form was opened and is not now, as ScreenPseudonyms.TextToSave has it for any other text.
        if (WithheldIn(saved.SelectMany(c => new[] { c.OffenseText, c.OriginalCaseNumber }))
            > WithheldIn(warrant.Charges.SelectMany(c => new[] { c.OffenseText, c.OriginalCaseNumber })))
            throw Refused(PseudonymScreens.TextOutdatedMessage);
        return saved;

        // Where each charge was sent, told by its codes, or null when one of them came back with its own on none.
        List<int>? ByCodes(List<WarrantCharge> charges, List<int> back)
        {
            var (left, places) = (back.ToList(), new List<int>());
            foreach (var charge in charges)
            {
                var found = left.FindIndex(i => (sent[i].ChargeId, sent[i].Counts, sent[i].NcicOffenseCode) == (charge.ChargeId, charge.Counts, charge.NcicOffenseCode));
                if (found < 0)
                    return null;
                places.Add(left[found]);
                left.RemoveAt(found);
            }
            return places;
        }
        static int WithheldIn(IEnumerable<string?> texts) => texts.Sum(ScreenPseudonyms.WithheldIn);
        static ValidationException Refused(string message) => new([new ValidationFailure($"{nameof(UpdateWarrantCommand.Details)}.{nameof(WarrantDetails.Charges)}", message)
        {
            ErrorCode = PseudonymScreens.TextWithheldCode
        }]);
    }

    /// <summary>
    /// Of the links that the caller could be shown (<paramref name="shown"/>), those that they are, which a save of <paramref name="sent"/> may change. Refused
    /// where it names a record that hides anybody from them, unless they were shown the warrant linked to it: alike whoever the warrant is for, and where it is linked
    /// to it already. And where it takes away a link that hides somebody while something typed on the warrant is kept from them, which it would then show.
    /// Where neither is refused, a form that shows a pseudonym is stale from here on if it lost the link that gave it.
    /// </summary>
    public static async Task<WarrantLinks> LinksToChangeAsync(
        IApplicationDbContext db, ICurrentUserContext user, Warrant warrant, WarrantLinks shown, (Guid? IncidentId, Guid? CitationId, Guid? CaseId) sent,
        CancellationToken cancellationToken)
    {
        (string RecordType, Guid? Now, Guid? Sent, IReadOnlyDictionary<Guid, long> Shown)[] links =
        [
            (InvolvementOwnerTypes.Incident, warrant.IncidentId, sent.IncidentId, shown.Incidents),
            (InvolvementOwnerTypes.Citation, warrant.CitationId, sent.CitationId, shown.Citations),
            (AttachmentOwnerTypes.Case, warrant.CaseId, sent.CaseId, shown.Cases),
        ];
        var pseudonyms = await LoadAsync(db, user, [warrant], cancellationToken,
            links.Where(l => l.Sent is not null).Select(l => (l.RecordType, l.Sent!.Value)));
        if (pseudonyms._tied.Screens.IsEmpty)
            return shown;
        var screen = pseudonyms.For(warrant, isTold: false);
        bool IsShown((string RecordType, Guid? Now, Guid? Sent, IReadOnlyDictionary<Guid, long> Shown) link) =>
            link.Now is { } id && link.Shown.ContainsKey(id) && !screen.Hides(link.RecordType, id);

        foreach (var link in links)
            if (link.Sent is { } id && !(id == link.Now && IsShown(link)) && pseudonyms.HidesAnyone(link.RecordType, id)
                // One that they cannot open is answered as any other they cannot.
                && await WarrantRules.IsLinkableAsync(db, link.RecordType, id, cancellationToken))
                throw new DomainException(HeldCode, LinkMessage);

        var taken = links.Where(l => IsShown(l) && l.Sent != l.Now).Select(l => (l.RecordType, l.Now!.Value)).ToList();
        var left = pseudonyms._tied.IncidentsOf(taken).Except(pseudonyms._tied.IncidentsOf(LinksOf(warrant).Except(taken)))
            .Where(incident => !pseudonyms._tied.Screens.For(incident).IsNothing).ToList();
        if (left.Count > 0)
        {
            var takeovers = (await LockTakeoverRows.ReasonsAsync(db, [warrant.Id], cancellationToken))[warrant.Id].ToList();
            if (left.Any(incident => pseudonyms.Under(warrant, [incident]).Withholds(warrant, takeovers)))
                throw new DomainException(HeldCode, UnlinkMessage);
            warrant.MarkContentChanged();
        }
        return shown with
        {
            Incidents = shown.Incidents.Where(l => !screen.Hides(InvolvementOwnerTypes.Incident, l.Key)).ToDictionary(),
            Cases = shown.Cases.Where(l => !screen.Hides(AttachmentOwnerTypes.Case, l.Key)).ToDictionary(),
        };
    }

    /// <summary>
    /// What taking an arrest or a citation off <paramref name="incidentIds"/> asks of the warrants that go with it, before the caller saves
    /// (<c>ArrestPseudonyms.LeaveIncidentsAsync</c>, <c>CitationPseudonyms.LeaveIncidentsAsync</c>), as <c>FieldContactPseudonyms.LeaveIncidentsAsync</c> asks it of
    /// the field contacts: one that keeps something typed on it from the caller, and that nothing else ties to the incident, would then show it.
    /// </summary>
    /// <returns>The warrants that hold the record where it is; with none, a form loaded from one that leaves an incident with it is stale from here on.</returns>
    public static async Task<IReadOnlyList<Guid>> LeaveIncidentsAsync(
        IApplicationDbContext db, ICurrentUserContext user, string recordType, Guid recordId, IReadOnlyCollection<Guid> incidentIds,
        CancellationToken cancellationToken)
    {
        // Whatever the caller can read, a deleted or a sealed one too: it may be restored, or unsealed.
        var warrants = await db.Warrants.ReadToDecide(db.Access)
            .Where(w => recordType == InvolvementOwnerTypes.Arrest ? w.Services.Any(s => s.ArrestId == recordId) : w.CitationId == recordId)
            .ToListAsync(cancellationToken);
        if (warrants.Count == 0)
            return [];
        var pseudonyms = await LoadAsync(db, user, warrants, cancellationToken);
        var takeovers = await LockTakeoverRows.ReasonsAsync(db, warrants.Select(w => w.Id).ToList(), cancellationToken);
        var leaves = warrants.ToDictionary(w => w, w => incidentIds
            .Except(pseudonyms._tied.IncidentsOf(LinksOf(w).Where(l => l.RecordId != recordId))).ToList());
        var holding = warrants.Where(w => leaves[w].Any(id => pseudonyms.Under(w, [id]).Withholds(w, takeovers[w.Id]))).Select(w => w.Id).ToList();
        if (holding.Count > 0)
            return holding;
        foreach (var warrant in warrants)
            if (leaves[warrant].Any(id => !pseudonyms._tied.Screens.For(id).IsNothing))
                warrant.MarkContentChanged();
            else
                db.TouchConcurrencyToken(warrant);
        return [];
    }
}

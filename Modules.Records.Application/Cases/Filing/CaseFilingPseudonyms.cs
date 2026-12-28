using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// The people of a case's filings under the pseudonyms of its incident (roadmap 1.27): one place decides whom the filings
/// screen hides from a caller and whom a save may therefore not name, so the two never differ.
/// </summary>
internal sealed class CaseFilingPseudonyms
{
    /// <summary>Nobody is hidden: the names as recorded.</summary>
    public static readonly CaseFilingPseudonyms Nothing = new(ScreenSubstitution.Nothing, []);

    private readonly ILookup<Guid, PersonCopy> _copies;

    private CaseFilingPseudonyms(ScreenSubstitution screen, IEnumerable<PersonCopy> copies)
    {
        Screen = screen;
        _copies = copies.ToLookup(c => c.NameId);
    }

    /// <summary>What a screen of the filings on this incident's case shows this caller.</summary>
    public ScreenSubstitution Screen { get; }

    /// <summary>
    /// The pseudonyms, to be asked about anybody on the incident, its arrests or the filings on its case: a filing keeps no copy of its defendant, who may be a
    /// duplicate of the victim's name record that nothing else on the incident names.
    /// </summary>
    /// <param name="alsoAsking">Anybody else a save names, who may be on none of them.</param>
    public static async Task<CaseFilingPseudonyms> LoadAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid incidentId, CancellationToken cancellationToken, Guid? alsoAsking = null)
    {
        var defendants = await db.CaseFilings.AsNoTracking().Where(f => f.IncidentId == incidentId)
            .Select(f => (Guid?)f.DefendantNameId).Distinct().ToListAsync(cancellationToken);
        var screen = (await ScreenPseudonyms.LoadAsync(db, user, [incidentId], cancellationToken, asking: defendants.Append(alsoAsking))).For(incidentId);
        return screen.IsNothing ? Nothing : new CaseFilingPseudonyms(screen, await CopiesAsync(db, [incidentId], cancellationToken));
    }

    /// <summary>As <see cref="Screen"/>, for the text of a filing alone.</summary>
    public static async Task<ScreenSubstitution> ScreenAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid incidentId, CancellationToken cancellationToken) =>
        (await ScreenPseudonyms.LoadAsync(db, user, [incidentId], cancellationToken)).For(incidentId);

    /// <summary>
    /// The prosecutor's case number as a filing shows it. It is another office's number, but typed, and an office can give a case a victim's name ("State v. ..."),
    /// so their details in it are replaced as in such a number. Most cases are called after the defendant, whose surname stays where the victim has it too;
    /// not where the defendant is themselves shown by a pseudonym.
    /// </summary>
    public string? CaseNumber(string? number, Guid defendantNameId, Name? defendant) => Screen.TextWithCodes(
        number, [], calledAfter: Shown(defendantNameId, defendant, showsTrueName: false) is null ? defendant?.LastOrBusinessName : null);

    /// <summary>What a save of a filing on this incident's case stores of the texts sent by the caller whom <paramref name="screen"/> is for.</summary>
    public static async Task<TextsToSave> TextsToSaveAsync(
        IApplicationDbContext db, ScreenSubstitution screen, Guid incidentId, CancellationToken cancellationToken)
    {
        var pseudonyms = await db.VictimPseudonyms.AsNoTracking().ReadToDecide(db.Access)
            .Where(p => p.OwnerType == InvolvementOwnerTypes.Incident && p.OwnerId == incidentId)
            .Select(p => new { p.Pseudonym, Withdrawn = p.WithdrawnAtUtc != null })
            .ToListAsync(cancellationToken);
        var withdrawn = pseudonyms.Where(p => p.Withdrawn).Select(p => p.Pseudonym).ToList();
        // Recorded again since, it is one that anybody may type.
        var marks = withdrawn.Count == 0 ? []
            : withdrawn.Except(pseudonyms.Where(p => !p.Withdrawn).Select(p => p.Pseudonym)).Append(PrintPseudonyms.NameWithheld)
                .Select(shown => $"[{shown}]").Prepend(PseudonymText.Withheld).ToList();
        return new TextsToSave(screen, marks);
    }

    /// <summary>
    /// A text shown with a victim's details replaced is kept as recorded when it comes back so, and refused when it was changed
    /// (<see cref="ScreenPseudonyms.TextToSave"/>). A filing has no version, so a form opened before a pseudonym was withdrawn is not refused as out of
    /// date, and nothing is replaced any more: a text that holds more of what stood for the victim than the recorded one does is that form's.
    /// </summary>
    /// <param name="marks">What a form opened before a withdrawal can have been shown in place of the victim's details; none where nothing was withdrawn.</param>
    internal sealed class TextsToSave(ScreenSubstitution screen, IReadOnlyList<string> marks)
    {
        /// <param name="field">The request property named in the refusal, so the form shows it on the field.</param>
        /// <param name="shownAs">How the screen shows the text, where that is not <see cref="ScreenSubstitution.Text"/>.</param>
        public string? Of(string? stored, string? sent, string field, Func<string, string?>? shownAs = null)
        {
            var text = ScreenPseudonyms.TextToSave(screen, stored, sent, field, shownAs: shownAs);
            // Where nothing was recorded there was nothing to replace: what is there was typed.
            if (!string.IsNullOrEmpty(stored) && marks.FirstOrDefault(mark => CountOf(mark, text) > CountOf(mark, stored)) is { } mark)
                throw new ValidationException([new ValidationFailure(field,
                    mark == PseudonymText.Withheld ? PseudonymScreens.TextOutdatedMessage : PseudonymScreens.PseudonymOutdatedMessage)]);
            return text;
        }

        private static int CountOf(string mark, string? text) => (text ?? "").Split(mark).Length - 1;
    }

    /// <summary>
    /// The person as the filings show them: null when they have no pseudonym on the incident. Matched by the name record, or by
    /// its full name and date of birth, for a duplicate record of the victim's; and by those the report and its arrests copied
    /// from that record, which the incident's own people are matched by: the duplicate may have been corrected since. The screen knows
    /// what the report copied (<see cref="PseudonymSubstitution.VictimOf"/>); the arrests' copies are asked about here.
    /// </summary>
    /// <param name="showsTrueName">The caller is shown the name itself when nothing hides it, so the audit row names the pseudonym.</param>
    public ScreenSubstitution.Shown? Shown(Guid nameId, Name? name, bool showsTrueName) =>
        _copies[nameId].Select(c => (c.Name, c.Born)).Prepend((Name: PrintedName(name), Born: name?.DateOfBirth))
            .Select(p => showsTrueName ? Screen.Person(nameId, p.Name, p.Born) : Screen.PersonWithoutReveal(nameId, p.Name, p.Born))
            .FirstOrDefault(shown => shown is not null);

    /// <summary>The filings hide this person from the caller (<see cref="Shown"/>); read to decide, a deleted name too.</summary>
    public async Task<bool> HidesAsync(IApplicationDbContext db, Guid nameId, CancellationToken cancellationToken)
    {
        if (Screen.IsNothing || Screen.SeesTrueName)
            return false;
        return Shown(nameId, await NameAsync(db, nameId, cancellationToken), showsTrueName: false) is { Hide: true };
    }

    /// <summary>A defendant's name record, a deleted one too.</summary>
    public static Task<Name?> NameAsync(IApplicationDbContext db, Guid nameId, CancellationToken cancellationToken) =>
        db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).FirstOrDefaultAsync(n => n.Id == nameId, cancellationToken);

    /// <summary>
    /// What the arrests linked to these incidents and the arrests their filings name copied from each person's name record; not what
    /// the incidents' reports did, which pseudonyms loaded to be asked about the person know. An arrest corrected to another person
    /// keeps the copy it was made with, so that copy is the record's it was made from (or was merged into since). It is the other
    /// person's too only when they were born on the same day: they may be another record of the same person. Read to decide whom to
    /// hide, whatever the caller may see: never shown.
    /// </summary>
    public static async Task<IReadOnlyList<PersonCopy>> CopiesAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var arrests = await db.IncidentArrestLinks.AsNoTracking()
            .Where(l => incidentIds.Contains(l.IncidentId))
            .Select(l => new { l.IncidentId, l.ArrestId })
            .Union(db.CaseFilings.AsNoTracking()
                .Where(f => incidentIds.Contains(f.IncidentId) && f.ArrestId != null)
                .Select(f => new { f.IncidentId, ArrestId = f.ArrestId!.Value }))
            .ToListAsync(cancellationToken);
        var arrestIds = arrests.Select(a => a.ArrestId).Distinct().ToList();
        var onArrests = arrestIds.Count == 0 ? [] : await (
                from a in db.Arrests.AsNoTracking().ReadToDecide(access)
                where arrestIds.Contains(a.Id) && a.NameId != null
                join s in db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(access) on a.Id equals s.ArrestId
                select new
                {
                    a.Id, NameId = a.NameId!.Value, MadeFrom = s.SourceNameId ?? a.NameId!.Value, s.FirstName, s.MiddleName, s.LastOrBusinessName, s.DateOfBirth,
                    Born = db.Names.ReadToDecide(access).Where(n => n.Id == a.NameId).Select(n => n.DateOfBirth).FirstOrDefault(),
                })
            .ToListAsync(cancellationToken);
        var moved = onArrests.Where(p => p.MadeFrom != p.NameId).Select(p => p.MadeFrom).ToList();
        IReadOnlyDictionary<Guid, Guid> survivors = moved.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await CourtOrderInvolvements.SurvivorsAsync(db, access, moved, cancellationToken);

        return (from at in arrests
                join p in onArrests on at.ArrestId equals p.Id
                from nameId in p.Born is { } born && born.Date == p.DateOfBirth?.Date
                    ? new[] { p.NameId, survivors.GetValueOrDefault(p.MadeFrom, p.MadeFrom) }
                    : [survivors.GetValueOrDefault(p.MadeFrom, p.MadeFrom)]
                select new PersonCopy(at.IncidentId, nameId, ScreenSubstitution.PrintedName(p.FirstName, p.MiddleName, p.LastOrBusinessName), p.DateOfBirth))
            .Distinct()
            .ToList();
    }

    private static string? PrintedName(Name? name) =>
        name is null ? null : ScreenSubstitution.PrintedName(name.FirstName, name.MiddleName, name.LastOrBusinessName);

    /// <summary>A person's name and date of birth as an arrest copied them from their name record.</summary>
    public sealed record PersonCopy(Guid IncidentId, Guid NameId, string? Name, DateTime? Born);
}

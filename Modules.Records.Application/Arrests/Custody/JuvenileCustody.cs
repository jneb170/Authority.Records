using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Custody;

/// <summary>The parts only a juvenile's custody record has, as the arrest's page reads them (post-MVP item 6).</summary>
/// <param name="Applies">Whether the arrest is a juvenile's. False where these were recorded before a date of birth or of the offense was
/// corrected: they are shown, and can be cleared, but nothing more is asked.</param>
/// <param name="ProcessingOfficeId">An item of the JuvenileProcessingOffice picklist.</param>
/// <param name="ParentName">The parent, guardian or adult the juvenile lives with who was told, or whom the officer tried to reach.</param>
/// <param name="ParentRelation">A code of <paramref name="ParentRelations"/>.</param>
/// <param name="ParentNote">How they were told, or what was tried.</param>
/// <param name="CourtOfficeToldAt">When the office the juvenile court takes notice through was told.</param>
/// <param name="StatementWarnedAt">When a magistrate gave the warnings a juvenile's statement needs.</param>
/// <param name="ReleasedToRelation">A code of <paramref name="ReleaseRelations"/>.</param>
/// <param name="ReturnPromised">Whether that adult promised to bring the juvenile to court; null while nobody has answered.</param>
/// <param name="FacilityId">Where the juvenile was detained, an item of the JuvenileFacility picklist.</param>
/// <param name="CaseHandling">What became of the case, a code of <paramref name="CaseHandlings"/>.</param>
/// <param name="Clocks">The juvenile's own clocks; the record's others are an adult's and are empty for a juvenile.</param>
/// <param name="NoticeLaw">The state's law on telling the parent and the juvenile court's office; null where none is on file.</param>
/// <param name="NamesWithheld">Whether a relative's name or the note is recorded that this reader may not see: the arrest is not, or no longer,
/// a juvenile's, so its restriction does not keep them, and the reader may not see juveniles' records.</param>
/// <param name="VictimWithheldIn">The fields (<c>parent-name</c>, <c>parent-note</c>, <c>released-to-name</c>) whose text names a victim with a pseudonym
/// on a report the arrest is linked to, shown with their details replaced because the reader may not see them. Sent back as shown, the text
/// stays as recorded; any other is refused.</param>
public sealed record JuvenileCustodyDto(
    bool Applies,
    Guid? ProcessingOfficeId,
    CustodyTimeDto? ProcessingInAt,
    CustodyTimeDto? ProcessingOutAt,
    string? ParentName,
    string? ParentRelation,
    CustodyTimeDto? ParentToldAt,
    string? ParentNote,
    CustodyTimeDto? CourtOfficeToldAt,
    CustodyTimeDto? StatementWarnedAt,
    string? StatementWarnedBy,
    string? ReleasedToName,
    string? ReleasedToRelation,
    bool? ReturnPromised,
    Guid? FacilityId,
    string? CaseHandling,
    CustodyTimeDto? CaseHandledAt,
    IReadOnlyList<CustodyChoiceDto> ParentRelations,
    IReadOnlyList<CustodyChoiceDto> ReleaseRelations,
    IReadOnlyList<CustodyChoiceDto> CaseHandlings,
    IReadOnlyList<ArrestClockDto> Clocks,
    string? NoticeLaw,
    bool NamesWithheld,
    IReadOnlyList<string> VictimWithheldIn);

public sealed record CustodyChoiceDto(string Code, string Label);

/// <summary>
/// A juvenile's own parts in a save of the custody record, all of them: a part left out is cleared. The names and the note are about people
/// who are not on the report, so the audit log keeps none of them.
/// </summary>
[AuditContainer]
public sealed record JuvenileCustodyInput(
    Guid? ProcessingOfficeId = null,
    CustodyTime? ProcessingInAt = null,
    CustodyTime? ProcessingOutAt = null,
    [property: AuditRedact(AuditMask.Omit)] string? ParentName = null,
    string? ParentRelation = null,
    CustodyTime? ParentToldAt = null,
    [property: AuditRedact(AuditMask.Omit)] string? ParentNote = null,
    CustodyTime? CourtOfficeToldAt = null,
    CustodyTime? StatementWarnedAt = null,
    string? StatementWarnedBy = null,
    [property: AuditRedact(AuditMask.Omit)] string? ReleasedToName = null,
    string? ReleasedToRelation = null,
    bool? ReturnPromised = null,
    Guid? FacilityId = null,
    string? CaseHandling = null,
    CustodyTime? CaseHandledAt = null);

/// <summary>
/// Whose arrest is a juvenile's custody, and its clocks (post-MVP item 6, D2, D6 and D7 of <c>Documents/specs/juvenile-custody.md</c>): one
/// rule for the arrest's page and the arrests list's filters. The list works the clocks out as the page does, for the few arrests that can
/// have one running, and not in the database: a date of birth, the offense dates and the arrest's own zone decide them.
/// </summary>
internal static class JuvenileCustody
{
    public static JuvenileCustodyLimits Limits(AgencySettings settings) => new(
        Whole(settings, ConfigurationKeys.JuvenileProcessingHours),
        settings.EffectiveInt(ConfigurationKeys.JuvenileProcessingWarningHours),
        settings.EffectiveInt(ConfigurationKeys.JuvenileParentNoticeHours),
        Whole(settings, ConfigurationKeys.JuvenileReferralDays),
        settings.EffectiveInt(ConfigurationKeys.JuvenileReferralWarningDays));

    private static int? Whole(AgencySettings settings, string key) => settings.Effective(key) is null ? null : settings.EffectiveInt(key);

    /// <summary>
    /// Under which age a person is a child for what they did: the law's own where it is on file, since an agency that keeps the records of
    /// older persons as a juvenile's does not make them children.
    /// </summary>
    public static int UnderAge(AgencySettings settings) => settings.State.LegalAdultCriminalAge ?? settings.EffectiveInt(ConfigurationKeys.AdultCriminalAge);

    /// <summary>Whether the arrest is of a person taken into custody as a juvenile.</summary>
    public static async Task<bool> IsAsync(IApplicationDbContext db, AgencySettings settings, Arrest arrest, CancellationToken cancellationToken) =>
        (await OfAsync(db, settings, [new Taken(arrest.Id, arrest.NameId, arrest.ArrestedAt)], cancellationToken)).Count > 0;

    /// <summary>
    /// Which of these arrests are of a person taken into custody as a juvenile: those restricted as a juvenile's, but one who had grown up by
    /// the arrest.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> OfAsync(
        IApplicationDbContext db, AgencySettings settings, IReadOnlyCollection<Taken> arrests, CancellationToken cancellationToken)
    {
        var childUnder = UnderAge(settings);
        return (await RestrictedAsync(db, settings, arrests, cancellationToken))
            .Where(r => JuvenileRule.IsInCustodyAsOne(r.Births, r.Conduct, r.Arrest.ArrestedAt, childUnder)).Select(r => r.Arrest.Id).ToHashSet();
    }

    /// <summary>
    /// Which of these arrests are restricted as a juvenile's only because the agency keeps older persons' records so (an
    /// <see cref="ConfigurationKeys.AdultCriminalAge"/> above the law's): by the law on file the person was an adult for the conduct. The jail
    /// holds them and a magistrate sees them as any adult, so an adult's limits are theirs, and no setting takes those away. A grown person
    /// arrested for what they did as a child is not among them: their detention is the juvenile court's.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> AdultsByLawAsync(
        IApplicationDbContext db, AgencySettings settings, IQueryable<Arrest> arrests, CancellationToken cancellationToken)
    {
        if (settings.State.LegalAdultCriminalAge is not { } adultFrom || settings.EffectiveInt(ConfigurationKeys.AdultCriminalAge) <= adultFrom)
            return new HashSet<Guid>();
        var juveniles = ArrestsHeld.JuvenileArrests(db);
        var asked = await arrests.Where(a => juveniles.Contains(a.Id)).Select(a => new Taken(a.Id, a.NameId, a.ArrestedAt)).ToListAsync(cancellationToken);
        return (await RestrictedAsync(db, settings, asked, cancellationToken))
            .Where(r => !JuvenileRule.IsJuvenile(r.Births, null, [r.Arrest.ArrestedAt, .. r.Conduct], adultFrom)).Select(r => r.Arrest.Id).ToHashSet();
    }

    /// <summary>
    /// Those of these arrests that are restricted as a juvenile's, with every date that decides it. The dates are read only to decide, whatever
    /// the reader may see of the name index and the incidents.
    /// </summary>
    private static async Task<IReadOnlyList<(Taken Arrest, IReadOnlyList<DateTime?> Births, IReadOnlyList<DateTime?> Conduct)>> RestrictedAsync(
        IApplicationDbContext db, AgencySettings settings, IReadOnlyCollection<Taken> arrests, CancellationToken cancellationToken)
    {
        var asked = arrests.Select(a => a.Id).ToList();
        var restricted = asked.Count == 0 ? [] : (await ArrestsHeld.JuvenileArrests(db).Where(id => asked.Contains(id)).ToListAsync(cancellationToken)).ToHashSet();
        if (restricted.Count == 0)
            return [];

        // Every linked incident, as the restriction itself counts them, and not only the primary one.
        var incidentsOf = await PrintPseudonyms.IncidentsOfArrestsAsync(db, restricted, cancellationToken);
        var facts = new LinkedRecordFacts(db);
        await facts.LoadAsync(arrests.Where(a => restricted.Contains(a.Id)).Select(a => a.NameId),
            incidentsOf.Values.SelectMany(ids => ids).Select(id => (Guid?)id), cancellationToken, restricted);
        var copies = (await db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(db.Access)
                .Where(s => restricted.Contains(s.ArrestId)).Select(s => new { s.ArrestId, s.DateOfBirth }).ToListAsync(cancellationToken))
            .ToLookup(s => s.ArrestId, s => s.DateOfBirth);
        var zone = ArrestsHeld.AgencyZone(settings);
        return [.. arrests.Where(a => restricted.Contains(a.Id)).Select(a => (a,
            (IReadOnlyList<DateTime?>)[facts.BirthOf(a.NameId), .. copies[a.Id]],
            (IReadOnlyList<DateTime?>)[facts.ConductOfArrest(a.Id, zone), .. (incidentsOf.GetValueOrDefault(a.Id) ?? []).Select(id => facts.OccurredOn(id, zone))]))];
    }

    /// <summary>The clocks of a juvenile's arrest as they stand now.</summary>
    /// <param name="notHeld">Whether the arrest's type says that they were not taken into custody here.</param>
    public static IReadOnlyList<ArrestClock> Clocks(
        AgencySettings settings, RecordStatus status, bool notHeld, DateTime arrestedAtUtc, TimeZoneInfo zone, ArrestCustodyEntry? custody, DateTime nowUtc)
    {
        var limits = Limits(settings);
        var clocks = JuvenileCustodyClocks.For(custody, arrestedAtUtc, zone, limits, nowUtc);
        if (status == RecordStatus.Archived)
            // As an adult's: nothing on an archived arrest can be answered any more.
            return custody?.Answer is null ? [] : clocks.Where(c => c.EndedAtUtc is not null).ToList();
        if (custody?.Answer is not null)
            return clocks;
        // Nobody has answered: only for a while, so that arrests from before this record are not all shown as late.
        return notHeld ? [] : clocks.Where(c => arrestedAtUtc >= nowUtc.AddDays(-UnansweredDays(c.LimitDays))).ToList();
    }

    private static int UnansweredDays(int? limitDays) => ArrestsHeld.UnansweredDays + (limitDays ?? 0);

    /// <summary>The active agency's arrests of a juvenile with a clock that is due or past, for the list's filter.</summary>
    public static Task<IReadOnlyList<Guid>> NeedingSomeoneAsync(IApplicationDbContext db, DateTime nowUtc, CancellationToken cancellationToken) =>
        WithAsync(db, nowUtc, processing: false, cancellationToken);

    /// <summary>The active agency's arrests of a juvenile who is past the limit for the processing office, for the list's filter.</summary>
    public static Task<IReadOnlyList<Guid>> PastProcessingAsync(IApplicationDbContext db, DateTime nowUtc, CancellationToken cancellationToken) =>
        WithAsync(db, nowUtc, processing: true, cancellationToken);

    /// <param name="processing">Only those past the processing office's limit, and not every clock that needs someone.</param>
    private static async Task<IReadOnlyList<Guid>> WithAsync(IApplicationDbContext db, DateTime nowUtc, bool processing, CancellationToken cancellationToken)
    {
        var agencyId = db.Access.AgencyId;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        if (processing && Limits(settings).ProcessingHours is null)
            return [];
        var (_, notHeld) = await ArrestsHeld.TypesAsync(db, agencyId, settings, cancellationToken);
        // A day more than the longest, for an arrest in another zone: the clocks themselves decide.
        var recent = AgencyLocalTime.FromUtc(nowUtc.AddDays(-UnansweredDays(Limits(settings).ReferralDays) - 1), ArrestsHeld.AgencyZone(settings)).Local;
        var juveniles = ArrestsHeld.JuvenileArrests(db);

        // Only an arrest with something still open: all else has no clock that is due or past. In the processing office is one nobody has
        // answered for, or whose answer says so.
        var rows = await (from a in db.Arrests.AsNoTracking()
                          join c in db.ArrestCustodies.AsNoTracking() on a.Id equals c.ArrestId into recorded
                          from c in recorded.DefaultIfEmpty()
                          where a.AgencyId == agencyId && a.Status != RecordStatus.Archived && juveniles.Contains(a.Id)
                              && ((c.Answer == null && a.ArrestedAt >= recent)
                                  || c.Answer == ArrestCustodyAnswers.ProcessingOffice
                                  || (!processing && c.Answer != null && (c.ParentToldAtUtc == null || c.CaseHandledAtUtc == null)))
                          select new { Arrest = a, Custody = c })
            .ToListAsync(cancellationToken);
        var open = rows
            .Where(r => Clocks(settings, r.Arrest.Status, r.Arrest.ArrestTypeId is { } type && notHeld.Contains(type), CustodyTimes.StartOf(r.Arrest, settings),
                CustodyTimes.ZoneOf(r.Arrest, settings), r.Custody?.Entry, nowUtc)
                .Any(clock => processing ? clock is { Kind: ArrestClockKind.Processing, State: ArrestClockState.Past } : clock.NeedsSomeone))
            .Select(r => new Taken(r.Arrest.Id, r.Arrest.NameId, r.Arrest.ArrestedAt)).ToList();
        return open.Count == 0 ? [] : [.. await OfAsync(db, settings, open, cancellationToken)];
    }

    /// <summary>
    /// Whether the names of a child's relatives and the note about them are kept from this reader (D11). While the arrest is a juvenile's its
    /// restriction decides who opens it at all. Once it is not, because a date was corrected or another person was put on it, anybody who reads
    /// arrests can open it, and those names are still a child's.
    /// </summary>
    public static bool WithholdsNames(bool applies, RecordAccess access) => !applies && !access.QualifiesForJuvenile;

    /// <summary>The columns that <see cref="WithholdsNames"/> is about.</summary>
    public static readonly IReadOnlyList<string> NameColumns = [nameof(ArrestCustody.ParentName), nameof(ArrestCustody.ParentNote), nameof(ArrestCustody.ReleasedToName)];

    /// <summary>
    /// The juvenile's parts of a save by one from whom the names are withheld: they were not shown, so the save keeps them. One that names
    /// somebody is refused whether or not it names who is recorded, which would tell a guess from a hit; so is one that takes the whole
    /// record back, and them with it. An answer that drops a protected victim's name is refused as in <see cref="WithVictimsKept"/>, without
    /// saying that it is a victim's: this reader is not shown so much as the pseudonym.
    /// </summary>
    public static JuvenileCustodyEntry? WithNamesKept(
        ScreenSubstitution screen, JuvenileCustodyInput? typed, ArrestCustodyEntry entry, ArrestCustodyEntry before)
    {
        foreach (var (field, given) in ((string, string?)[])
            [
                (ArrestCustodyFields.ParentName, typed?.ParentName),
                (ArrestCustodyFields.ParentNote, typed?.ParentNote),
                (ArrestCustodyFields.ReleasedToName, typed?.ReleasedToName),
            ])
            if (!string.IsNullOrWhiteSpace(given))
                throw new DomainException(ArrestCustody.CodePrefix + field, $"\"{ArrestCustodyFields.Label(field)}\" is for a juvenile's arrest only.");

        if (entry.Answer is null)
            return before.Juvenile is { } recorded && HasNames(recorded)
                ? throw new DomainException(ArrestCustody.CodePrefix + ArrestCustodyFields.Answer,
                    "The names of a juvenile's relatives are recorded here and kept from you, so you cannot take the record back. Ask somebody who may see juveniles' records.")
                : entry.Juvenile;
        if (VictimLost(screen, entry, before) is not null)
            throw new DomainException(ArrestCustody.CodePrefix + ArrestCustodyFields.Answer,
                "A name kept from you goes with this answer, so you cannot change it. Ask somebody who may see every name on this record.");
        // Whom they were released to goes with the answer that asks it, as everything asked under one answer does.
        return before.Juvenile?.Under(entry.Answer) is { } kept && HasNames(kept)
            ? (entry.Juvenile ?? JuvenileCustodyEntry.Empty) with { ParentName = kept.ParentName, ParentNote = kept.ParentNote, ReleasedToName = kept.ReleasedToName }
            : entry.Juvenile;
    }

    /// <summary>
    /// What this reader is shown of a victim with a pseudonym on a report the arrest is linked to (roadmap 1.27), who can be the juvenile's own
    /// parent: as a narrative of the arrest shows them. Nothing is read where no name is recorded.
    /// </summary>
    public static async Task<ScreenSubstitution> ScreenAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid arrestId, JuvenileCustodyEntry? recorded, CancellationToken cancellationToken)
    {
        if (recorded is null || !HasNames(recorded))
            return ScreenSubstitution.Nothing;
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(db, InvolvementOwnerTypes.Arrest, arrestId, cancellationToken);
        return (await ScreenPseudonyms.LoadAsync(db, user, incidents, cancellationToken)).For(incidents);
    }

    /// <summary>
    /// The juvenile's parts of a save by one who was shown a victim's details replaced: the text they send back as shown stays as recorded, and any
    /// other is refused, a right guess and an emptied field alike (<see cref="ScreenPseudonyms.TextToSave"/>). So is a save whose answer
    /// takes such a text with it: the whole record taken back, or another answer than the one that asks whom the juvenile was released to.
    /// </summary>
    public static JuvenileCustodyEntry? WithVictimsKept(
        ScreenSubstitution screen, JuvenileCustodyInput? typed, ArrestCustodyEntry entry, ArrestCustodyEntry before)
    {
        if (screen.IsNothing || screen.SeesTrueName || before.Juvenile is not { } recorded)
            return entry.Juvenile;
        if (VictimLost(screen, entry, before) is { } lost)
            throw new DomainException(ArrestCustody.CodePrefix + ArrestCustodyFields.Answer, entry.Answer is null
                ? "This record names a victim who has a pseudonym, so only a user who may see the victim's name can take it back."
                : $"\"{ArrestCustodyFields.Label(lost)}\" names a victim who has a pseudonym and goes with this answer, so only a user who may see the victim's name can change it.");
        // Left out, the parts recorded stay as they are.
        if (typed is null || entry.Answer is null)
            return entry.Juvenile;
        var stands = recorded.Under(entry.Answer);
        string? Kept(string? stored, string? sent, string property) =>
            ScreenPseudonyms.TextToSave(screen, stored, sent, $"{nameof(SaveArrestCustodyCommand.Juvenile)}.{property}", code: PseudonymScreens.TextWithheldCode);
        var juvenile = entry.Juvenile ?? JuvenileCustodyEntry.Empty;
        return juvenile with
        {
            ParentName = Kept(stands.ParentName, juvenile.ParentName, nameof(juvenile.ParentName)),
            ParentNote = Kept(stands.ParentNote, juvenile.ParentNote, nameof(juvenile.ParentNote)),
            ReleasedToName = Kept(stands.ReleasedToName, juvenile.ReleasedToName, nameof(juvenile.ReleasedToName)),
        };
    }

    /// <summary>
    /// The field whose text names a victim this reader may not see and goes with the answer of the save: the whole record taken back, or another
    /// answer than the one that asks whom the juvenile was released to. Null where none does.
    /// </summary>
    private static string? VictimLost(ScreenSubstitution screen, ArrestCustodyEntry entry, ArrestCustodyEntry before)
    {
        if (screen.IsNothing || screen.SeesTrueName || before.Juvenile is not { } recorded)
            return null;
        var kept = VictimIn(screen, entry.Answer is null ? JuvenileCustodyEntry.Empty : recorded.Under(entry.Answer));
        return VictimIn(screen, recorded).FirstOrDefault(field => !kept.Contains(field));
    }

    /// <summary>The juvenile's parts of the arrest's custody record where they hold a name or the note, or null.</summary>
    public static async Task<JuvenileCustodyEntry?> NamesRecordedAsync(IApplicationDbContext db, Guid arrestId, CancellationToken cancellationToken) =>
        (await db.ArrestCustodies.AsNoTracking().FirstOrDefaultAsync(c => c.ArrestId == arrestId, cancellationToken))?.Entry.Juvenile is { } recorded
        && HasNames(recorded) ? recorded : null;

    /// <summary>
    /// What taking the arrest off incidents with a pseudonym asks of its custody record, before the caller saves
    /// (<see cref="ArrestPseudonyms.LeaveIncidentsAsync"/>). Their pseudonyms would no longer replace a name in it, so one who is shown the
    /// replacement (<paramref name="hiding"/>: those of the incidents whose victims they may not see) may not take them away. Nor may one from whom all the names are withheld, whoever they name: a refusal for a victim's
    /// alone would tell them that a relative is the victim. For anybody else a form that shows a replacement is stale from here on.
    /// </summary>
    public static async Task LeaveAsync(
        IApplicationDbContext db, IReadOnlyCollection<ScreenSubstitution> hiding, Guid arrestId, JuvenileCustodyEntry recorded,
        CancellationToken cancellationToken)
    {
        if (hiding.Count > 0)
        {
            if (await AreNamesWithheldAsync(db, arrestId, cancellationToken))
                throw new DomainException(LinkHeldCode, NamesKeptLinkHeldMessage);
            if (hiding.Any(screen => VictimIn(screen, recorded).Count > 0))
                throw new DomainException(LinkHeldCode, LinkHeldMessage);
        }
        await ScreenPseudonyms.MoveCustodyVersionsAsync(db, [arrestId], cancellationToken);
    }

    /// <summary><see cref="WithholdsNames"/> of the arrest as it is recorded, so as this reader was shown it.</summary>
    private static async Task<bool> AreNamesWithheldAsync(IApplicationDbContext db, Guid arrestId, CancellationToken cancellationToken)
    {
        if (db.Access.QualifiesForJuvenile)
            return false;
        var arrest = await db.Arrests.AsNoTracking().FirstAsync(a => a.Id == arrestId, cancellationToken);
        return WithholdsNames(await IsAsync(db, await AgencySettings.ReadAsync(db, arrest.AgencyId, cancellationToken), arrest, cancellationToken), db.Access);
    }

    /// <summary>The code of <see cref="LinkHeldMessage"/> and <see cref="NamesKeptLinkHeldMessage"/>.</summary>
    public const string LinkHeldCode = "arrest.custody.pseudonym";

    public const string LinkHeldMessage =
        "This arrest's custody record holds the name or a detail, such as the address, of a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the arrest off it.";

    public const string NamesKeptLinkHeldMessage =
        "This arrest's custody record holds names kept from you, which could be of a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the arrest off it.";

    /// <summary>The fields whose text holds a victim's details that <paramref name="screen"/> replaces.</summary>
    private static IReadOnlyList<string> VictimIn(ScreenSubstitution screen, JuvenileCustodyEntry entry)
    {
        (string Field, string? Text)[] texts =
        [
            (ArrestCustodyFields.ParentName, entry.ParentName),
            (ArrestCustodyFields.ParentNote, entry.ParentNote),
            (ArrestCustodyFields.ReleasedToName, entry.ReleasedToName),
        ];
        return [.. texts.Where(x => !string.Equals(screen.Text(x.Text), x.Text, StringComparison.Ordinal)).Select(x => x.Field)];
    }

    private static bool HasNames(JuvenileCustodyEntry entry) => (entry.ParentName ?? entry.ParentNote ?? entry.ReleasedToName) is not null;

    public static JuvenileCustodyDto Dto(
        bool applies, bool withholdsNames, JuvenileCustodyEntry recorded, ScreenSubstitution screen, IReadOnlyList<ArrestClockDto> clocks, StateProfile state,
        Func<DateTime?, CustodyTimeDto?> time)
    {
        var entry = withholdsNames ? recorded with { ParentName = null, ParentNote = null, ReleasedToName = null } : recorded;
        // Asked once, and of what is shown only: a true name shown to one who may see it is recorded on the request's audit row.
        var shown = entry with { ParentName = screen.Text(entry.ParentName), ParentNote = screen.Text(entry.ParentNote), ReleasedToName = screen.Text(entry.ReleasedToName) };
        return new JuvenileCustodyDto(
            applies, entry.ProcessingOfficeId, time(entry.ProcessingInAtUtc), time(entry.ProcessingOutAtUtc), shown.ParentName, entry.ParentRelation,
            time(entry.ParentToldAtUtc), shown.ParentNote, time(entry.CourtOfficeToldAtUtc), time(entry.StatementWarnedAtUtc), entry.StatementWarnedBy,
            shown.ReleasedToName, entry.ReleasedToRelation, entry.ReturnPromised, entry.FacilityId, entry.CaseHandling, time(entry.CaseHandledAtUtc),
            Parents, Adults, Handlings, clocks, state.JuvenileNoticeAuthority, NamesWithheld: entry != recorded,
            VictimWithheldIn: shown == entry ? [] : VictimIn(screen, entry));
    }

    private static readonly IReadOnlyList<CustodyChoiceDto> Adults = [.. JuvenileAdults.All.Select(a => new CustodyChoiceDto(a.Code, a.Label))];
    private static readonly IReadOnlyList<CustodyChoiceDto> Parents = [.. Adults.Where(a => JuvenileAdults.MustBeTold.Contains(a.Code))];
    private static readonly IReadOnlyList<CustodyChoiceDto> Handlings = [.. JuvenileCaseHandlings.All.Select(h => new CustodyChoiceDto(h.Code, h.Label))];

    private sealed record Taken(Guid Id, Guid? NameId, DateTime ArrestedAt);
}

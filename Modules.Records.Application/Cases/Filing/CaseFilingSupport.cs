using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Merging;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Commands.UpdateCaseFiling;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>A charge chosen for a filing: a catalog charge and its number of counts.</summary>
public sealed record FilingChargeInput(Guid ChargeId, int Counts = 1);

/// <summary>An answer to one item of the agency's packet checklist.</summary>
/// <param name="ItemCode">Value of a <c>FilingChecklistItem</c> picklist item.</param>
/// <param name="Answer">One of <see cref="CaseFilings.ChecklistAnswers"/>.</param>
public sealed record FilingChecklistInput(string ItemCode, string Answer, string? Note = null);

public static class CaseFilingSupport
{
    private const string NotOnTheCase = "Choose the defendant from the people on the report or an arrest linked to it.";
    private const string ArrestOfSomeoneElse = "That arrest is of someone else. Choose the defendant's arrest, or none.";

    /// <summary>
    /// Loads a filing and its case for change. The Agency and Jurisdiction query filters hide another
    /// agency's filings, so "not found" also covers "not yours", and a filing whose arrest a court sealed, to anybody but a custodian of
    /// records (3.3 B15 g): of that one nothing is said, not even that it names an arrest.
    /// </summary>
    public static async Task<(Case Case, CaseFiling Filing)> LoadAsync(IApplicationDbContext db, Guid filingId, CancellationToken cancellationToken)
    {
        var filing = await db.CaseFilings.WhereArrestOpenTo(db.Access).FirstOrDefaultAsync(f => f.Id == filingId, cancellationToken)
                     ?? throw new InvalidOperationException("Filing not found.");
        var caseRecord = await CaseCommandSupport.LoadAsync(db, filing.CaseId, cancellationToken, "Filing not found.");
        return (caseRecord, filing);
    }

    /// <summary>
    /// Refusal for a packet (a preview, a filing or a disclosure) built by a user who cannot read all it carries: the
    /// case and its incident, the people on the report, their places and the narratives (roadmap 1.3, 1.25 slice D's
    /// reviews).
    /// </summary>
    public const string HiddenRecords =
        "A filing packet carries the incident, its people, its places and its narratives, and you cannot read all of them. Ask someone who can to work on it.";

    /// <summary>Refusal for a filing naming an arrest the user cannot read (roadmap 1.3).</summary>
    public const string HiddenArrest =
        "This filing names an arrest you cannot read. Ask someone who can to work on it.";

    /// <summary>
    /// A user who cannot read arrests (roadmap 1.3), or the arrest a filing names (restricted, or outside their arrest read
    /// scope, PR 5), cannot change, discard, refile, file or disclose that filing: they cannot see what it says about the
    /// arrest, and the packet the prosecutor is given must never leave the arrest out because of who built it. Whether a live
    /// arrest stands behind the filing is read to decide, and never shown.
    /// </summary>
    public static async Task EnsureArrestReadableAsync(IApplicationDbContext db, CaseFiling filing, CancellationToken cancellationToken)
    {
        if (filing.ArrestId is not { } arrestId)
            return;
        var access = db.Access;
        if (!access.CanReadArrests)
            throw new InvalidOperationException(HiddenArrest);
        if (!await db.Arrests.AsNoTracking().AnyAsync(a => a.Id == arrestId, cancellationToken)
            && await db.Arrests.AsNoTracking().ReadToDecide(access).AnyAsync(a => a.Id == arrestId && !a.IsDeleted, cancellationToken))
            throw new InvalidOperationException(HiddenArrest);
    }

    /// <summary>Filing, deciding and disclosing are for the case's primary investigator, or a supervisor or admin.</summary>
    public static Task EnsureCanFileAsync(
        IApplicationDbContext db, Case caseRecord, Guid userId, ICurrentUserContext currentUser, string action, CancellationToken cancellationToken)
        => CaseCommandSupport.EnsureCanWorkAsync(db, caseRecord, userId, currentUser, action, cancellationToken);

    /// <summary>
    /// Checks a filing's defendant, arrest, office and charges against the case and the agency, and
    /// copies each charge from the catalog. The defendant is a person on the report or the person an
    /// arrest linked to the incident is of; the arrest is linked to the incident and of the
    /// defendant; the office is one of the agency's active prosecutor offices; and each charge
    /// (<see cref="ResolveChargesAsync"/>) is, when the offense date is known, in effect on it, is active
    /// unless already on the defendant's record, and follows the agency's state's law unless in
    /// <paramref name="alreadyOnFiling"/>. Already on the defendant's record are the charges in
    /// <paramref name="alreadyOnFiling"/>, the arrest's when the arrest names the defendant (the form starts
    /// a filing from them), and those <paramref name="refiles"/> was filed on when it was against the same
    /// defendant. The arrest's and the returned filing's charges are exempt from the active check only, not
    /// from the state check.
    /// <para>
    /// A person the filings hide from the caller behind a pseudonym (roadmap 1.27, <see cref="CaseFilingPseudonyms"/>) came
    /// to them with no id, so <paramref name="defendantNameId"/> is empty for one: the draft being changed keeps them; a new
    /// filing takes them from their arrest, and a refiling from the returned filing. An id that is one of theirs is refused
    /// as any other person's is, so a guess is never confirmed, and the defendant of a draft against one is not changed.
    /// </para>
    /// </summary>
    /// <param name="currentUser">Who names the defendant; null for the demo's seeder, which hides nobody from itself.</param>
    /// <param name="alreadyOnFiling">Charges the filing being changed already carries.</param>
    /// <param name="refiles">The returned filing this one refiles, when it is a refiling.</param>
    /// <param name="filingDefendantNameId">
    /// The defendant the filing being changed is against. Its charges (<paramref name="alreadyOnFiling"/>) are on that
    /// defendant's record, so when the change names another defendant they lose the exemption from the active check,
    /// as an arrest's or a returned filing's charges do; they keep the exemption from the state check.
    /// </param>
    public static async Task<CaseFilingDetails> ResolveDetailsAsync(
        IApplicationDbContext db,
        Case caseRecord,
        Guid defendantNameId,
        Guid? arrestId,
        Guid prosecutorOfficeId,
        string custodyStatus,
        IReadOnlyList<FilingChargeInput> charges,
        ICurrentUserContext? currentUser,
        CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? alreadyOnFiling = null,
        CaseFiling? refiles = null,
        Guid? filingDefendantNameId = null)
    {
        if (arrestId == Guid.Empty)
            arrestId = null;

        var pseudonyms = currentUser is null
            ? CaseFilingPseudonyms.Nothing
            : await CaseFilingPseudonyms.LoadAsync(db, currentUser, caseRecord.IncidentId, cancellationToken, alsoAsking: defendantNameId);
        Task<bool> IsHiddenAsync(Guid nameId) => pseudonyms.HidesAsync(db, nameId, cancellationToken);

        // The defendant of the draft being changed stays, hidden from this caller: none sent keeps them, and any id is refused
        // alike, the right one included, before anything is said of it.
        var isNamed = defendantNameId != Guid.Empty;
        var keepsHidden = filingDefendantNameId is { } onDraft && await IsHiddenAsync(onDraft);
        if (keepsHidden && isNamed)
            throw DefendantRefused(PseudonymScreens.LinkWithheldMessage);

        var arrest = arrestId is not { } aid
            ? null
            : await (
                    from link in db.IncidentArrestLinks.AsNoTracking()
                    where link.IncidentId == caseRecord.IncidentId && link.ArrestId == aid
                    join a in db.Arrests.AsNoTracking().WhereVisibleTo(db.Access) on link.ArrestId equals a.Id
                    select new { a.Id, a.NameId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException("Choose an arrest linked to this case's incident.");
        var arrestIsOfHidden = arrest?.NameId is { } arrestee && await IsHiddenAsync(arrestee);

        if (!isNamed)
            defendantNameId = keepsHidden ? filingDefendantNameId!.Value
                : arrestIsOfHidden ? arrest!.NameId!.Value
                : refiles is not null && await IsHiddenAsync(refiles.DefendantNameId) ? refiles.DefendantNameId
                : throw DefendantRefused("Choose the defendant.");

        // A filing form opened before a name merge still holds the retired defendant; the
        // report's links now point at the survivor, so the filing takes the survivor too.
        defendantNameId = await ActiveNameIdAsync(db, defendantNameId, caseRecord, cancellationToken);

        // Charges already on this defendant's record besides those the filing carries (alreadyOnFiling).
        List<Guid> onRecord = [];
        if (arrest is not null)
        {
            // The arrest of a person hidden from the caller is of someone else whatever id they send with it.
            if (arrest.NameId is { } arrested && (arrested != defendantNameId || (isNamed && arrestIsOfHidden)))
                throw new InvalidOperationException(ArrestOfSomeoneElse);

            // An arrest that names no one is accepted for any defendant, but its charges are not on this one's record.
            if (arrest.NameId == defendantNameId)
            {
                onRecord.AddRange(await db.ArrestChargeLinks.AsNoTracking()
                    .Where(l => l.ArrestId == arrest.Id)
                    .Select(l => l.ChargeId)
                    .ToListAsync(cancellationToken));
            }
        }

        // A returned filing's charges are on the record of the defendant it was against, not of another defendant
        // on the case. It may name a defendant merged away since, so it resolves the way the form's defendant does.
        if (refiles is not null &&
            await ActiveNameIdAsync(db, refiles.DefendantNameId, caseRecord, cancellationToken) == defendantNameId)
        {
            onRecord.AddRange(refiles.FiledCharges.Select(c => c.ChargeId));
        }

        // Somebody hidden from the caller is not among the people they may choose from.
        if (isNamed && await IsHiddenAsync(defendantNameId))
            throw new InvalidOperationException(NotOnTheCase);

        // Naming a defendant needs the name index's read permission, as the form's list of defendants does (roadmap 1.3,
        // 1.25 slice D: a client sends an id). A filing, or the filing it refiles, keeps the defendant it already names.
        if (!db.Access.CanReadNames
            && (filingDefendantNameId ?? refiles?.DefendantNameId) is var kept
            && (kept is null || await ActiveNameIdAsync(db, kept.Value, caseRecord, cancellationToken) != defendantNameId))
            throw new InvalidOperationException(NotOnTheCase);

        // A reader who sees the case only through the unit it is assigned to may not see its incident (owner, 6 December 2026):
        // the people on its report are withheld from them, so they may name a person on the report only where the filing, or
        // the filing it refiles, already names them; otherwise only the subject of an arrest they may see. Never a way to
        // probe the hidden report by name id: a person on it is refused as any other name is.
        var keptDefendant = (filingDefendantNameId ?? refiles?.DefendantNameId) is { } named
            && await ActiveNameIdAsync(db, named, caseRecord, cancellationToken) == defendantNameId;
        var fromReport = keptDefendant || !await CaseVisibility.IsIncidentHiddenAsync(db, caseRecord.IncidentId, cancellationToken);
        if (!await IsCaseDefendantAsync(db, caseRecord, defendantNameId, cancellationToken, fromReport))
            throw new InvalidOperationException(NotOnTheCase);

        var officeOk = await db.PicklistItems.AnyAsync(p =>
            p.Id == prosecutorOfficeId &&
            p.AgencyId == caseRecord.AgencyId &&
            p.PicklistType == PicklistTypes.ProsecutorOffice &&
            p.IsActive, cancellationToken);
        if (!officeOk)
            throw new InvalidOperationException("Choose one of the agency's prosecutor offices.");

        var sameDefendant = filingDefendantNameId is not { } was
            || await ActiveNameIdAsync(db, was, caseRecord, cancellationToken) == defendantNameId;
        var details = await ResolveChargesAsync(db, caseRecord, charges, cancellationToken, alreadyOnFiling, onRecord,
            alreadyOnFilingMayBeRetired: sameDefendant);
        return new CaseFilingDetails(defendantNameId, arrestId, prosecutorOfficeId, custodyStatus, details);
    }

    /// <summary>A refusal of the defendant sent, shown on the form's defendant field.</summary>
    private static ValidationException DefendantRefused(string message) =>
        new([new ValidationFailure(nameof(StartCaseFilingCommand.DefendantNameId), message)]);

    /// <summary>The name, or the name it was merged into when it is retired; the id as given when there is no such name.</summary>
    private static async Task<Guid> ActiveNameIdAsync(IApplicationDbContext db, Guid nameId, Case caseRecord, CancellationToken cancellationToken)
        => (await ActiveNames.FindAsync(db, nameId, caseRecord.JurisdictionId, cancellationToken))?.Id ?? nameId;

    /// <summary>
    /// Copies each charge from the catalog. Each charge must be active, unless it is in
    /// <paramref name="alreadyOnFiling"/> or <paramref name="onRecord"/>; must, when the offense date is known, be in
    /// effect on it; and must follow the agency's state's law (<see cref="ChargeAvailability"/>), unless it is in
    /// <paramref name="alreadyOnFiling"/>: a charge the filing already carries stays when the agency's state changes.
    /// </summary>
    /// <param name="alreadyOnFiling">
    /// Charges the filing already carries. They are exempt from the active check and the state check.
    /// </param>
    /// <param name="onRecord">
    /// Other charges already on the defendant's record: the arrest's, or those of the returned filing this one
    /// refiles. They are exempt from the active check only, so a charge since retired (inactive) can stay on a filing
    /// started from them; like any charge not in <paramref name="alreadyOnFiling"/>, each must follow the agency's state's law.
    /// </param>
    public static async Task<IReadOnlyList<CaseFilingChargeDetails>> ResolveChargesAsync(
        IApplicationDbContext db, Case caseRecord, IReadOnlyList<FilingChargeInput> charges, CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? alreadyOnFiling = null, IReadOnlyCollection<Guid>? onRecord = null,
        bool alreadyOnFilingMayBeRetired = true)
    {
        bool MayBeRetired(Guid id) =>
            (alreadyOnFilingMayBeRetired && alreadyOnFiling?.Contains(id) == true) || onRecord?.Contains(id) == true;

        var ids = charges.Select(c => c.ChargeId).Distinct().ToList();
        var catalog = await db.Charges.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        // Read to decide: a reader of the case may not see its incident (a case is covered by the unit it is assigned to as
        // well as by its incident's), and the offense date must still decide which charges were in effect. Never shown.
        var occurredUtc = await db.Incidents.AsNoTracking()
            .ReadToDecide(db.Access)
            .Where(i => i.Id == caseRecord.IncidentId && !i.IsDeleted)
            .Select(i => i.OccurredOn)
            .FirstOrDefaultAsync(cancellationToken);

        // OccurredOn is stored in UTC; a charge is in effect on the agency's calendar date.
        DateOnly? offenseDate = null;
        if (occurredUtc is { } utc)
        {
            var clock = await CaseCommandSupport.GetClockAsync(db, caseRecord.AgencyId, DateTime.UtcNow, cancellationToken);
            offenseDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(CaseCommandSupport.AsUtc(utc), clock.TimeZone));
        }

        await ChargeAvailability.EnsureOfferedAsync(db, caseRecord.AgencyId,
            catalog.Values.Where(c => alreadyOnFiling?.Contains(c.Id) != true).ToList(), cancellationToken);

        // What the catalog knows of each period (specification 1.2, section 2A): a row of the first
        // state list imported has no known start.
        var firstListDate = offenseDate is not null && catalog.Values.Any(c => c.DpsListVersion is not null)
            ? await ChargeEffectivePeriods.FirstListDateAsync(db, caseRecord.AgencyId, cancellationToken)
            : null;

        var details = new List<CaseFilingChargeDetails>();
        foreach (var input in charges)
        {
            if (!catalog.TryGetValue(input.ChargeId, out var charge))
                throw new InvalidOperationException("Choose each charge from the active charge catalog.");
            if (!charge.IsActive && !MayBeRetired(charge.Id))
                throw new InvalidOperationException(
                    $"\"{charge.OffenseName}\" is retired from the charge catalog. Remove it or choose an active charge.");
            if (offenseDate is { } occurred && !ChargeEffectivePeriods.IsEffectiveOn(charge, firstListDate, occurred))
                throw new InvalidOperationException(
                    $"\"{charge.OffenseName}\" was not in effect on the offense date. Choose the version in effect then.");

            details.Add(new CaseFilingChargeDetails(
                charge.Id,
                input.Counts,
                charge.OffenseName,
                ChargeLabels.AsStored(charge.StatuteCode, charge.StatuteCitation),
                ChargeLabels.Level(charge.OffenseLevel, charge.ChargeLevel, charge.StateClass),
                charge.DpsOffenseCode));
        }

        return details;
    }

    /// <summary>
    /// A person involved on the case's incident (only when <paramref name="fromReport"/>), or the subject of an arrest linked
    /// to it that the reader may see.
    /// </summary>
    public static async Task<bool> IsCaseDefendantAsync(
        IApplicationDbContext db, Case caseRecord, Guid nameId, CancellationToken cancellationToken, bool fromReport = true)
    {
        if (nameId == Guid.Empty)
            return false;

        var involved = fromReport && await db.NameInvolvements.AsNoTracking().AnyAsync(i =>
            i.OwnerType == InvolvementOwnerTypes.Incident &&
            i.OwnerId == caseRecord.IncidentId &&
            i.NameId == nameId &&
            i.UnlinkedAtUtc == null, cancellationToken);
        if (involved)
            return true;

        return await (
                from link in db.IncidentArrestLinks.AsNoTracking()
                where link.IncidentId == caseRecord.IncidentId
                join a in db.Arrests.AsNoTracking().WhereVisibleTo(db.Access) on link.ArrestId equals a.Id
                where a.NameId == nameId
                select a.Id)
            .AnyAsync(cancellationToken);
    }

    /// <summary>The agency's active packet checklist items, in order.</summary>
    public static async Task<IReadOnlyList<(string Code, string Label)>> ChecklistItemsAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
        => (await db.PicklistItems.AsNoTracking()
                .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.FilingChecklistItem && p.IsActive)
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Label)
                .Select(p => new { p.Value, p.Label })
                .ToListAsync(cancellationToken))
            .Select(p => (p.Value, p.Label))
            .ToList();

    /// <summary>
    /// The answers with each note as it is to be saved (roadmap 1.27): a caller shown a stored note with a victim's details
    /// replaced sends that copy back, which keeps the note; changed, it is refused (<see cref="CaseFilingPseudonyms.TextsToSave"/>).
    /// </summary>
    internal static async Task<IReadOnlyList<FilingChecklistInput>?> NotesToSaveAsync(
        IApplicationDbContext db, ICurrentUserContext user, Case caseRecord, CaseFiling filing,
        IReadOnlyList<FilingChecklistInput>? answers, CancellationToken cancellationToken)
    {
        if (answers is null || answers.Count == 0 || filing.Checklist.All(c => string.IsNullOrEmpty(c.Note)))
            return answers;
        var texts = await CaseFilingPseudonyms.TextsToSaveAsync(
            db, await CaseFilingPseudonyms.ScreenAsync(db, user, caseRecord.IncidentId, cancellationToken), caseRecord.IncidentId, cancellationToken);
        return answers.Select((answer, index) => answer with
        {
            Note = texts.Of(filing.Checklist.FirstOrDefault(c => c.ItemCode == answer.ItemCode.Trim())?.Note, answer.Note,
                $"{nameof(UpdateCaseFilingCommand.Checklist)}[{index}].{nameof(FilingChecklistInput.Note)}"),
        }).ToList();
    }

    /// <summary>
    /// The prosecutor's case number as it is to be saved (roadmap 1.27), likewise: the forms of a decision and of a new number begin with the one shown.
    /// </summary>
    /// <param name="field">The request property named in the refusal, so the form shows it on the field.</param>
    internal static async Task<string?> CaseNumberToSaveAsync(
        IApplicationDbContext db, ICurrentUserContext user, Case caseRecord, CaseFiling filing, string? sent, string field, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(filing.ProsecutorCaseNumber))
            return sent;
        var pseudonyms = await CaseFilingPseudonyms.LoadAsync(db, user, caseRecord.IncidentId, cancellationToken);
        var defendant = await CaseFilingPseudonyms.NameAsync(db, filing.DefendantNameId, cancellationToken);
        return (await CaseFilingPseudonyms.TextsToSaveAsync(db, pseudonyms.Screen, caseRecord.IncidentId, cancellationToken))
            .Of(filing.ProsecutorCaseNumber, sent, field, stored => pseudonyms.CaseNumber(stored, filing.DefendantNameId, defendant));
    }

    /// <summary>
    /// Turns the form's answers into the filing's checklist: every active item of the agency, answered
    /// as given or left not answered. Items the agency has since removed keep their earlier answer.
    /// </summary>
    public static IReadOnlyList<CaseFilingChecklistDetails> MergeChecklist(
        IReadOnlyList<(string Code, string Label)> items,
        CaseFiling? existing,
        IReadOnlyList<FilingChecklistInput>? answers)
    {
        var given = (answers ?? []).GroupBy(a => a.ItemCode.Trim()).ToDictionary(g => g.Key, g => g.Last());
        var result = new List<CaseFilingChecklistDetails>();

        foreach (var (code, label) in items)
        {
            if (given.TryGetValue(code, out var answer))
                result.Add(new CaseFilingChecklistDetails(code, label, answer.Answer, answer.Note));
            else if (existing?.Checklist.FirstOrDefault(a => a.ItemCode == code) is { } earlier)
                result.Add(new CaseFilingChecklistDetails(code, label, earlier.Answer, earlier.Note));
            else
                result.Add(new CaseFilingChecklistDetails(code, label, CaseFilings.ChecklistMissing, null));
        }

        foreach (var earlier in existing?.Checklist ?? [])
        {
            if (result.Any(r => r.ItemCode == earlier.ItemCode))
                continue;
            var answer = given.GetValueOrDefault(earlier.ItemCode);
            result.Add(new CaseFilingChecklistDetails(earlier.ItemCode, earlier.Label, answer?.Answer ?? earlier.Answer, answer?.Note ?? earlier.Note));
        }

        return result;
    }

    /// <summary>
    /// Filings on the case still a draft or waiting for the prosecutor: they keep it from being suspended or closed. One whose arrest a court sealed is
    /// left out for everybody (3.3 B15 g): a refusal that counted it would tell of it.
    /// </summary>
    public static Task<int> CountOpenFilingsAsync(IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken)
        => db.CaseFilings.WhereArrestNotSealed(db)
            .CountAsync(f => f.CaseId == caseId && (f.Status == CaseFilings.Draft || f.Status == CaseFilings.Filed), cancellationToken);

    public static Task<bool> OtherFilingsWithProsecutorAsync(IApplicationDbContext db, CaseFiling filing, CancellationToken cancellationToken)
        => db.CaseFilings.WhereArrestNotSealed(db).AnyAsync(f =>
            f.CaseId == filing.CaseId && f.Id != filing.Id &&
            (f.Status == CaseFilings.Filed || f.Status == CaseFilings.Accepted), cancellationToken);

    /// <summary>The next number on the case. Every filing counts, one closed with a sealed arrest too: its number is not given again.</summary>
    public static async Task<int> NextNumberAsync(IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken)
        => (await db.CaseFilings.Where(f => f.CaseId == caseId).MaxAsync(f => (int?)f.Number, cancellationToken) ?? 0) + 1;

    /// <summary>The agency's filing settings: whether unanswered checklist items block filing, and the in-custody deadline in days (0 = off).</summary>
    public static async Task<(bool ChecklistBlocks, int InCustodyDays)> GetSettingsAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return (CaseFilingChecklistModes.Blocks(settings.Effective(ConfigurationKeys.CaseFilingChecklistMode)),
            settings.EffectiveInt(ConfigurationKeys.CaseFilingInCustodyDays));
    }

    /// <summary>Saves a filing change, turning a lost race into a message.</summary>
    public static async Task SaveAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A concurrency token, or a unique number (two disclosures on one filing at once, which
            // change no filing column and so bump no row version).
            throw new InvalidOperationException("Someone else changed this case or filing at the same time. Reload the case and try again.");
        }
    }
}

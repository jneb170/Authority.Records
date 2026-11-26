using Modules.Records.Application.Names.Merging;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges;
using Modules.Records.Application.DTOs;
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
    /// <summary>
    /// Loads a filing and its case for change. The Agency and Jurisdiction query filters hide another
    /// agency's filings, so "not found" also covers "not yours".
    /// </summary>
    public static async Task<(Case Case, CaseFiling Filing)> LoadAsync(IApplicationDbContext db, Guid filingId, CancellationToken cancellationToken)
    {
        var filing = await db.CaseFilings.FirstOrDefaultAsync(f => f.Id == filingId, cancellationToken)
                     ?? throw new InvalidOperationException("Filing not found.");
        var caseRecord = await CaseCommandSupport.LoadAsync(db, filing.CaseId, cancellationToken);
        return (caseRecord, filing);
    }

    /// <summary>Filing, deciding and disclosing are for the case's primary investigator, or a supervisor or admin.</summary>
    public static void EnsureCanFile(Case caseRecord, Guid userId, ICurrentUserContext currentUser, string action)
        => CaseCommandSupport.EnsureCanWork(caseRecord, userId, currentUser, action);

    /// <summary>
    /// Checks a filing's defendant, arrest, office and charges against the case and the agency, and
    /// copies each charge from the catalog. The defendant is a person on the report or the person an
    /// arrest linked to the incident is of; the arrest is linked to the incident and of the
    /// defendant; the office is one of the agency's active prosecutor offices; each charge is active
    /// and, when the offense date is known, in effect on it, and each charge not in
    /// <paramref name="alreadyOnFiling"/> follows the agency's state's law. A charge already on the
    /// record may stay even if retired (<see cref="ResolveChargesAsync"/>): the arrest's charges count,
    /// since the form starts a filing from them, as do <paramref name="alreadyOnFiling"/> and <paramref name="onRecord"/>.
    /// </summary>
    public static async Task<CaseFilingDetails> ResolveDetailsAsync(
        IApplicationDbContext db,
        Case caseRecord,
        Guid defendantNameId,
        Guid? arrestId,
        Guid prosecutorOfficeId,
        string custodyStatus,
        IReadOnlyList<FilingChargeInput> charges,
        CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? alreadyOnFiling = null,
        IReadOnlyCollection<Guid>? onRecord = null)
    {
        if (arrestId == Guid.Empty)
            arrestId = null;

        // A filing form opened before a name merge still holds the retired defendant; the
        // report's links now point at the survivor, so the filing takes the survivor too.
        if (await ActiveNames.FindAsync(db, defendantNameId, caseRecord.JurisdictionId, cancellationToken) is { } active)
            defendantNameId = active.Id;

        List<Guid> arrestCharges = [];
        if (arrestId is { } aid)
        {
            var arrest = await (
                    from link in db.IncidentArrestLinks.AsNoTracking()
                    where link.IncidentId == caseRecord.IncidentId && link.ArrestId == aid
                    join a in db.Arrests.AsNoTracking() on link.ArrestId equals a.Id
                    select new { a.NameId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException("Choose an arrest linked to this case's incident.");
            if (arrest.NameId is { } arrested && arrested != defendantNameId)
                throw new InvalidOperationException("That arrest is of someone else. Choose the defendant's arrest, or none.");

            arrestCharges = await db.ArrestChargeLinks.AsNoTracking()
                .Where(l => l.ArrestId == aid)
                .Select(l => l.ChargeId)
                .ToListAsync(cancellationToken);
        }

        if (!await IsCaseDefendantAsync(db, caseRecord, defendantNameId, cancellationToken))
            throw new InvalidOperationException("Choose the defendant from the people on the report or an arrest linked to it.");

        var officeOk = await db.PicklistItems.AnyAsync(p =>
            p.Id == prosecutorOfficeId &&
            p.AgencyId == caseRecord.AgencyId &&
            p.PicklistType == PicklistTypes.ProsecutorOffice &&
            p.IsActive, cancellationToken);
        if (!officeOk)
            throw new InvalidOperationException("Choose one of the agency's prosecutor offices.");

        var details = await ResolveChargesAsync(db, caseRecord, charges, cancellationToken, alreadyOnFiling,
            [.. onRecord ?? [], .. arrestCharges]);
        return new CaseFilingDetails(defendantNameId, arrestId, prosecutorOfficeId, custodyStatus, details);
    }

    /// <summary>
    /// Copies each charge from the catalog: active and, when the offense date is known, in effect on it. A charge
    /// not in <paramref name="alreadyOnFiling"/> must also follow the agency's state's law
    /// (<see cref="ChargeAvailability"/>): a charge the filing already carries stays when the agency's state changes.
    /// </summary>
    /// <param name="alreadyOnFiling">Charges the filing already carries.</param>
    /// <param name="onRecord">
    /// Other charges already on the record the filing comes from: its arrest's, or those of the filing it refiles.
    /// These and <paramref name="alreadyOnFiling"/> may stay even if since retired (inactive), so a case can be filed
    /// on the charges it was made on; a charge newly added must be active.
    /// </param>
    public static async Task<IReadOnlyList<CaseFilingChargeDetails>> ResolveChargesAsync(
        IApplicationDbContext db, Case caseRecord, IReadOnlyList<FilingChargeInput> charges, CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? alreadyOnFiling = null, IReadOnlyCollection<Guid>? onRecord = null)
    {
        bool OnRecord(Guid id) => alreadyOnFiling?.Contains(id) == true || onRecord?.Contains(id) == true;

        var ids = charges.Select(c => c.ChargeId).Distinct().ToList();
        var catalog = await db.Charges.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        var occurredUtc = await db.Incidents.AsNoTracking()
            .Where(i => i.Id == caseRecord.IncidentId)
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

        var details = new List<CaseFilingChargeDetails>();
        foreach (var input in charges)
        {
            if (!catalog.TryGetValue(input.ChargeId, out var charge) || (!charge.IsActive && !OnRecord(charge.Id)))
                throw new InvalidOperationException("Choose each charge from the active charge catalog.");
            if (offenseDate is { } occurred && !charge.IsEffectiveOn(occurred))
                throw new InvalidOperationException(
                    $"\"{charge.OffenseName}\" was not in effect on the offense date. Choose the version in effect then.");

            details.Add(new CaseFilingChargeDetails(
                charge.Id,
                input.Counts,
                charge.OffenseName,
                ChargeLabels.Statute(charge.StatuteCode, charge.StatuteCitation),
                ChargeLabels.Level(charge.OffenseLevel, charge.ChargeLevel, charge.StateClass),
                charge.DpsOffenseCode));
        }

        return details;
    }

    /// <summary>A person involved on the case's incident, or the subject of an arrest linked to it.</summary>
    public static async Task<bool> IsCaseDefendantAsync(IApplicationDbContext db, Case caseRecord, Guid nameId, CancellationToken cancellationToken)
    {
        if (nameId == Guid.Empty)
            return false;

        var involved = await db.NameInvolvements.AsNoTracking().AnyAsync(i =>
            i.OwnerType == InvolvementOwnerTypes.Incident &&
            i.OwnerId == caseRecord.IncidentId &&
            i.NameId == nameId &&
            i.UnlinkedAtUtc == null, cancellationToken);
        if (involved)
            return true;

        return await (
                from link in db.IncidentArrestLinks.AsNoTracking()
                where link.IncidentId == caseRecord.IncidentId
                join a in db.Arrests.AsNoTracking() on link.ArrestId equals a.Id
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

    /// <summary>Filings on the case still a draft or waiting for the prosecutor: they keep it from being suspended or closed.</summary>
    public static Task<int> CountOpenFilingsAsync(IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken)
        => db.CaseFilings.CountAsync(f => f.CaseId == caseId && (f.Status == CaseFilings.Draft || f.Status == CaseFilings.Filed), cancellationToken);

    public static Task<bool> OtherFilingsWithProsecutorAsync(IApplicationDbContext db, CaseFiling filing, CancellationToken cancellationToken)
        => db.CaseFilings.AnyAsync(f =>
            f.CaseId == filing.CaseId && f.Id != filing.Id &&
            (f.Status == CaseFilings.Filed || f.Status == CaseFilings.Accepted), cancellationToken);

    public static async Task<int> NextNumberAsync(IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken)
        => (await db.CaseFilings.Where(f => f.CaseId == caseId).MaxAsync(f => (int?)f.Number, cancellationToken) ?? 0) + 1;

    /// <summary>The agency's filing settings: whether unanswered checklist items block filing, and the in-custody deadline in days (0 = off).</summary>
    public static async Task<(bool ChecklistBlocks, int InCustodyDays)> GetSettingsAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        string[] keys = [ConfigurationKeys.CaseFilingChecklistMode, ConfigurationKeys.CaseFilingInCustodyDays];
        var values = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .Select(c => new { c.Key, c.Value })
            .ToListAsync(cancellationToken);
        string? Value(string key) => values.FirstOrDefault(v => v.Key == key)?.Value?.Trim();

        var days = int.TryParse(Value(ConfigurationKeys.CaseFilingInCustodyDays), out var d) && d is >= 0 and <= 30 ? d : 0;
        return (CaseFilingChecklistModes.Blocks(Value(ConfigurationKeys.CaseFilingChecklistMode)), days);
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

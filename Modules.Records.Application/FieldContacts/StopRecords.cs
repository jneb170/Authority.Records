using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// Which stop a citation or an arrest came from (roadmap 1.17, amendments A4 and A5): the officer's answer on the record, and the
/// motor vehicle stop recorded for it. Whether one is recorded is read whatever the caller may see of it (<c>ReadToDecide</c>): a
/// restricted stop still counts, so no record is said to lack a stop that would then be recorded twice. Only that there is one is
/// ever told, never which.
/// </summary>
internal static class StopRecords
{
    /// <summary>The refusal of a second stop for one citation or arrest, so that no stop is counted twice (D14).</summary>
    public const string ExistsCode = "stop-contact-exists";

    /// <summary>The refusal of an answer to "from a motor vehicle stop" that the state does not ask or a recorded stop contradicts.</summary>
    public const string AnswerCode = "motor-vehicle-stop.answer";


    public const string NotAskedMessage = "Your agency's state does not ask for stop data.";
    public const string RecordTypeMessage = "Stop data is recorded from a citation or an arrest.";

    /// <summary>The records a stop leads to: a citation and an arrest.</summary>
    public static bool MayComeFromStop(string? recordType) => recordType is InvolvementOwnerTypes.Citation or InvolvementOwnerTypes.Arrest;

    /// <summary>The citation or arrest a request names, for its audit row; none for a type the request is refused for.</summary>
    public static IEnumerable<AuditSubject> Subject(string recordType, Guid recordId) => recordType switch
    {
        InvolvementOwnerTypes.Citation => [AuditSubject.ById(AuditSubjects.Citation, recordId)],
        InvolvementOwnerTypes.Arrest => [AuditSubject.ById(AuditSubjects.Arrest, recordId)],
        _ => [],
    };

    /// <summary>What a citation or arrest says of its stop.</summary>
    /// <param name="FromMotorVehicleStop">The officer's answer; null while there is none.</param>
    /// <param name="DataMissing">It came from a stop, the agency records stop data, and no submitted stop holds any for it.</param>
    public sealed record Answer(bool? FromMotorVehicleStop, bool DataMissing);

    /// <summary>
    /// Whether the agency records stop data here: its state asks for it (A3), and the field contacts module is on. An agency that
    /// switched the module off keeps its stops in another system, so nothing here is missing them.
    /// </summary>
    public static async Task<bool> AreKeptAsync(IApplicationDbContext db, Guid agencyId, AgencySettings settings, CancellationToken cancellationToken) =>
        settings.State.RequiresMotorVehicleStopData
        && !await db.AgencyModules.AsNoTracking().AnyAsync(
            m => m.AgencyId == agencyId && m.ModuleKey == ModuleCatalog.FieldContacts && !m.IsEnabled, cancellationToken);

    /// <summary>
    /// The records of <paramref name="recordType"/> with a submitted stop that holds stop data. In another query it switches the
    /// soft-delete and visibility filters off for the whole of it (<c>ReadToDecide</c>), which then states its own.
    /// </summary>
    public static IQueryable<Guid> RecordedFor(IApplicationDbContext db, string recordType) =>
        Stops(db).Where(c => c.ContactStatus == FieldContactStatus.Submitted && c.StopData != null)
            .SelectMany(c => c.Links, (c, l) => new { l.RecordType, l.RecordId })
            .Where(l => l.RecordType == recordType)
            .Select(l => l.RecordId);

    public static Task<bool> IsRecordedAsync(IApplicationDbContext db, string recordType, Guid recordId, CancellationToken cancellationToken) =>
        RecordedFor(db, recordType).AnyAsync(id => id == recordId, cancellationToken);

    /// <summary>
    /// The active agency's records of <paramref name="recordType"/> whose stop data is missing (<see cref="Answer.DataMissing"/>), for
    /// a list's filter; the ids of hidden and deleted ones too, so the list asks for those it shows
    /// (<see cref="RecordedFor"/> on why).
    /// </summary>
    public static async Task<IQueryable<Guid>> MissingDataAsync(IApplicationDbContext db, string recordType, CancellationToken cancellationToken)
    {
        var agencyId = db.Access.AgencyId;
        var kept = agencyId != Guid.Empty
            && await AreKeptAsync(db, agencyId, await AgencySettings.ReadAsync(db, agencyId, cancellationToken), cancellationToken);
        var recorded = RecordedFor(db, recordType);
        return recordType == InvolvementOwnerTypes.Citation
            ? db.Citations.Where(c => kept && c.AgencyId == agencyId && c.FromMotorVehicleStop == true && !recorded.Contains(c.Id)).Select(c => c.Id)
            : db.Arrests.Where(a => kept && a.AgencyId == agencyId && a.FromMotorVehicleStop == true && !recorded.Contains(a.Id)).Select(a => a.Id);
    }

    /// <summary>What each of the agency's <paramref name="ids"/> says of its stop; the ids are of records the caller may see.</summary>
    public static async Task<IReadOnlyDictionary<Guid, Answer>> AnswersAsync(
        IApplicationDbContext db, Guid agencyId, string recordType, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var answers = recordType == InvolvementOwnerTypes.Citation
            ? await db.Citations.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(c => ids.Contains(c.Id) && c.FromMotorVehicleStop != null)
                .Select(c => new { c.Id, c.FromMotorVehicleStop }).ToDictionaryAsync(c => c.Id, c => c.FromMotorVehicleStop, cancellationToken)
            : await db.Arrests.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(a => ids.Contains(a.Id) && a.FromMotorVehicleStop != null)
                .Select(a => new { a.Id, a.FromMotorVehicleStop }).ToDictionaryAsync(a => a.Id, a => a.FromMotorVehicleStop, cancellationToken);
        var fromStops = answers.Where(a => a.Value == true).Select(a => a.Key).ToList();
        var missing = new HashSet<Guid>();
        if (fromStops.Count > 0
            && await AreKeptAsync(db, agencyId, await AgencySettings.ReadAsync(db, agencyId, cancellationToken), cancellationToken))
            missing = [.. fromStops.Except(await RecordedFor(db, recordType).Where(id => fromStops.Contains(id)).ToListAsync(cancellationToken))];
        return answers.ToDictionary(a => a.Key, a => new Answer(a.Value, missing.Contains(a.Key)));
    }

    /// <summary>Refuses to tie a second stop to a citation or an arrest. An incident may have several.</summary>
    /// <param name="stopId">The stop being tied, which may be tied to it already; null for one being recorded.</param>
    public static async Task EnsureNoOtherAsync(
        IApplicationDbContext db, string recordType, Guid recordId, Guid? stopId, CancellationToken cancellationToken)
    {
        if (!MayComeFromStop(recordType))
            return;
        if (await Stops(db).AnyAsync(c => c.Id != stopId && c.Links.Any(l => l.RecordType == recordType && l.RecordId == recordId), cancellationToken))
            throw new DomainException(ExistsCode,
                $"A motor vehicle stop is already recorded for this {recordType.ToLowerInvariant()}. A stop is recorded once, whatever it led to.");
    }

    /// <summary><see cref="EnsureNoOtherAsync(IApplicationDbContext, string, Guid, Guid?, CancellationToken)"/> for every record <paramref name="contact"/> is tied to, when it is a stop.</summary>
    public static async Task EnsureNoOtherAsync(IApplicationDbContext db, FieldContact contact, CancellationToken cancellationToken)
    {
        if (contact.Kind != FieldContactKind.MotorVehicleStop)
            return;
        foreach (var link in contact.Links)
        {
            await EnsureNoOtherAsync(db, link.RecordType, link.RecordId, contact.Id, cancellationToken);
            await TouchAsync(db, link.RecordType, link.RecordId, cancellationToken);
        }
    }

    /// <summary>
    /// Whether a stop may be tied to a citation or an arrest the caller sees: it has no other
    /// (<see cref="EnsureNoOtherAsync(IApplicationDbContext, string, Guid, Guid?, CancellationToken)"/>), and does not say that it
    /// came from none.
    /// </summary>
    public static async Task EnsureMayTieAsync(
        IApplicationDbContext db, string recordType, Guid recordId, Guid? stopId, CancellationToken cancellationToken)
    {
        await EnsureNoOtherAsync(db, recordType, recordId, stopId, cancellationToken);
        var answer = recordType switch
        {
            InvolvementOwnerTypes.Citation => await db.Citations.AsNoTracking().Where(c => c.Id == recordId)
                .Select(c => c.FromMotorVehicleStop).FirstOrDefaultAsync(cancellationToken),
            InvolvementOwnerTypes.Arrest => await db.Arrests.AsNoTracking().Where(a => a.Id == recordId)
                .Select(a => a.FromMotorVehicleStop).FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };
        if (answer == false)
            throw new DomainException(AnswerCode,
                $"This {recordType.ToLowerInvariant()} says it did not come from a motor vehicle stop. Change that answer first.");
    }

    /// <summary>
    /// Makes the save that ties a stop to a citation or an arrest a conflict with another that does the same meanwhile, so that two
    /// users at once cannot record two stops for it.
    /// </summary>
    public static async Task TouchAsync(IApplicationDbContext db, string recordType, Guid recordId, CancellationToken cancellationToken)
    {
        if (recordType == InvolvementOwnerTypes.Citation
            && await db.Citations.ReadToDecide(db.Access).FirstOrDefaultAsync(c => c.Id == recordId, cancellationToken) is { } citation)
            db.TouchConcurrencyToken(citation);
        else if (recordType == InvolvementOwnerTypes.Arrest
                 && await db.Arrests.ReadToDecide(db.Access).FirstOrDefaultAsync(a => a.Id == recordId, cancellationToken) is { } arrest)
            db.TouchConcurrencyToken(arrest);
    }

    /// <summary>
    /// Refuses an answer to "from a motor vehicle stop" on a citation or an arrest of an agency whose state asks no stop data, and
    /// "no" while a stop is recorded for it. An answer the record already has may be sent back.
    /// </summary>
    /// <param name="recordId">The citation or arrest; null for one being created.</param>
    public static async Task EnsureMayAnswerAsync(
        IApplicationDbContext db, Guid agencyId, bool? answer, bool? stored, string recordType, Guid? recordId, CancellationToken cancellationToken)
    {
        if (answer is null || answer == stored)
            return;
        if (!(await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).State.RequiresMotorVehicleStopData)
            throw new DomainException(AnswerCode, "Your agency's state does not ask whether a record came from a motor vehicle stop.");
        if (answer == false && recordId is { } id
            && await Stops(db).AnyAsync(c => c.Links.Any(l => l.RecordType == recordType && l.RecordId == id), cancellationToken))
            throw new DomainException(AnswerCode,
                $"A motor vehicle stop is recorded for this {recordType.ToLowerInvariant()}, so it came from one. Take the link away first if that is wrong.");
    }

    /// <summary>A stop's offense charged is a charge of the agency's catalog in use; one already on the stop may have been retired since.</summary>
    public static async Task EnsureChargeAsync(
        IApplicationDbContext db, Guid agencyId, FieldContactStopData answers, FieldContactStopData? stored, CancellationToken cancellationToken)
    {
        if (answers.OffenseChargeId is not { } id || id == stored?.OffenseChargeId)
            return;
        var active = await db.Charges.AsNoTracking().Where(c => c.Id == id && c.AgencyId == agencyId).Select(c => (bool?)c.IsActive)
            .FirstOrDefaultAsync(cancellationToken);
        if (active != true)
            throw FieldContact.Invalid(active is null
                ? "The offense charged is not in the agency's charge catalog."
                : "The offense charged is no longer in use in the agency's charge catalog.");
    }

    private static IQueryable<FieldContact> Stops(IApplicationDbContext db) =>
        db.FieldContacts.AsNoTracking().ReadToDecide(db.Access).Where(c => !c.IsDeleted && c.Kind == FieldContactKind.MotorVehicleStop);
}

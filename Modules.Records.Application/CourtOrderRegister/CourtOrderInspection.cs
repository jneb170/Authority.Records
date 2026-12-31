using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

// The inspection order (roadmap 1.20 PR 7c; 3.3 D19, amendment B12): an order that lets a person it names see sealed records. It changes no record and
// gives nobody a wider read. Only a custodian of records logs, sees or works one (D21): everybody else is told that the order is not there. The custodian
// lists the sealed records, opens the order, prints each record for the person named until the order's last day, and closes it. Every print is logged
// against the order. What is typed from the order (whom it names, why) is left out of the audit trail like the subject (D25).

/// <summary>What an inspection order says beside what every order says: whom it lets see the records, why, and until when.</summary>
/// <param name="InspectorKind">One of the kinds of inspector the order's kind offers (<see cref="CourtOrderKindDto.Inspectors"/>).</param>
/// <param name="EndsOn">The last day the order allows the inspection. Where the order gives none, the day the inspection is to be over.</param>
/// <param name="ReleasedTo">Where the court ordered the records released after the inspection, the petitioner they are released to.</param>
public sealed record CourtOrderInspectionInput(
    string? InspectorKind,
    [property: AuditRedact(AuditMask.Omit)] string? InspectorName,
    [property: AuditRedact(AuditMask.Omit)] string? Purpose,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? EndsOn,
    [property: AuditRedact(AuditMask.Omit)] string? ReleasedTo = null)
{
    public CourtOrderInspectionDetails ToDetails() => new(InspectorKind, InspectorName, Purpose, EndsOn, ReleasedTo);
}

/// <summary>
/// Corrects whom an inspection order names, why and until when, while the order is open: the court extends the inspection, or orders the records released
/// to the petitioner after it. The whole of it is replaced.
/// </summary>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record SetCourtOrderInspectionCommand(Guid Id, Guid? ExpectedVersion, CourtOrderInspectionInput Inspection) : IRequest;

/// <summary>
/// A custodian of records opens an inspection order (D19): from then until its last day the records it lists can be printed for the person it names. There
/// is no scope to confirm and no second person: nothing is changed, and every print is logged.
/// </summary>
/// <param name="ScopeVersion">The list of records the custodian was shown.</param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record OpenCourtOrderInspectionCommand(Guid Id, Guid ScopeVersion) : IRequest;

/// <summary>
/// A custodian of records closes an inspection order (D19, B12): the inspection is over, and no letter is owed. Before it was opened it is closed as
/// withdrawn, which takes saying why. One custodian closes it.
/// </summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record CloseCourtOrderInspectionCommand(
    Guid Id, Guid? ExpectedVersion, [property: AuditRedact(AuditMask.Omit)] string? Note = null) : IRequest;

/// <summary>
/// Prints one sealed record of an open inspection order for the person the order names (D19, B12). Refused before the order is opened, after its last day,
/// and for a record that is not sealed any more. Each page says that the record is sealed, the order's number and whom it was printed for, or, where the
/// court ordered the records released, whom they are released to. The print is logged against the order before it is returned. Where the paper goes to somebody who is
/// not a criminal justice agency (<see cref="CourtOrder.InspectionCopyIsPrivate"/>) it is the narrower copy (<see cref="CourtOrderPrivateCopyPaper"/>), refused until it is
/// said whose record each line is and every text of the record is answered.
/// </summary>
/// <remarks>
/// As with a return package, the order's rows in the output log and the audit trail name no record (D21, D25), and the record's own rows read as its own
/// print would write them: nothing leads from one to the other for somebody who may not read the register.
/// </remarks>
[RequiresPermission(Permissions.RestrictedSealed)]
[Audited(AuditKind.Print, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record PrintSealedRecordForInspectionCommand(Guid Id, Guid LineId) : IRequest<RecordReport>;

/// <summary>An inspection order as its page shows it.</summary>
/// <param name="ForCriminalJustice">
/// The paper goes to a prosecutor, a court or a state department and to nobody else: a record is printed for them whole. Anybody else, a petitioner the
/// court released the records to among them, gets a copy without what the law keeps from them, once a custodian answered for each of its texts
/// (<paramref name="CopyLines"/>).
/// </param>
/// <param name="HasEnded">The order's last day has passed on the agency's calendar: nothing more is printed under it.</param>
/// <param name="Opened">When a custodian of records opened it; null before.</param>
/// <param name="Prints">Every print handed out under it, oldest first.</param>
/// <param name="LeftOut">
/// Of an open order: the lines whose record has sealed records linked to it that are not on this order, and how many. The print of such a line says nothing
/// of them, so the custodian is told here. Where the court's order covers one, it goes on the order as a line of its own before the order is opened.
/// </param>
/// <param name="CopyLines">
/// Of an open order whose copy goes to somebody who is not a criminal justice agency: how far each line that can be printed is from its copy. Empty for any other.
/// </param>
public sealed record CourtOrderInspectionDto(
    string InspectorKind,
    string InspectorKindLabel,
    bool ForCriminalJustice,
    string InspectorName,
    string Purpose,
    DateOnly EndsOn,
    bool HasEnded,
    string? ReleasedTo,
    CourtOrderStepDto? Opened,
    IReadOnlyList<CourtOrderInspectionPrintDto> Prints,
    IReadOnlyList<CourtOrderInspectionLeftOutDto> LeftOut,
    IReadOnlyList<CourtOrderInspectionCopyLineDto> CopyLines);

/// <summary>One print handed out under an inspection order, with what the order said when it was made.</summary>
/// <param name="LineId">The line of the order whose record was printed.</param>
/// <param name="OutputNumber">Its number in the output log, as on the paper.</param>
/// <param name="ReleasedTo">The petitioner the copy was released to by the court; null for one made to be inspected.</param>
public sealed record CourtOrderInspectionPrintDto(
    Guid LineId, string OutputNumber, DateTime PrintedAtUtc, Guid PrintedByUserId, string InspectorKindLabel, string InspectorName, string Purpose, DateOnly EndsOn,
    string? ReleasedTo);

/// <summary>How many sealed records linked to a line's record are not on the order, and so not on that line's print.</summary>
public sealed record CourtOrderInspectionLeftOutDto(Guid LineId, int Records);

/// <summary>What the copy of one line's record for somebody who is not a criminal justice agency waits for (<see cref="GetInspectionCopyReviewQuery"/>).</summary>
/// <param name="IsPersonSaid">It was said whose record it is.</param>
/// <param name="TextsWaiting">
/// How many of its texts nobody has answered as they are now. Null while they cannot be listed: it is not said whose record every line is, the copy is refused, or the
/// record is one the caller cannot open.
/// </param>
public sealed record CourtOrderInspectionCopyLineDto(Guid LineId, bool IsPersonSaid, int? TextsWaiting)
{
    public bool IsReady => IsPersonSaid && TextsWaiting == 0;
}

/// <summary>A kind of inspector an inspection order can name (B12).</summary>
public sealed record CourtOrderInspectorKindDto(string Code, string Label, bool IsCriminalJustice);

internal static class CourtOrderInspections
{
    public const string NotSealedMessage =
        "An inspection order lists sealed records only. This record is not sealed, so it is shown as any other record is, and nothing is printed for it under "
        + "such an order.";

    private const string CustodianLogs = "Only a custodian of records logs an order that lets somebody see sealed records.";

    /// <summary>
    /// Refuses the logging of an inspection order by anybody but a custodian of records (D19): it names a person who has sealed records. Asked of the
    /// permission that only that role can hold.
    /// </summary>
    public static void RequireCustodianToLog(RecordAccess access, CourtOrderKind kind)
    {
        if (kind.Effect == CourtOrders.Inspect && access.SealedRecordsHidden)
            throw new DomainException(CourtOrders.CustodianCode, CustodianLogs);
    }

    /// <summary>
    /// Refuses a line, or a print, for a record that is not sealed now (B12): a case with its report. Whoever asks is a custodian of records, who alone is
    /// shown such an order, so the answer tells them nothing they may not know.
    /// </summary>
    public static async Task RequireSealedAsync(IApplicationDbContext db, Guid recordId, CancellationToken cancellationToken)
    {
        if ((await SealedMarking.SealedAmongAsync(db, [recordId], cancellationToken)).Count == 0)
            throw new DomainException(CourtOrders.InspectionNotSealedCode, NotSealedMessage);
    }

    /// <summary>Refuses the opening, or a print, where a record is deleted: it has no report to print until somebody restores it.</summary>
    public static async Task RequireNotDeletedAsync(IApplicationDbContext db, IReadOnlyList<CourtOrderScopeLine> lines, CancellationToken cancellationToken)
    {
        if (await PrintCourtOrderReturnPackageHandler.DeletedAsync(db, db.Access, lines.Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken) > 0)
            throw new DomainException("court-order.deleted",
                "A record this order lists is deleted, so it cannot be printed. Restore it, or take it off the order before the order is opened.");
    }

    /// <summary>
    /// The sealed records linked to each record the order lists that the order does not list: another person's arrest on a listed report, the report of a
    /// listed arrest, the arrest a listed case's filing names. An order that lets somebody see some sealed records opens no other, so the print of the listed
    /// one says nothing of them (D19). For the count the custodian is told, without those that are deleted, which no report lists.
    /// </summary>
    public static async Task<ILookup<Guid, Guid>> SealedBesideAsync(
        IApplicationDbContext db, CourtOrder order, bool withDeleted, CancellationToken cancellationToken)
    {
        List<Guid> Listed(string recordType) => order.ScopeLines.Where(l => l.RecordType == recordType).Select(l => l.RecordId).ToList();
        List<Guid> arrests = Listed(CourtOrders.ArrestRecord), citations = Listed(CourtOrders.CitationRecord),
            incidents = Listed(CourtOrders.IncidentRecord), cases = Listed(CourtOrders.CaseRecord);
        var beside = new List<(Guid Listed, Guid Beside)>();
        foreach (var l in await db.IncidentArrestLinks.AsNoTracking().Where(l => arrests.Contains(l.ArrestId) || incidents.Contains(l.IncidentId))
                     .Select(l => new { l.ArrestId, l.IncidentId }).ToListAsync(cancellationToken))
            beside.AddRange([(l.ArrestId, l.IncidentId), (l.IncidentId, l.ArrestId)]);
        // An arrest keeps its primary incident when the link to it is taken off, and its print names it.
        foreach (var a in await db.Arrests.AsNoTracking().ReadToDecide(db.Access).Where(a => arrests.Contains(a.Id) && a.PrimaryIncidentId != null)
                     .Select(a => new { a.Id, IncidentId = a.PrimaryIncidentId!.Value }).ToListAsync(cancellationToken))
            beside.Add((a.Id, a.IncidentId));
        foreach (var l in await db.IncidentCitationLinks.AsNoTracking().Where(l => citations.Contains(l.CitationId) || incidents.Contains(l.IncidentId))
                     .Select(l => new { l.CitationId, l.IncidentId }).ToListAsync(cancellationToken))
            beside.AddRange([(l.CitationId, l.IncidentId), (l.IncidentId, l.CitationId)]);
        foreach (var f in await db.CaseFilings.AsNoTracking().Where(f => cases.Contains(f.CaseId) && f.ArrestId != null)
                     .Select(f => new { f.CaseId, ArrestId = f.ArrestId!.Value }).ToListAsync(cancellationToken))
            beside.Add((f.CaseId, f.ArrestId));

        var listed = order.ScopeLines.Select(l => l.RecordId).ToHashSet();
        var asked = beside.Select(b => b.Beside).Where(id => !listed.Contains(id)).Distinct().ToList();
        var closed = asked.Count == 0 ? []
            : (await SealedRecords.Ids(db).Where(id => asked.Contains(id)).ToListAsync(cancellationToken)).ToHashSet();
        if (closed.Count > 0 && !withDeleted)
            closed.ExceptWith(await db.Arrests.ReadToDecide(db.Access).Where(x => x.IsDeleted && closed.Contains(x.Id)).Select(x => x.Id)
                .Concat(db.Citations.ReadToDecide(db.Access).Where(x => x.IsDeleted && closed.Contains(x.Id)).Select(x => x.Id))
                .Concat(db.Incidents.ReadToDecide(db.Access).Where(x => x.IsDeleted && closed.Contains(x.Id)).Select(x => x.Id))
                .ToListAsync(cancellationToken));
        return beside.Where(b => closed.Contains(b.Beside)).Distinct().ToLookup(b => b.Listed, b => b.Beside);
    }

    /// <summary>
    /// A sealing order is being lifted: closes each open inspection order of the agency that lists a record the seal comes off and nothing that is sealed
    /// after it (B12), whether it was this order that sealed the rest or one lifted before. A record that another sealing order in force still seals stays
    /// sealed, and an inspection order that lists it stays open. The caller has taken the seal off in the context and saves, with the lift.
    /// </summary>
    /// <param name="onlyLine">The one line whose seal comes off: a record retained and closed whose line ends (D16). Null when the order is lifted whole.</param>
    public static async Task CloseWhereSealLiftedAsync(
        IApplicationDbContext db, CourtOrder lifted, Guid byUserId, DateTime nowUtc, CancellationToken cancellationToken, Guid? onlyLine = null)
    {
        var marked = lifted.ScopeLines.Where(l => onlyLine is null ? l.Seals : l.Id == onlyLine).Select(l => l.RecordId).Distinct().ToList();
        if (marked.Count == 0)
            return;
        // Whoever else holds the seal keeps it on (B11 (1)): another order that seals, or a record retained and closed whose line has not ended.
        var kept = await db.CourtOrders.AsNoTracking().Where(o => o.AgencyId == lifted.AgencyId).SealHolders().Except(lifted.Id, onlyLine)
            .Where(h => marked.Contains(h.RecordId)).Select(h => h.RecordId).ToListAsync(cancellationToken);
        var unsealed = marked.Except(kept).ToHashSet();
        if (unsealed.Count == 0)
            return;
        // A case carries its report's seal, whether this order lists the case, its report or both, and an inspection order can list the case.
        var ofReports = await db.Cases.AsNoTracking().ReadToDecide(db.Access)
            .Where(c => c.AgencyId == lifted.AgencyId && unsealed.Contains(c.IncidentId)).Select(c => c.Id).ToListAsync(cancellationToken);
        var touched = unsealed.Concat(ofReports).Distinct().ToList();

        var inspections = await db.CourtOrders
            .Where(o => o.AgencyId == lifted.AgencyId && o.Effect == CourtOrders.Inspect && CourtOrders.OpenStatuses.Contains(o.Status)
                        && o.ScopeLines.Any(l => touched.Contains(l.RecordId)))
            .ToListAsync(cancellationToken);
        await CloseWhereNothingIsSealedAsync(db, db.Access, inspections, unsealed, byUserId, nowUtc, cancellationToken);
    }

    /// <summary>Closes those of <paramref name="inspections"/>, open inspection orders, that list nothing sealed any more (B12). The caller saves.</summary>
    /// <param name="access">To the agency whose orders they are: nobody is signed in to the check after a restore, and asking who is fails there.</param>
    /// <param name="unsealed">The records whose seal comes off in the save that follows: the database still says that they are sealed.</param>
    /// <param name="byUserId">Null for the check after a restore.</param>
    public static async Task CloseWhereNothingIsSealedAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<CourtOrder> inspections, IReadOnlySet<Guid> unsealed, Guid? byUserId, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (inspections.Count == 0)
            return;
        var listed = inspections.SelectMany(o => o.ScopeLines).Select(l => l.RecordId).Distinct().ToList();
        var reportOf = await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => listed.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        Guid MarkOf(Guid recordId) => reportOf.GetValueOrDefault(recordId, recordId);
        var marks = listed.Select(MarkOf).Distinct().ToList();
        // As the database has it before the lift is saved: what this lift unseals is still among them.
        var carried = (await SealedRecords.Ids(db).Where(id => marks.Contains(id)).ToListAsync(cancellationToken)).ToHashSet();
        carried.ExceptWith(unsealed);
        var stillSealed = listed.Where(id => carried.Contains(MarkOf(id))).ToHashSet();
        foreach (var inspection in inspections)
            inspection.SealLifted(stillSealed, byUserId, nowUtc);
    }

    /// <summary>The order's page: whom it names and what was printed under it. Null for any other order.</summary>
    public static async Task<CourtOrderInspectionDto?> ReadAsync(
        IApplicationDbContext db, CourtOrder order, DateOnly today, Func<DateTime?, Guid?, CourtOrderStepDto?> step, IReadOnlySet<Guid> readableLines,
        TimeZoneInfo zone, CourtOrderSettings settings, CancellationToken cancellationToken)
    {
        if (!order.IsInspection || order.InspectorKind is not { } kindCode || order.InspectionEndsOn is not { } ends)
            return null;
        var kinds = CourtOrderKinds.FindAny(order.KindCode);
        string Label(string code) => kinds?.FindInspector(code)?.Label ?? code;
        var made = order.InspectionPrints.ToDictionary(p => p.Id);
        var outputs = made.Keys.ToList();
        // One that was refused or failed before it was handed out stays in the output log as prepared, and nobody was shown it.
        var prints = await db.RecordOutputs.AsNoTracking()
            .Where(o => o.AgencyId == order.AgencyId && o.Outcome == RecordOutputs.Completed && outputs.Contains(o.Id))
            .OrderBy(o => o.AtUtc).ThenBy(o => o.Number)
            .Select(o => new { o.Id, o.Year, o.Number, o.AtUtc, o.ByUserId })
            .ToListAsync(cancellationToken);
        var beside = order.IsOpen ? await SealedBesideAsync(db, order, withDeleted: false, cancellationToken) : null;
        return new CourtOrderInspectionDto(
            kindCode, Label(kindCode), !order.InspectionCopyIsPrivate, order.InspectorName ?? string.Empty, order.InspectionPurpose ?? string.Empty,
            ends, ends < today, order.InspectionReleasedTo, step(order.CarriedOutAtUtc, order.CarriedOutByUserId),
            prints.Select(o => (Output: o, Print: made[o.Id])).Select(p => new CourtOrderInspectionPrintDto(
                p.Print.LineId, RecordOutputs.FormatNumber(p.Output.Year, p.Output.Number), p.Output.AtUtc, p.Output.ByUserId, Label(p.Print.InspectorKind),
                p.Print.InspectorName, p.Print.Purpose, p.Print.EndsOn, p.Print.ReleasedTo)).ToList(),
            beside is null ? [] : order.ScopeLines.Where(l => beside.Contains(l.RecordId))
                .Select(l => new CourtOrderInspectionLeftOutDto(l.Id, beside[l.RecordId].Count())).ToList(),
            order is { IsOpen: true, InspectionCopyIsPrivate: true } ? await CopyLinesAsync(db, order, readableLines, zone, settings, cancellationToken) : []);
    }

    /// <summary>How far each line is from its copy. The order's page is shown whatever stands in the way, so nothing here refuses it.</summary>
    private static async Task<IReadOnlyList<CourtOrderInspectionCopyLineDto>> CopyLinesAsync(
        IApplicationDbContext db, CourtOrder order, IReadOnlySet<Guid> readableLines, TimeZoneInfo zone, CourtOrderSettings settings, CancellationToken cancellationToken)
    {
        var lines = CourtOrderPrivateCopyPeople.LinesOf(order);
        CourtOrderPrivateCopy? copy = null;
        if (lines.Count > 0 && lines.All(l => l.PersonNameId is not null && readableLines.Contains(l.Id))
            && await PrintCourtOrderReturnPackageHandler.DeletedAsync(db, db.Access, lines.Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken) == 0)
            try
            {
                copy = await CourtOrderPrivateCopy.ReadAsync(
                    db, order, await CourtOrderPrivateCopyRecords.ReadAsync(db, db.Access, lines, zone, cancellationToken), settings, cancellationToken);
            }
            catch (DomainException)
            {
                // The review says why (GetInspectionCopyReviewQuery), to whoever may read the records whole.
            }
        return lines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).Select(l => new CourtOrderInspectionCopyLineDto(l.Id, l.PersonNameId is not null, copy?.WaitingOn(l.Id))).ToList();
    }
}

public sealed class CourtOrderInspectionInputValidator : AbstractValidator<CourtOrderInspectionInput>
{
    public CourtOrderInspectionInputValidator()
    {
        RuleFor(x => x.InspectorKind).NotEmpty().MaximumLength(CourtOrders.InspectorKindMaxLength);
        RuleFor(x => x.InspectorName).NotEmpty().MaximumLength(CourtOrders.InspectorNameMaxLength);
        RuleFor(x => x.Purpose).NotEmpty().MaximumLength(CourtOrders.InspectionPurposeMaxLength);
        RuleFor(x => x.EndsOn).NotNull()
            .WithMessage("Give the last day the order allows the inspection. Where the order gives none, give the day the inspection is to be over.");
        RuleFor(x => x.ReleasedTo).MaximumLength(CourtOrders.InspectorNameMaxLength);
    }
}

public sealed class SetCourtOrderInspectionValidator : AbstractValidator<SetCourtOrderInspectionCommand>
{
    public SetCourtOrderInspectionValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Inspection).NotNull().SetValidator(new CourtOrderInspectionInputValidator());
    }
}

public sealed class OpenCourtOrderInspectionValidator : AbstractValidator<OpenCourtOrderInspectionCommand>
{
    public OpenCourtOrderInspectionValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ScopeVersion).NotEmpty();
    }
}

public sealed class CloseCourtOrderInspectionValidator : AbstractValidator<CloseCourtOrderInspectionCommand>
{
    public CloseCourtOrderInspectionValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Note).MaximumLength(CourtOrders.NoteMaxLength);
    }
}

public sealed class PrintSealedRecordForInspectionValidator : AbstractValidator<PrintSealedRecordForInspectionCommand>
{
    public PrintSealedRecordForInspectionValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
    }
}

public sealed class SetCourtOrderInspectionHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<SetCourtOrderInspectionCommand>
{
    public async Task Handle(SetCourtOrderInspectionCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.SetInspection(request.Inspection.ToDetails());
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class OpenCourtOrderInspectionHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser)
    : IRequestHandler<OpenCourtOrderInspectionCommand>
{
    public async Task Handle(OpenCourtOrderInspectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        // Only a custodian of records finds an inspection order (D21, WhereVisibleTo): to anybody else it is not there.
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        var now = DateTime.UtcNow;
        order.OpenInspection(request.ScopeVersion, CourtOrderRules.Today(zones, agencyId, now), tenant.GetUserId(), now);
        // Each record is still one the custodian can open, and still sealed: a seal lifted since the record was listed leaves nothing to inspect.
        if ((await CourtOrderRules.ReadableLinesAsync(db, currentUser, db.Access, order, cancellationToken)).Count != order.ScopeLines.Count)
            throw new DomainException("court-order.scope.unreadable", "This order lists a record you cannot open, so you cannot open the order.");
        var listed = order.ScopeLines.Select(l => l.RecordId).Distinct().ToList();
        if ((await SealedMarking.SealedAmongAsync(db, listed, cancellationToken)).Count != listed.Count)
            throw new DomainException(CourtOrders.InspectionNotSealedCode,
                "A record this order lists is not sealed any more. Take it off the order: an inspection order lists sealed records only.");
        await CourtOrderInspections.RequireNotDeletedAsync(db, order.ScopeLines, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class CloseCourtOrderInspectionHandler(IApplicationDbContext db, ITenantProvider tenant, ICourtOrderExecutor executor)
    : IRequestHandler<CloseCourtOrderInspectionCommand>
{
    public async Task Handle(CloseCourtOrderInspectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        var now = DateTime.UtcNow;
        order.CloseInspection(request.Note, tenant.GetUserId(), now);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        await CourtOrderEnding.SaveClosedAsync(db, executor, order, settings.KeepsCourtReference, tenant.GetUserId(), now, cancellationToken);
    }
}

public sealed class PrintSealedRecordForInspectionHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage,
    IAgencyModules modules,
    CourtOrderRecordTrail trail) : IRequestHandler<PrintSealedRecordForInspectionCommand, RecordReport>
{
    internal const string Title = "Sealed record printed under an inspection order";

    public async Task<RecordReport> Handle(PrintSealedRecordForInspectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        // Only a custodian of records finds an inspection order (D21): to anybody else it is not there. Read to be saved with the print it is given below, so
        // that a correction of whom it names, its close or a lift of the seal while the paper is made refuses the paper.
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        var today = CourtOrderRules.Today(timeZones, agencyId, DateTime.UtcNow);
        var line = order.EnsureInspectionPrints(request.LineId, today);
        // The paper is the whole record (D19), or was read through as a whole: somebody whose own reading would leave a part of it out does not make it.
        PrintCourtOrderReturnPackageHandler.RequireNeeds("Printing a record for an inspection", modules, currentUser, access, agencyId);
        if (!(await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken)).Contains(line.Id))
            throw Unreadable();
        // B12: once the seal is lifted or the record is gone, nothing is printed under the order.
        await CourtOrderInspections.RequireSealedAsync(db, line.RecordId, cancellationToken);
        await CourtOrderInspections.RequireNotDeletedAsync(db, [line], cancellationToken);
        var leftOut = (await CourtOrderInspections.SealedBesideAsync(db, order, withDeleted: true, cancellationToken))[line.RecordId].ToHashSet();
        await PrintCourtOrderReturnPackageHandler.RequireLinkedAsync(
            db, currentUser, access, [(line.RecordType, line.RecordId)], leftOut, Unreadable, cancellationToken);

        // A place is named as recorded, as in a return package: the paper is the whole record, whichever custodian makes it.
        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage) { LeavesOut = leftOut, PlacesAsRecorded = true };
        await p.LoadAsync(cancellationToken);
        // What the report shows of a protected victim is named on the audit row of the request that shows it (1.27), and the order's row may name nothing
        // of the kind: the report is built in a scope of its own, whose rows read as the record's own print (D21, D25).
        var scope = trail.OpenScope();
        RecordReportBody body;
        ReportSection cover;
        if (order.InspectionCopyIsPrivate)
        {
            // Such a copy shows nobody's true name in the place of a pseudonym, so nothing that is read to make it is on the record's row as shown.
            using (AuditScope.Enter(trail.OpenScope()))
            {
                var opened = await new CourtOrderPrivateCopyReview(db, tenant, timeZones, currentUser, modules).OpenAsync(order.Id, scopeVersion: null, cancellationToken);
                var paper = new CourtOrderPrivateCopyPaper(
                    sender, db, tenant, p, order, await CourtOrderPrivateCopy.ReadAsync(db, order, opened.Records, opened.Settings, cancellationToken));
                body = await paper.BuildAsync(line, cancellationToken);
                cover = paper.Cover(body);
            }
        }
        else
        {
            using (AuditScope.Enter(scope))
                body = await new CourtOrderInspectionCopy(sender, db, tenant, currentUser, p).BuildAsync(line, cancellationToken);
            cover = CourtOrderInspectionCopy.Cover(order, body);
        }
        // What this reader's own print withholds would be withheld from the person the order names, and the order lets them see the whole.
        if (PrintCourtOrderReturnPackageHandler.IsShort(body))
            throw Unreadable();
        await trail.RecordOpenAsync(AuditSubject.ById(body.RecordType, body.RecordId),
            PrintCourtOrderReturnPackageHandler.OpenedAs(body.RecordType), scope, cancellationToken);

        // The output log keeps the order alone: no record, and not whom it was printed for (D25). Those are on the order, which a custodian alone finds.
        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        var output = log.AddPrint(
            reservation, RecordOutputs.InspectionCopy, RecordOutputs.Pdf, AuditSubjects.CourtOrder, order.Id, order.Number, [], recipient: null);
        order.AddInspectionPrint(line.Id, output.Id, today);
        await db.SaveChangesAsync(cancellationToken);

        var header = await p.HeaderAsync(reservation, CourtOrderInspectionCopy.PrintedFor(order), body.ContainsJuvenile, cancellationToken,
            CourtOrderInspectionCopy.Marking(order));
        return new RecordReport(header, Title, body.RecordLabel, body.Watermark,
            [cover, .. body.Sections], PrintCourtOrderReturnPackageHandler.NotIncluded([body]));
    }

    private static DomainException Unreadable() => new("court-order.scope.unreadable",
        "This line's record, or one linked to it, is one you cannot open, so you cannot print it whole.");
}

/// <summary>
/// The paper an inspection order's print is (D19, B12): the record as its own report prints it, under a first page that says which order it was printed
/// under, for whom and why. Victims' pseudonyms stand on it as on every print (1.19 D26). For a criminal justice agency alone: the copy for anybody else is
/// <see cref="CourtOrderPrivateCopyPaper"/>.
/// </summary>
internal sealed class CourtOrderInspectionCopy(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, ReportPrinter p)
{
    /// <summary>The incident report's sections but its summary of the case: a case is a record of its own, listed and printed by its own line.</summary>
    private static readonly IReadOnlyList<string> IncidentSections = [.. PrintSections.Incident.Where(s => s != PrintSections.Case)];

    /// <summary>Whom the paper is for: where the court ordered the records released, the petitioner they are released to.</summary>
    public static string PrintedFor(CourtOrder order) => order.InspectionReleasedTo ?? order.InspectorName ?? string.Empty;

    /// <summary>
    /// The handling line of every page, in place of the agency's internal-copy marking (B12): that the record is sealed, the order's number and the person
    /// it was printed for. A copy the court ordered released says so.
    /// </summary>
    public static string Marking(CourtOrder order) => order.InspectionReleasedTo is { } released
        ? $"{SealedMarking.Sealed}. Released to {released} under court order {order.DisplayNumber}. Not for any other use."
        : $"{SealedMarking.Sealed}. Printed for inspection by {order.InspectorName} under court order {order.DisplayNumber}. Not for any other use.";

    /// <summary>The record's whole report: every section its print can have, whatever the agency prints by default.</summary>
    public async Task<RecordReportBody> BuildAsync(CourtOrderScopeLine line, CancellationToken cancellationToken) =>
        line.RecordType switch
        {
            CourtOrders.ArrestRecord => await new ArrestReportBuilder(sender, db, tenant, currentUser, p)
                .BuildAsync(new PrintArrestReportCommand(Id: line.RecordId, Sections: PrintSections.Arrest), cancellationToken),
            CourtOrders.CitationRecord => await new CitationReportBuilder(sender, db, tenant, currentUser, p).BuildAsync(line.RecordId, cancellationToken),
            CourtOrders.IncidentRecord => await new IncidentReportBuilder(sender, db, tenant, currentUser, p)
                .BuildAsync(new PrintIncidentReportCommand(Id: line.RecordId, Sections: IncidentSections), cancellationToken, withEvidence: false),
            CourtOrders.CaseRecord => await new CaseReportBuilder(sender, db, tenant, currentUser, p)
                .BuildAsync(new PrintCaseReportCommand(CaseId: line.RecordId, Sections: PrintSections.CaseReport), cancellationToken),
            _ => throw new DomainException("court-order.record", "The order lists a record that is not printed for an inspection."),
        };

    internal const string CoverTitle = "Inspection of a sealed record";

    /// <summary>What the first page of either copy says the paper is.</summary>
    internal static ReportNote SealedNote(CourtOrder order) => new(order.InspectionReleasedTo is null
        ? "This record is sealed by court order. It was printed for the person named above to inspect under that order, and for no other use."
        : "This record is sealed by court order. The court ordered it released to the person named above after an inspection under that order.");

    /// <summary>The first page: the order, whom the record was printed for and why, and what the paper is.</summary>
    public static ReportSection Cover(CourtOrder order, RecordReportBody body)
    {
        var kind = CourtOrderKinds.FindAny(order.KindCode);
        return new ReportSection(PrintSections.Front, CoverTitle,
        [
            new ReportFields([
                new("Agency's order number", order.DisplayNumber),
                new("Order", kind?.Label ?? order.KindCode),
                new("Authority", kind?.Authority ?? order.Authority),
                new("Court", order.Court),
                new("Cause number", order.CauseNumber),
                new("Printed for", order.InspectorName),
                new("Named in the order as", kind?.FindInspector(order.InspectorKind)?.Label),
                new("Purpose", order.InspectionPurpose),
                new("Last day of the inspection", order.InspectionEndsOn?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)),
                new("Released by the court to", order.InspectionReleasedTo),
                new("Record", body.RecordLabel),
            ]),
            SealedNote(order),
            new ReportNote("The record is printed as its own report prints it. Attached files and further photos are listed or counted here, not printed."),
            .. body.RecordType == AuditSubjects.Incident
                ? [new ReportNote("The custody of evidence, and a case opened on a report, are not part of an incident's print.")]
                : Array.Empty<ReportBlock>(),
        ]);
    }
}

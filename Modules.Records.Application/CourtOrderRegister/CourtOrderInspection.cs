using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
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
/// court ordered the records released, whom they are released to. The print is logged against the order before it is returned.
/// </summary>
/// <remarks>
/// As with a return package, the order's rows in the output log and the audit trail name no record (D21, D25), and the record's own rows read as its own
/// print would write them: nothing leads from one to the other for somebody who may not read the register.
/// </remarks>
[RequiresPermission(Permissions.RestrictedSealed)]
[Audited(AuditKind.Print, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record PrintSealedRecordForInspectionCommand(Guid Id, Guid LineId) : IRequest<RecordReport>;

/// <summary>An inspection order as its page shows it.</summary>
/// <param name="ForCriminalJustice">The inspector is a prosecutor, a court or a state department: a record is printed for them whole.</param>
/// <param name="HasEnded">The order's last day has passed on the agency's calendar: nothing more is printed under it.</param>
/// <param name="Opened">When a custodian of records opened it; null before.</param>
/// <param name="Prints">Every print made under it, oldest first.</param>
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
    IReadOnlyList<CourtOrderInspectionPrintDto> Prints);

/// <summary>One print made under an inspection order.</summary>
/// <param name="LineId">The line of the order whose record was printed.</param>
/// <param name="OutputNumber">Its number in the output log, as on the paper.</param>
public sealed record CourtOrderInspectionPrintDto(Guid? LineId, string OutputNumber, DateTime PrintedAtUtc, Guid PrintedByUserId);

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

    /// <summary>
    /// A sealing order is being lifted: closes each open inspection order of the agency that lists nothing but records the seal comes off (B12). A record
    /// that another sealing order in force still seals stays sealed, and an inspection order that lists it stays open. The caller saves, with the lift.
    /// </summary>
    public static async Task CloseWhereSealLiftedAsync(
        IApplicationDbContext db, CourtOrder lifted, Guid byUserId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var marked = lifted.ScopeLines.Where(l => l.Disposition == CourtOrders.Seal).Select(l => l.RecordId).Distinct().ToList();
        if (marked.Count == 0)
            return;
        var kept = await db.CourtOrders.AsNoTracking()
            .Where(o => o.Id != lifted.Id && o.AgencyId == lifted.AgencyId && o.Effect == CourtOrders.Seal && o.CarriedOutAtUtc != null).WhereNotLifted()
            .SelectMany(o => o.ScopeLines).Where(l => l.Disposition == CourtOrders.Seal && marked.Contains(l.RecordId))
            .Select(l => l.RecordId).ToListAsync(cancellationToken);
        var open = marked.Except(kept).ToHashSet();
        if (open.Count == 0)
            return;
        // A case carries its report's seal, and an inspection order can list the case.
        open.UnionWith(await db.Cases.AsNoTracking().ReadToDecide(db.Access)
            .Where(c => c.AgencyId == lifted.AgencyId && open.Contains(c.IncidentId)).Select(c => c.Id).ToListAsync(cancellationToken));

        var inspections = await db.CourtOrders
            .Where(o => o.AgencyId == lifted.AgencyId && o.Effect == CourtOrders.Inspect && CourtOrders.OpenStatuses.Contains(o.Status)
                        && o.ScopeLines.Any(l => open.Contains(l.RecordId)))
            .ToListAsync(cancellationToken);
        foreach (var inspection in inspections)
            inspection.SealLifted(open, byUserId, nowUtc);
    }

    /// <summary>The order's page: whom it names and what was printed under it. Null for any other order.</summary>
    public static async Task<CourtOrderInspectionDto?> ReadAsync(
        IApplicationDbContext db, CourtOrder order, DateOnly today, Func<DateTime?, Guid?, CourtOrderStepDto?> step, CancellationToken cancellationToken)
    {
        if (!order.IsInspection || order.InspectorKind is not { } kindCode || order.InspectionEndsOn is not { } ends)
            return null;
        var kind = CourtOrderKinds.FindAny(order.KindCode)?.FindInspector(kindCode);
        var prints = await db.RecordOutputs.AsNoTracking()
            .Where(o => o.AgencyId == order.AgencyId && o.OutputType == RecordOutputs.InspectionCopy && o.SubjectId == order.Id)
            .OrderBy(o => o.AtUtc).ThenBy(o => o.Number)
            .Select(o => new { o.InspectionLineId, o.Year, o.Number, o.AtUtc, o.ByUserId })
            .ToListAsync(cancellationToken);
        return new CourtOrderInspectionDto(
            kindCode, kind?.Label ?? kindCode, !order.InspectorIsPrivate, order.InspectorName ?? string.Empty, order.InspectionPurpose ?? string.Empty,
            ends, ends < today, order.InspectionReleasedTo, step(order.CarriedOutAtUtc, order.CarriedOutByUserId),
            prints.Select(p => new CourtOrderInspectionPrintDto(p.InspectionLineId, RecordOutputs.FormatNumber(p.Year, p.Number), p.AtUtc, p.ByUserId)).ToList());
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
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class CloseCourtOrderInspectionHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<CloseCourtOrderInspectionCommand>
{
    public async Task Handle(CloseCourtOrderInspectionCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.CloseInspection(request.Note, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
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
    CourtOrderRecordTrail trail) : IRequestHandler<PrintSealedRecordForInspectionCommand, RecordReport>
{
    /// <summary>The refusal of a print for somebody who is not a criminal justice agency, where the record holds what such a copy must leave out.</summary>
    public const string PrivateCopyCode = "court-order.inspection.private-copy";

    internal const string Title = "Sealed record printed under an inspection order";

    public async Task<RecordReport> Handle(PrintSealedRecordForInspectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        // Only a custodian of records finds an inspection order (D21): to anybody else it is not there.
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access)
            .FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken)
            ?? throw new InvalidOperationException(CourtOrderRules.NotFound);
        var line = order.EnsureInspectionPrints(request.LineId, CourtOrderRules.Today(timeZones, agencyId, DateTime.UtcNow));
        if (!currentUser.HasPermission(Permissions.RecordsPrint))
            throw new UnauthorizedAccessException("Printing a record for an inspection needs permission to print records.");
        if (!(await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken)).Contains(line.Id))
            throw new DomainException("court-order.scope.unreadable", "This line's record is one you cannot open, so you cannot print it.");
        // B12: once the seal is lifted or the record is gone, nothing is printed under the order.
        await CourtOrderInspections.RequireSealedAsync(db, line.RecordId, cancellationToken);

        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await p.LoadAsync(cancellationToken);
        // What the report shows of a protected victim is named on the audit row of the request that shows it (1.27), and the order's row may name nothing
        // of the kind: the report is built in a scope of its own, whose rows read as the record's own print (D21, D25).
        var scope = trail.OpenScope();
        RecordReportBody body;
        using (AuditScope.Enter(scope))
            body = await new CourtOrderInspectionCopy(sender, db, tenant, currentUser, p).BuildAsync(order, line, cancellationToken);
        await trail.RecordOpenAsync(AuditSubject.ById(body.RecordType, body.RecordId),
            PrintCourtOrderReturnPackageHandler.OpenedAs(body.RecordType), scope, cancellationToken);

        // The output log keeps the order and which of its lines: no record, and not whom it was printed for (D25).
        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrint(reservation, RecordOutputs.InspectionCopy, RecordOutputs.Pdf, AuditSubjects.CourtOrder, order.Id, order.Number, [], recipient: null)
            .OfInspectionLine(line.Id);
        await db.SaveChangesAsync(cancellationToken);

        var header = await p.HeaderAsync(reservation, CourtOrderInspectionCopy.PrintedFor(order), body.ContainsJuvenile, cancellationToken,
            CourtOrderInspectionCopy.Marking(order));
        return new RecordReport(header, Title, body.RecordLabel, body.Watermark,
            [CourtOrderInspectionCopy.Cover(order, body), .. body.Sections], body.NotIncluded);
    }
}

/// <summary>
/// The paper an inspection order's print is (D19, B12): the record as its own report prints it, under a first page that says which order it was printed
/// under, for whom and why. Victims' pseudonyms stand on it as on every print (1.19 D26).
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
    public async Task<RecordReportBody> BuildAsync(CourtOrder order, CourtOrderScopeLine line, CancellationToken cancellationToken)
    {
        if (order.InspectorIsPrivate)
            throw new DomainException(PrintSealedRecordForInspectionHandler.PrivateCopyCode,
                "This order names somebody who is not a criminal justice agency. A copy for them leaves out what identifies any other juvenile and what the "
                + "law keeps confidential, and the system does not make that copy yet.");
        return line.RecordType switch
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
    }

    /// <summary>The first page: the order, whom the record was printed for and why, and what the paper is.</summary>
    public static ReportSection Cover(CourtOrder order, RecordReportBody body)
    {
        var kind = CourtOrderKinds.FindAny(order.KindCode);
        return new ReportSection(PrintSections.Front, "Inspection of a sealed record",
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
            new ReportNote(order.InspectionReleasedTo is null
                ? "This record is sealed by court order. It was printed for the person named above to inspect under that order, and for no other use."
                : "This record is sealed by court order. The court ordered it released to the person named above after an inspection under that order."),
            new ReportNote("Attached files and further photos are listed or counted here, not printed."),
        ]);
    }
}

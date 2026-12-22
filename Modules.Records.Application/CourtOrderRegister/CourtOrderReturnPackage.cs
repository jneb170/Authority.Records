using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Prints an order's return package (roadmap 1.20 PR 4, D14): every record the order removes, whole, in one document for the
/// court, with a cover that lists them and says what is not in it. Only for an order that could be carried out now: confirmed,
/// not on hold and final (D5 to D7). It prints; it changes no record.
/// </summary>
/// <remarks>
/// <para>
/// The caller must be able to open every record in the scope and read every part of it, so that the package is complete or is
/// not printed: a page left out for want of a permission would reach the court as the agency's whole file. A package is one
/// output, logged against the order; it names no record in the output log or the audit trail (D21, D25), and the court it is
/// for is on the paper alone.
/// </para>
/// <para>
/// One rule names a record all the same: opening a restricted one is always audited (1.3, D22). That row says the record was
/// printed, by whom and when, and nothing of an order.
/// </para>
/// </remarks>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Print, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record PrintCourtOrderReturnPackageCommand(Guid Id) : IRequest<RecordReport>;

public sealed class PrintCourtOrderReturnPackageValidator : AbstractValidator<PrintCourtOrderReturnPackageCommand>
{
    public PrintCourtOrderReturnPackageValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class PrintCourtOrderReturnPackageHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage,
    IAgencyModules modules,
    IRestrictedRecordAccessLog restrictedAccess) : IRequestHandler<PrintCourtOrderReturnPackageCommand, RecordReport>
{
    /// <summary>The most records in one package: each is a whole report with its photo, all in memory at once.</summary>
    public const int MaxRecords = 50;

    /// <summary>What a restricted record's access row gives as the request: that the record was printed, and not why.</summary>
    internal const string PrintedRecord = "PrintRecord";

    /// <summary>The handling line of every page, in place of the agency's internal-copy marking: the copy is the court's.</summary>
    internal const string Marking = "Records returned to the court under its order. Not for any other use.";

    /// <summary>What no package holds, said on the cover of every one, so that it is not taken for all the agency kept.</summary>
    internal const string NeverPrinted =
        "This package holds each record as its report prints it. It does not hold the history of changes and reviews, "
        + "narratives and files deleted before the order, or what was reported to the state.";

    /// <summary>The incident report's sections but its summary of the case, which follows the report in full.</summary>
    private static readonly IReadOnlyList<string> IncidentSections = [.. PrintSections.Incident.Where(s => s != PrintSections.Case)];

    /// <summary>
    /// The reads a complete package needs, whatever is on the order: each is a part some report leaves out for a printer who
    /// lacks it, or a kind of record. One whose module the agency does not use is nobody's, and is not asked for.
    /// </summary>
    internal static readonly IReadOnlyList<string> Needs =
    [
        Permissions.RecordsPrint, Permissions.RecordsRead, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead,
        Permissions.CaseRead, Permissions.NameRead, Permissions.LocationRead, Permissions.PropertyRead, Permissions.VehicleRead,
        Permissions.ChargeRead,
    ];

    public async Task<RecordReport> Handle(PrintCourtOrderReturnPackageCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var userId = tenant.GetUserId();
        var access = db.Access;
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access)
            .FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken)
            ?? throw new InvalidOperationException(CourtOrderRules.NotFound);
        order.EnsureReadyToCarryOut(CourtOrderRules.Today(timeZones, agencyId, DateTime.UtcNow));
        var lines = order.ScopeLines.Where(l => l.Disposition == CourtOrders.Remove).ToList();
        if (lines.Count == 0)
            throw new DomainException("court-order.disposition", "This order removes no record, so there is nothing to return to the court.");

        // A module limited to some units is in use, so someone else can print the whole.
        if (Needs.Any(need => !currentUser.HasPermission(need)
                && (ModuleCatalog.ForPermission(need) is not { } module || modules.IsEnabled(agencyId, module.Key))))
            throw new UnauthorizedAccessException(
                "Printing the return package needs permission to print records and to read every kind of record and every part of a report.");
        var readable = await CourtOrderRules.ReadableLinesAsync(db, access, order, cancellationToken);
        if (readable.Count != order.ScopeLines.Count)
            throw Unreadable();

        var records = await RecordsAsync(access, lines, cancellationToken);
        if (records.Count > MaxRecords)
            throw new DomainException("court-order.scope", Text(
                $"One package holds up to {MaxRecords} records, and this order removes {records.Count}. Print each record's own report instead."));

        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await p.LoadAsync(cancellationToken);
        var bodies = new List<RecordReportBody>();
        foreach (var (recordType, recordId) in records)
            bodies.Add(await BodyAsync(p, recordType, recordId, cancellationToken));

        await RecordRestrictedOpensAsync(agencyId, userId, bodies, cancellationToken);

        // The output log keeps the order alone: no court, no record and no list of what kinds of record were in it (D25).
        var reservation = await p.LogAsync(RecordOutputs.CourtOrderReturnPackage, AuditSubjects.CourtOrder, order.Id, order.Number,
            [], recipient: null, cancellationToken);
        var header = await p.HeaderAsync(reservation, order.Court, bodies.Any(b => b.ContainsJuvenile), cancellationToken, Marking);
        return new RecordReport(header, "Return package", $"Court order {order.DisplayNumber}", null,
            [Cover(order, bodies), .. bodies.SelectMany(Sections)], NotIncluded(bodies));
    }

    /// <summary>
    /// The records to print, once each, in the order the scope holds them: each line's, and the case of an incident that is
    /// removed, which goes with it (D14). A deleted record has no page to print from, so it is restored first.
    /// </summary>
    private async Task<IReadOnlyList<(string Type, Guid Id)>> RecordsAsync(
        RecordAccess access, IReadOnlyList<CourtOrderScopeLine> lines, CancellationToken cancellationToken)
    {
        var records = new List<(string Type, Guid Id)>();
        foreach (var line in lines)
        {
            Add(line.RecordType, line.RecordId);
            if (line.RecordType != CourtOrders.IncidentRecord)
                continue;
            var cases = await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => c.IncidentId == line.RecordId)
                .Select(c => c.Id).ToListAsync(cancellationToken);
            var open = await CourtOrderRules.ReadableIdsAsync(db, access, CourtOrders.CaseRecord, cases, cancellationToken);
            if (open.Count != cases.Count)
                throw Unreadable();
            foreach (var id in cases)
                Add(CourtOrders.CaseRecord, id);
        }

        var deleted = await DeletedAsync(access, records, cancellationToken);
        if (deleted > 0)
            throw new DomainException("court-order.deleted", deleted == 1
                ? "A record this order removes is deleted, so it cannot be printed. Restore it, print the package, then carry out the order."
                : Text($"{deleted} records this order removes are deleted, so they cannot be printed. Restore them, print the package, then carry out the order."));
        return records;

        void Add(string type, Guid id)
        {
            if (!records.Contains((type, id)))
                records.Add((type, id));
        }
    }

    /// <summary>How many of <paramref name="records"/> are deleted; a case is deleted with its incident.</summary>
    private async Task<int> DeletedAsync(RecordAccess access, IReadOnlyList<(string Type, Guid Id)> records, CancellationToken cancellationToken)
    {
        var ids = records.ToLookup(r => r.Type, r => r.Id);
        List<Guid> arrests = [.. ids[CourtOrders.ArrestRecord]], citations = [.. ids[CourtOrders.CitationRecord]],
            incidents = [.. ids[CourtOrders.IncidentRecord]], cases = [.. ids[CourtOrders.CaseRecord]], names = [.. ids[CourtOrders.NameRecord]];
        var count = 0;
        if (arrests.Count > 0)
            count += await db.Arrests.ReadToDecide(access).CountAsync(x => x.IsDeleted && arrests.Contains(x.Id), cancellationToken);
        if (citations.Count > 0)
            count += await db.Citations.ReadToDecide(access).CountAsync(x => x.IsDeleted && citations.Contains(x.Id), cancellationToken);
        if (incidents.Count > 0)
            count += await db.Incidents.ReadToDecide(access).CountAsync(x => x.IsDeleted && incidents.Contains(x.Id), cancellationToken);
        if (cases.Count > 0)
            // One whose incident is in the package is counted with it.
            count += await db.Incidents.ReadToDecide(access).CountAsync(x => x.IsDeleted && !incidents.Contains(x.Id)
                && db.Cases.ReadToDecide(access).Any(c => c.IncidentId == x.Id && cases.Contains(c.Id)), cancellationToken);
        if (names.Count > 0)
            count += await db.Names.ReadToDecide(access).CountAsync(x => x.IsDeleted && names.Contains(x.Id), cancellationToken);
        return count;
    }

    /// <summary>
    /// One record's whole report: every section its print can have, whatever the agency prints by default. Refused when the
    /// report still left something out for this caller.
    /// </summary>
    private async Task<RecordReportBody> BodyAsync(
        ReportPrinter p, string recordType, Guid recordId, CancellationToken cancellationToken)
    {
        var body = recordType switch
        {
            CourtOrders.ArrestRecord => await new ArrestReportBuilder(sender, db, tenant, currentUser, p)
                .BuildAsync(new PrintArrestReportCommand(Id: recordId, Sections: PrintSections.Arrest), cancellationToken),
            CourtOrders.CitationRecord => await new CitationReportBuilder(sender, db, tenant, currentUser, p).BuildAsync(recordId, cancellationToken),
            CourtOrders.IncidentRecord => await new IncidentReportBuilder(sender, db, tenant, currentUser, p)
                .BuildAsync(new PrintIncidentReportCommand(Id: recordId, Sections: IncidentSections), cancellationToken),
            CourtOrders.CaseRecord => await new CaseReportBuilder(sender, db, tenant, currentUser, p)
                .BuildAsync(new PrintCaseReportCommand(CaseId: recordId, Sections: PrintSections.CaseReport), cancellationToken),
            CourtOrders.NameRecord => await new NameReportBuilder(sender, db, tenant, currentUser, p)
                .BuildAsync(new PrintNameReportCommand(Id: recordId), cancellationToken),
            _ => throw new DomainException("court-order.record", "The order holds a record the return package cannot print."),
        };
        if (body.FilesWithheld || body.NotIncluded.Any(left => !left.EndsWith(NoPermission, StringComparison.Ordinal)))
            throw Unreadable();
        return body;
    }

    /// <summary>What a report says of a part left out for want of a permission. Every one the caller could hold, they hold.</summary>
    private const string NoPermission = "(no permission)";

    /// <summary>A part of a report whose module the agency switched off: nobody can read it, and the court is told so.</summary>
    private static IReadOnlyList<string> NotIncluded(IEnumerable<RecordReportBody> bodies) =>
        bodies.SelectMany(b => b.NotIncluded.Select(left =>
            $"{b.RecordLabel}: {left.Replace(NoPermission, "(switched off at the agency)", StringComparison.Ordinal)}")).ToList();

    private static DomainException Unreadable() => new("court-order.scope.unreadable",
        "This order's scope holds a record you cannot open in full, so you cannot print its return package.");

    /// <summary>
    /// The restricted records in the package, each in an access row of its own (1.3, D22: such an open is always recorded, and
    /// fails when it cannot be). Neither the request nor its correlation id is on it, so the trail does not say that an order
    /// reached the record (D25).
    /// </summary>
    private async Task RecordRestrictedOpensAsync(
        Guid agencyId, Guid userId, IReadOnlyList<RecordReportBody> bodies, CancellationToken cancellationToken)
    {
        var scope = AuditScope.Current;
        foreach (var body in bodies)
            await restrictedAccess.RecordOpenedAsync(
                new RestrictedAccessAttempt(PrintedRecord, AuditKind.Print, tenant.GetJurisdictionId(), agencyId, userId,
                    scope?.Source ?? AuditSources.System, scope?.ClientAddress, scope?.SessionId, Guid.NewGuid()),
                [new AuditSubject(body.RecordType, body.RecordId, body.RecordNumber)], cancellationToken);
    }

    /// <summary>The first page: the order as the court wrote it, the records that follow, and what is not in the package.</summary>
    private static ReportSection Cover(CourtOrder order, IReadOnlyList<RecordReportBody> bodies) =>
        new(PrintSections.Front, "Records returned to the court",
        [
            new ReportFields([
                new("Agency's order number", order.DisplayNumber),
                new("Order", CourtOrderViews.KindLabel(order.KindCode)),
                new("Authority", order.Authority),
                new("Court", order.Court),
                new("Cause number", order.CauseNumber),
                new("County", order.County),
                new("Person named in the order", order.SubjectName),
                new("Date of birth", Day(order.SubjectDateOfBirth)),
                new("Signed", Day(order.SignedOn)),
                new("Final", Day(order.FinalOn)),
                new("Received by the agency", Day(order.ReceivedOn)),
            ]),
            new ReportTable(["", "Record", "Report", "Standing", "Files and photos handed over apart"],
                bodies.Select((b, i) => (IReadOnlyList<string?>)[
                    Text($"{i + 1}"), b.RecordLabel, b.Title, Standing(b.Watermark), Apart(b)]).ToList(),
                Widths: [0.4f, 2f, 1.4f, 1.6f, 2f]),
            new ReportNote("Attached files and further photos are listed or counted here, not printed: they are handed over as files."),
            new ReportNote(NeverPrinted),
        ]);

    /// <summary>The record's sections, each under the record's own label, since one document holds several.</summary>
    private static IEnumerable<ReportSection> Sections(RecordReportBody body) =>
        body.Sections.Select((s, i) => s with
        {
            Title = $"{body.RecordLabel}: {s.Title}",
            Blocks = i == 0 && Standing(body.Watermark) is { } standing ? [new ReportNote($"{standing}."), .. s.Blocks] : s.Blocks,
        });

    /// <summary>The mark the record's own print carries across its pages, in words: one mark cannot stand for several records.</summary>
    private static string? Standing(string? watermark) => watermark switch
    {
        null => null,
        "DRAFT" => "Draft, never completed",
        "VOID" => "Voided: opened in error",
        "NOT APPROVED" => "Not approved by a supervisor",
        _ => watermark,
    };

    private static string Apart(RecordReportBody body)
    {
        var parts = new List<string>();
        if (body.AttachedFiles > 0)
            parts.Add(Text($"{body.AttachedFiles} {(body.AttachedFiles == 1 ? "file" : "files")}"));
        if (body.PhotosNotPrinted > 0)
            parts.Add(Text($"{body.PhotosNotPrinted} {(body.PhotosNotPrinted == 1 ? "photo" : "photos")}"));
        return parts.Count == 0 ? "None" : string.Join(", ", parts);
    }

    private static string? Day(DateOnly? day) => day?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

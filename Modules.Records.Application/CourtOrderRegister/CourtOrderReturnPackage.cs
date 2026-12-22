using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Citations.Queries.GetCitationById;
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
/// <param name="Part">
/// Which document of the package, from 1: an order that removes more than <see cref="PrintCourtOrderReturnPackageHandler.MaxRecords"/>
/// records is printed in that many to a part, each logged as an output of its own.
/// </param>
/// <remarks>
/// <para>
/// The caller must be able to open every record in the scope and read every part of it, so that the package is complete or is
/// not printed: a page left out for want of a permission would reach the court as the agency's whole file. A package is one
/// output, logged against the order; the order's rows in the output log and the audit trail name no record (D21, D25), and the
/// court it is for is on the paper alone.
/// </para>
/// <para>
/// Two rules put a record in the trail all the same: opening a restricted one is always audited (1.3, D22), and so is a
/// protected victim's file shown to someone who may see it (1.27). Each record's rows stand apart from the order's and read as
/// that record's own print would write them, so they say who opened it and when, and nothing of an order.
/// </para>
/// </remarks>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Print, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record PrintCourtOrderReturnPackageCommand(Guid Id, int Part = 1) : IRequest<RecordReport>;

public sealed class PrintCourtOrderReturnPackageValidator : AbstractValidator<PrintCourtOrderReturnPackageCommand>
{
    public PrintCourtOrderReturnPackageValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Part).GreaterThan(0);
    }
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
    IRestrictedRecordAccessLog restrictedAccess,
    IAuditWriter auditWriter,
    ILogger<PrintCourtOrderReturnPackageHandler> logger) : IRequestHandler<PrintCourtOrderReturnPackageCommand, RecordReport>
{
    /// <summary>The most records in one part of a package: each is a whole report with its photo, all in memory at once.</summary>
    public const int MaxRecords = 50;

    /// <summary>
    /// What a record's own audit rows give as the request: the print the record has anyway, or for a citation, which has none in
    /// most states, the read that opened it. A name used by nothing but this package would say that an order reached the record.
    /// </summary>
    internal static (string RequestName, AuditKind Kind) OpenedAs(string recordType) => recordType switch
    {
        CourtOrders.ArrestRecord => (nameof(PrintArrestReportCommand), AuditKind.Print),
        CourtOrders.CitationRecord => (nameof(GetCitationByIdQuery), AuditKind.View),
        CourtOrders.IncidentRecord => (nameof(PrintIncidentReportCommand), AuditKind.Print),
        CourtOrders.CaseRecord => (nameof(PrintCaseReportCommand), AuditKind.Print),
        CourtOrders.NameRecord => (nameof(PrintNameReportCommand), AuditKind.Print),
        _ => throw new ArgumentOutOfRangeException(nameof(recordType), recordType, "The return package prints no such record."),
    };

    /// <summary>The handling line of every page, in place of the agency's internal-copy marking: the copy is the court's.</summary>
    internal const string Marking = "Records returned to the court under its order. Not for any other use.";

    /// <summary>What no package holds, said on the cover of every one, so that it is not taken for all the agency kept.</summary>
    internal const string NeverPrinted =
        "This package holds each record as its report prints it, with what else the record itself holds after the report. It does not "
        + "hold the history of changes and reviews, the other records a name is on, the people recorded for an "
        + "organization, the custody of evidence, recordings kept in other systems, a filing's packets as they were sent to the prosecutor, "
        + "arrests and citations on an incident, narratives and files that were deleted before the order, or what was entered "
        + "for, and reported to, the state's crime reporting beyond what the reports print.";

    /// <summary>
    /// Said of every name record alike, whether it has files or not: the system leaves a protected victim's files out of what it
    /// lists (1.8, D12), so a count here could be short, and saying which count is short would say who is protected.
    /// </summary>
    internal const string NameFiles = "The report of a name record does not list or count the files and photos kept on that record.";

    /// <summary>
    /// The incident report's sections but its summary of the case, which follows the report in full: or is named on the paper as
    /// left out by the report itself, where the agency has cases switched off (<see cref="BodyAsync"/>).
    /// </summary>
    private static readonly IReadOnlyList<string> IncidentSections = [.. PrintSections.Incident.Where(s => s != PrintSections.Case)];

    /// <summary>
    /// What a complete package needs, whatever is on the order: each is a part some report leaves out for a printer who lacks
    /// it, or a kind of record. Each for the whole agency, as every print of many records asks (1.3): one held for a unit or for
    /// the holder's own records leaves a linked record out of a report without saying so. One whose module the agency does not
    /// use is nobody's, and is not asked for.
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
        // As the order's page lists them, so that the parts of a long package never change between two prints.
        var lines = order.ScopeLines.Where(l => l.Disposition == CourtOrders.Remove).OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();
        if (lines.Count == 0)
            throw new DomainException("court-order.disposition", "This order removes no record, so there is nothing to return to the court.");

        // A module limited to some units is in use, so someone else can print the whole.
        if (Needs.Any(need => (!currentUser.HasPermission(need) || access.ScopeFor(need) is not PermissionScope.Agency)
                && (ModuleCatalog.ForPermission(need) is not { } module || modules.IsEnabled(agencyId, module.Key))))
            throw new UnauthorizedAccessException(
                "Printing the return package needs permission, for the whole agency, to print records and to read every kind of record and every part of a report.");
        var readable = await CourtOrderRules.ReadableLinesAsync(db, access, order, cancellationToken);
        if (readable.Count != order.ScopeLines.Count)
            throw Unreadable();

        var records = await RecordsAsync(access, lines, cancellationToken);
        await RequireLinkedAsync(access, records, cancellationToken);
        var part = PackagePart.Of(records.Count, request.Part);

        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await p.LoadAsync(cancellationToken);
        var bodies = new List<RecordReportBody>();
        var opened = new List<(RecordReportBody Body, AuditScope Scope)>();
        foreach (var (recordType, recordId) in records.Skip(part.Before).Take(MaxRecords))
        {
            // What a report shows of a protected victim is named on the audit row of the request that shows it (1.27), and the
            // order's row may name nothing of the kind: each report is built in a scope of its own, whose rows follow below.
            var scope = OpenScope(agencyId, userId);
            using (AuditScope.Enter(scope))
                bodies.Add(await BodyAsync(p, recordType, recordId, cancellationToken));
            opened.Add((bodies[^1], scope));
        }

        // Only once every report is built: a package that is refused has shown nothing.
        foreach (var (body, scope) in opened)
            await RecordOpenAsync(body, scope, cancellationToken);

        // The output log keeps the order alone: no court, no record and no list of what kinds of record were in it (D25).
        var reservation = await p.LogAsync(RecordOutputs.CourtOrderReturnPackage, AuditSubjects.CourtOrder, order.Id, order.Number,
            [], recipient: null, cancellationToken);
        var header = await p.HeaderAsync(reservation, order.Court, bodies.Any(b => b.ContainsJuvenile), cancellationToken, Marking);
        return new RecordReport(header, "Return package", $"Court order {order.DisplayNumber}", null,
            [Cover(order, bodies, part), .. bodies.SelectMany(Sections)], NotIncluded(bodies));
    }

    /// <summary>One part of a package: which it is, of how many, and how many records come before its first.</summary>
    internal sealed record PackagePart(int Number, int Parts, int Records)
    {
        public int Before => (Number - 1) * MaxRecords;

        /// <summary>Said on the cover of a package in parts, so that one part is not taken for the whole.</summary>
        public string? Note => Parts == 1 ? null
            : Text($"Part {Number} of {Parts}: records {Before + 1} to {Math.Min(Before + MaxRecords, Records)} of the {Records} this order removes.");

        public static PackagePart Of(int records, int part)
        {
            var parts = (records + MaxRecords - 1) / MaxRecords;
            return part <= parts ? new PackagePart(part, parts, records)
                : throw new DomainException("court-order.part", parts == 1
                    ? "This return package is one document: it has no other part."
                    : Text($"This return package has {parts} parts."));
        }
    }

    /// <summary>
    /// The records to print, once each, in the order they were put in the scope: each line's, and the case of an incident that
    /// is removed, which goes with it (D14). A deleted record has no page to print from, so it is restored first.
    /// </summary>
    private async Task<IReadOnlyList<(string Type, Guid Id)>> RecordsAsync(
        RecordAccess access, IReadOnlyList<CourtOrderScopeLine> lines, CancellationToken cancellationToken)
    {
        var records = new List<(string Type, Guid Id)>();
        foreach (var line in lines)
        {
            Add(line.RecordType, line.RecordId);
            // With cases switched off at the agency nobody can read one, and the incident's report says it is left out.
            if (line.RecordType != CourtOrders.IncidentRecord || !currentUser.HasPermission(Permissions.CaseRead))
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

    /// <summary>
    /// Refuses when a record linked to one of <paramref name="records"/> is one the caller may not see (1.3): its report lists
    /// the arrests, citations or incidents on it and leaves such a one out without a word, so the package would be short and
    /// nobody told. The register already tells its workers that a record they cannot see is there (D8), and no more is said here.
    /// </summary>
    private async Task RequireLinkedAsync(RecordAccess access, IReadOnlyList<(string Type, Guid Id)> records, CancellationToken cancellationToken)
    {
        var ids = records.ToLookup(r => r.Type, r => r.Id);
        List<Guid> arrests = [.. ids[CourtOrders.ArrestRecord]], citations = [.. ids[CourtOrders.CitationRecord]],
            incidents = [.. ids[CourtOrders.IncidentRecord]];
        var onArrests = await db.IncidentArrestLinks.AsNoTracking()
            .Where(l => arrests.Contains(l.ArrestId) || incidents.Contains(l.IncidentId))
            .Select(l => new { l.ArrestId, l.IncidentId }).ToListAsync(cancellationToken);
        var onCitations = await db.IncidentCitationLinks.AsNoTracking()
            .Where(l => citations.Contains(l.CitationId) || incidents.Contains(l.IncidentId))
            .Select(l => new { l.CitationId, l.IncidentId }).ToListAsync(cancellationToken);

        await RequireAsync(CourtOrders.ArrestRecord, Permissions.ArrestRead,
            onArrests.Where(l => incidents.Contains(l.IncidentId)).Select(l => l.ArrestId));
        await RequireAsync(CourtOrders.CitationRecord, Permissions.CitationRead,
            onCitations.Where(l => incidents.Contains(l.IncidentId)).Select(l => l.CitationId));
        await RequireAsync(CourtOrders.IncidentRecord, Permissions.IncidentRead,
            onArrests.Where(l => arrests.Contains(l.ArrestId)).Select(l => l.IncidentId)
                .Concat(onCitations.Where(l => citations.Contains(l.CitationId)).Select(l => l.IncidentId)));

        async Task RequireAsync(string recordType, string read, IEnumerable<Guid> linked)
        {
            var asked = linked.Distinct().ToList();
            // A read nobody holds, its module being switched off, is said on the paper instead (NotIncluded).
            if (asked.Count > 0 && currentUser.HasPermission(read)
                && (await CourtOrderRules.ReadableIdsAsync(db, access, recordType, asked, cancellationToken)).Count != asked.Count)
                throw Unreadable();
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
    /// One record's whole report: every section its print can have, whatever the agency prints by default, then what the record
    /// holds that no print of it shows (<see cref="RecordRemainderBuilder"/>). Refused when something was still left out for this
    /// caller.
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
                .BuildAsync(new PrintIncidentReportCommand(Id: recordId,
                    Sections: currentUser.HasPermission(Permissions.CaseRead) ? IncidentSections : PrintSections.Incident), cancellationToken),
            CourtOrders.CaseRecord => await new CaseReportBuilder(sender, db, tenant, currentUser, p)
                .BuildAsync(new PrintCaseReportCommand(CaseId: recordId, Sections: PrintSections.CaseReport), cancellationToken),
            CourtOrders.NameRecord => await new NameReportBuilder(sender, db, tenant, currentUser, p)
                .BuildAsync(new PrintNameReportCommand(Id: recordId), cancellationToken),
            _ => throw new DomainException("court-order.record", "The order holds a record the return package cannot print."),
        };
        body = await new RecordRemainderBuilder(sender, db, tenant, currentUser, p).CompleteAsync(body, cancellationToken);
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
    /// The audit scope one record's report is built in: the caller and where they are, as the request's own, under a correlation
    /// id of its own, so that nothing leads from the record's rows to the order's (D25).
    /// </summary>
    private AuditScope OpenScope(Guid agencyId, Guid userId)
    {
        var request = AuditScope.Current;
        return new AuditScope(Guid.NewGuid(), request?.Source ?? AuditSources.System, request?.ClientAddress, request?.SessionId,
            (tenant.GetJurisdictionId(), agencyId, userId));
    }

    /// <summary>
    /// What the trail must hold of one record in the package, apart from the order's row and with nothing of the order on it: that
    /// a restricted record was opened (1.3, D22), and each victim pseudonym whose protected files the report listed (1.27). A
    /// record that is neither gets no row. As for any such open, a row that cannot be written refuses the print.
    /// </summary>
    private async Task RecordOpenAsync(RecordReportBody body, AuditScope scope, CancellationToken cancellationToken)
    {
        var (requestName, kind) = OpenedAs(body.RecordType);
        var record = AuditSubject.ById(body.RecordType, body.RecordId);
        var (jurisdictionId, agencyId, userId) = scope.Actor;
        await restrictedAccess.RecordOpenedAsync(
            new RestrictedAccessAttempt(requestName, kind, jurisdictionId, agencyId, userId,
                scope.Source, scope.ClientAddress, scope.SessionId, scope.CorrelationId),
            [record], cancellationToken);

        var shown = scope.ProtectedShown;
        if (shown.Count == 0)
            return;
        IReadOnlyList<AuditSubject> subjects = [record, .. shown];
        var entry = new AuditAccessEntry
        {
            Category = AuditCategories.Of(kind),
            ActionType = kind.ToString(),
            EventType = requestName,
            RequestName = requestName,
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = DateTime.UtcNow,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            UserId = userId,
            Source = scope.Source,
            ClientAddress = scope.ClientAddress,
            SessionId = scope.SessionId,
            CorrelationId = scope.CorrelationId,
            Subjects = subjects,
            Message = AuditMessages.For(kind, requestName, subjects, null, AuditOutcomes.Succeeded),
        };
        try
        {
            // Not the request's token: a user who navigates away must not leave what was shown unrecorded.
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            await auditWriter.WriteAsync(entry, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception,
                "Audit logging of a protected detail shown in a print failed; correlation {CorrelationId}. CJIS AU-5 requires audit staff to be alerted.",
                scope.CorrelationId);
            throw new AuditUnavailableException(exception);
        }
    }

    /// <summary>The first page: the order as the court wrote it, the records that follow, and what is not in the package.</summary>
    private static ReportSection Cover(CourtOrder order, IReadOnlyList<RecordReportBody> bodies, PackagePart part) =>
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
            .. part.Note is { } note ? [new ReportNote(note)] : Array.Empty<ReportBlock>(),
            new ReportTable(["", "Record", "Report", "Standing", "Files and photos handed over apart"],
                bodies.Select((b, i) => (IReadOnlyList<string?>)[
                    Text($"{part.Before + i + 1}"), b.RecordLabel, b.Title, Standing(b.Watermark), Apart(b)]).ToList(),
                Widths: [0.4f, 2f, 1.4f, 1.6f, 2f]),
            new ReportNote("Attached files and further photos are listed or counted here, not printed: they are handed over as files."
                + (bodies.Any(b => b.RecordType == CourtOrders.NameRecord) ? " " + NameFiles : "")),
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
        CitationReportBuilder.NeedsCorrection => "Issued without something the law requires of a citation",
        _ => watermark,
    };

    private static string Apart(RecordReportBody body)
    {
        if (body.RecordType == CourtOrders.NameRecord)
            return "Not listed on this report";
        var parts = new List<string>();
        if (body.AttachedFiles > 0)
            // A case report lists its incident's files too, which the incident's row counts: said, so that nobody adds them up twice.
            parts.Add(Text($"{body.AttachedFiles} {(body.AttachedFiles == 1 ? "file" : "files")}")
                + (body.IncidentFiles == 0 ? "" : Text($" ({body.IncidentFiles} of them the incident's)")));
        if (body.PhotosNotPrinted > 0)
            parts.Add(Text($"{body.PhotosNotPrinted} {(body.PhotosNotPrinted == 1 ? "photo" : "photos")}"));
        return parts.Count == 0 ? "None" : string.Join(", ", parts);
    }

    private static string? Day(DateOnly? day) => day?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

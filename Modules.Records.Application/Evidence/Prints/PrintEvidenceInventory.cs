using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Evidence.Prints;

/// <summary>
/// Prints what a completed audit or inventory found (roadmap 1.11, D19): its discrepancies by kind, each with where the system had the item then and
/// where it is now, the items that moved while it was open, and the tags found in their place. One that is still open, or was called off, has no
/// result to print.
/// </summary>
/// <param name="Recipient">Who the copy is for, printed on the first page and logged.</param>
/// <remarks>
/// Needs <c>evidence.read</c> and whatever the count itself needs to be read (<see cref="EvidenceInventoryRules.Readable"/>) besides
/// <c>records.print</c>. An item the caller may not see is on the paper by its tag alone, as on the count's page (D24); one they are told of by
/// its tag alone (<see cref="EvidenceInventoryItemDto.TagOnly"/>) by the tag, "Legal hold" and where it is kept now.
/// </remarks>
[RequiresPermission(Permissions.RecordsPrint)]
[ScopeCheckedInHandler("Shows more than its tag only of an item the user's records.print scope covers, as evidence.read's scope covers it.")]
[Audited(AuditKind.Print, Subject = AuditSubjects.EvidenceInventory, SubjectKey = nameof(InventoryId))]
public sealed record PrintEvidenceInventoryCommand(Guid InventoryId, string? Recipient = null) : IRequest<RecordReport>;

public sealed class PrintEvidenceInventoryValidator : AbstractValidator<PrintEvidenceInventoryCommand>
{
    public PrintEvidenceInventoryValidator()
    {
        RuleFor(c => c.InventoryId).NotEmpty();
        RuleFor(c => c.Recipient).MaximumLength(RecordOutputs.RecipientMaxLength);
    }
}

public sealed class PrintEvidenceInventoryHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<PrintEvidenceInventoryCommand, RecordReport>
{
    public const string NotCompletedCode = "evidence-inventory.not-completed";

    /// <summary>How many lines are read at once: a room's whole count may be missing.</summary>
    private const int BatchSize = 1_000;

    public async Task<RecordReport> Handle(PrintEvidenceInventoryCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        EvidencePrintRules.RequireAny(currentUser, modules, agencyId, "a discrepancy report", Permissions.EvidenceRead);
        var count = await EvidenceInventoryRules.Readable(db, currentUser, agencyId, tenant.GetUserId()).AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.InventoryId, cancellationToken)
            ?? throw new InvalidOperationException(EvidenceInventoryRules.NotFoundMessage);
        if (count.Status != EvidenceInventoryStatus.Completed)
            throw new DomainException(NotCompletedCode, count.Status == EvidenceInventoryStatus.Open
                ? "The count is still open. Its discrepancy report is printed once it is completed."
                : "The count was cancelled, so it found nothing to report.");

        var last = await EvidenceInventoryRules.LastLinesAsync(db, count.Id, cancellationToken);
        var lines = new List<EvidenceInventoryLineDto>();
        foreach (var batch in last.Select(l => l.Sequence).Chunk(BatchSize))
            lines.AddRange(await EvidenceInventoryRules.LinesAsync(db, agencyId, count.Id, [.. batch], cancellationToken, forPaper: true));
        // Of an item found in its place the paper says what it says of one the caller may not see: its tag and where it was scanned.
        var shown = lines.Where(l => l.Item is not null && l.Result != EvidenceInventoryResult.Found).Select(l => l.Item!.Id).ToList();
        foreach (var batch in shown.Chunk(BatchSize))
            await EvidencePrintRules.EnsurePrintScopeAsync(db, agencyId, batch, new HashSet<Guid>(), cancellationToken);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);
        var sections = new EvidenceDiscrepancyDocument(count, EvidenceInventoryRules.Totals(last), lines, printer,
            await EvidencePrintRules.WordsAsync(db, agencyId, cancellationToken)).Sections();

        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrint(reservation, RecordOutputs.EvidenceDiscrepancies, RecordOutputs.Pdf, AuditSubjects.EvidenceInventory, count.Id, count.RecordNumber, [], request.Recipient);
        await db.SaveChangesAsync(cancellationToken);

        return new RecordReport(
            await printer.HeaderAsync(reservation, request.Recipient, containsJuvenile: false, cancellationToken),
            "Evidence discrepancy report", $"Evidence {(count.Kind == EvidenceInventoryKind.Audit ? "audit" : "inventory")} {count.RecordNumber}", Watermark: null, sections,
            NotIncluded: ["What an item is and where the system has it, where the item is not in the printing person's sight: it is listed by its tag",
                $"What an item listed as \"{EvidencePaper.LegalHold}\" is, whoever printed this: it is listed by its tag and its shelf"])
        {
            // As the count's page does, those in their place among them: each is on the paper by its tag.
            AlsoNames = lines.Where(l => l.Item is not null).Select(l => AuditSubject.ById(AuditSubjects.EvidenceItem, l.Item!.Id)).Distinct().ToList(),
        };
    }
}

/// <summary>The words of a discrepancy report (roadmap 1.11, D19). What it shows is fixed, not a setting.</summary>
internal sealed class EvidenceDiscrepancyDocument(
    EvidenceInventory count, EvidenceInventoryTotalsDto totals, IReadOnlyList<EvidenceInventoryLineDto> lines, ReportPrinter printer, Func<string, string, string> words)
    : EvidencePaper(printer, words, PseudonymSubstitution.Nothing, namesByPseudonym: false)
{
    /// <summary>How many tags one row names: a long cell is slow to lay out.</summary>
    private const int TagsInARow = 60;

    /// <summary>In place of what the paper says of an item of a sealed report to nobody, its custodian of records among them.</summary>
    private const string NotOnPaper = "Not on this paper";

    public IReadOnlyList<ReportSection> Sections() =>
    [
        new("count", "The count",
        [
            Count(),
            new ReportNote("A count records what was found. It changes no item's chain of custody: a discrepancy is resolved by a custody act, so where the system has each item now is shown beside it."),
        ]),
        new("missing", "Not found", [Table(EvidenceInventoryResult.Missing, "Nothing the system had there was missing.")]),
        new("elsewhere", "Found in another of the counted locations", [Table(EvidenceInventoryResult.FoundElsewhere, "None.")]),
        new("unexpected", "Found where the system did not have it", [Table(EvidenceInventoryResult.Unexpected, "None.")]),
        new("unknown", "Tags that are not the agency's",
        [
            new ReportTable(["Tag", "Scanned in", "Scanned"],
                Of(EvidenceInventoryResult.UnknownTag).Select(l => (IReadOnlyList<string?>)[l.TagNumber, Scanned(l), By(l.RecordedAtUtc, l.RecordedByName)]).ToList(),
                "None.", Widths: [2, 4, 4]),
        ]),
        new("moved", "Moved while the count was open",
        [
            Table(EvidenceInventoryResult.MovedDuringCount, "None."),
            new ReportNote("An item that was not scanned, and that an entry of its chain of custody moved after the count was opened, is not counted as missing."),
        ]),
        new("found", "Found where the system had it", [Found()]),
    ];

    private ReportFields Count() => new(
    [
        new("Count", $"{(count.Kind == EvidenceInventoryKind.Audit ? "Audit" : "Inventory")} {Number(count.RecordNumber)}"),
        new("Of", EvidencePrintRules.OneLine(count.LocationPath)),
        new("Opened", By(count.OpenedAtUtc, count.OpenedByName)),
        new("Completed", count.CompletedAtUtc is { } completed ? By(completed, count.ClosedByName) : null),
        new("Conducted by", EvidencePrintRules.OneLine(count.ConductorName)),
        // Whoever opened the count named them, and they recorded nothing themselves: a reader takes no confirmation of theirs from this paper.
        new("Witness", count.WitnessName is { } witness ? $"{EvidencePrintRules.OneLine(witness)}, as named when it was opened" : "None named"),
        new("Items the system had there", Number(count.ExpectedCount)),
        new("Found in their place", Number(totals.Found)),
        new("Discrepancies", Number(totals.Discrepancies)),
        new("Not found", Number(totals.Missing)),
        new("Found elsewhere", Number(totals.FoundElsewhere)),
        new("Found unexpectedly", Number(totals.Unexpected)),
        new("Tags not the agency's", Number(totals.UnknownTag)),
        new("Moved during the count", Number(totals.MovedDuringCount)),
    ]);

    private IEnumerable<EvidenceInventoryLineDto> Of(EvidenceInventoryResult result) => lines.Where(l => l.Result == result);

    /// <summary>
    /// The items with one result: where the system had each when it was scanned, or when the count was completed for one that was not; where it was
    /// scanned; and where the system has it now, which is not to say that it is there: nobody may have acted on the count yet.
    /// </summary>
    private ReportTable Table(EvidenceInventoryResult result, string empty)
    {
        var scanned = result is EvidenceInventoryResult.FoundElsewhere or EvidenceInventoryResult.Unexpected;
        return new ReportTable(["Tag", "Category", scanned ? "Where the system had it then" : "Where the system had it at completion", .. scanned ? ["Scanned in", "Scanned"] : Array.Empty<string>(), "Where the system has it now"],
            Of(result).Select(l => (IReadOnlyList<string?>)
            [
                l.TagNumber,
                l.Item is { } item ? item.TagOnly ? LegalHold : Word(PicklistTypes.EvidenceCategory, item.CategoryCode!) : NotShown,
                l.Item is { StatusThen: { } statusThen } then ? Place(statusThen, then.LocationPathThen) : l.Item is { TagOnly: true } ? NotOnPaper : NotShown,
                .. scanned ? [Scanned(l), By(l.RecordedAtUtc, l.RecordedByName)] : Array.Empty<string?>(),
                l.Item is { StatusNow: { } statusNow } now ? OrReportedMissing(Place(statusNow, now.LocationPathNow, now.DisposedKindNow), now.IsReportedMissingNow)
                    : l.Item is { TagOnly: true } held ? held.LocationPathNow is { } shelf ? EvidencePrintRules.OneLine(shelf) : OnNoShelf : NotShown,
            ]).ToList(), empty, Widths: scanned ? [1.6f, 1.5f, 2.3f, 2, 2.2f, 2.3f] : [1.8f, 1.8f, 3.4f, 3.4f]);
    }

    /// <summary>The items in their place, their tags by location: each was scanned where the system had it.</summary>
    private ReportTable Found() => new(["Location", "Items", "Tags"],
        Of(EvidenceInventoryResult.Found).GroupBy(l => Scanned(l) ?? "", StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .SelectMany(g => g.Select(l => l.TagNumber).Chunk(TagsInARow).Select((tags, index) =>
                (IReadOnlyList<string?>)[index == 0 ? g.Key : $"{g.Key} (continued)", index == 0 ? Number(g.Count()) : null, string.Join(", ", tags)])).ToList(),
        "None.", Widths: [3, 0.8f, 6.4f]);

    private static string? Scanned(EvidenceInventoryLineDto line) => line.ScannedLocationPath is { } path ? EvidencePrintRules.OneLine(path) : null;

    /// <param name="disposedKind">Of an item in storage: that its destruction is recorded and waits for its witness.</param>
    private static string Place(EvidenceStatus status, string? location, string? disposedKind = null)
    {
        var at = location is null ? null : EvidencePrintRules.OneLine(location);
        return status switch
        {
            EvidenceStatus.InStorage when disposedKind is not null => $"Recorded as destroyed from {at ?? "storage"}, {NotConfirmedYet}",
            EvidenceStatus.InStorage => at ?? "In storage",
            EvidenceStatus.Submitted => at is null ? "Submitted, not yet accepted into storage" : $"{at} (submitted, not yet accepted into storage)",
            EvidenceStatus.InTransit => "Handed over, not yet received",
            EvidenceStatus.CheckedOut => "Checked out",
            EvidenceStatus.Missing => "Missing",
            _ => "No longer in custody",
        };
    }
}

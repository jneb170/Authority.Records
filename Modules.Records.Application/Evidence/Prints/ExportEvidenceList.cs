using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Prints;

/// <summary>
/// Exports the evidence list to CSV (roadmap 1.11, "Prints, labels and receipts"), as every list is (1.7): the list's own page query, sent page by
/// page, so the file holds the items the caller sees on the page and no other. Its columns are the page's. The report an item was taken in on is
/// not one, nor is who has it for an outside party. An item the page tells by its tag alone has the tag, "Legal hold" and where it is kept, and so has one of a sealed
/// report that the page shows its custodian of records whole (roadmap 1.20 PR 10d).
/// </summary>
/// <param name="Query">The list's filters and sort; its page number and size are ignored.</param>
[RequiresPermission(Permissions.RecordsExport)]
[Audited(AuditKind.Export)]
public sealed record ExportEvidenceListCommand(GetEvidenceItemsPageQuery Query) : IRequest<CsvExport>;

public sealed class ExportEvidenceListValidator : AbstractValidator<ExportEvidenceListCommand>
{
    public ExportEvidenceListValidator() => RuleFor(x => x.Query).NotNull();
}

public sealed class ExportEvidenceListHandler(ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportEvidenceListCommand, CsvExport>
{
    private readonly ITenantProvider _tenant = tenant;

    public async Task<CsvExport> Handle(ExportEvidenceListCommand request, CancellationToken cancellationToken)
    {
        await PrepareAsync(cancellationToken);
        var words = await EvidencePrintRules.WordsAsync(Db, _tenant.GetAgencyId(), cancellationToken);
        var q = request.Query;
        var description = ExportShapes.Describe(
            ("status", q.Status is { } status ? EvidencePaper.StatusWord(status) : null), ("location", q.LocationId),
            ("held as", q.CustodyReason is { } reason ? EvidencePaper.Reason(reason) : null),
            ("retention class", q.RetentionClass is { } kept ? EvidenceRetentionClasses.Label(kept) : null),
            ("held by the exporting person", q.HeldByMe ? true : null), ("overdue", q.Overdue ? true : null), ("on hold", q.OnHold ? true : null),
            ("eligible for disposition", q.Eligible ? true : null), ("report type", q.OwnerType), ("report", q.OwnerId))
            + "; " + ExportShapes.Sort(q.SortField, q.SortDescending);

        return await Exporter.ExportAsync(Shape(Context, words),
            (s, page, ct) => s.Send(q with { PageNumber = page, PageSize = ListPaging.MaxPageSize, ForPaper = true }, ct),
            description, cancellationToken);
    }

    private static ExportShape<EvidenceItemListItemDto> Shape(ExportContextHolder c, Func<string, string, string> words) => new(
        RecordOutputs.EvidenceList, AuditSubjects.EvidenceItem, "evidence",
        ["Tag", "Status", "Category", "Held as", "Where", "Intake recorded", "Due back"],
        i => i.TagOnly ? [i.TagNumber, EvidencePaper.LegalHold, null, null, i.LocationPath ?? EvidencePaper.OnNoShelf, null, null] :
             [i.TagNumber, EvidencePaper.StatusWord(i.Status!.Value), words(PicklistTypes.EvidenceCategory, i.CategoryCode!), EvidencePaper.Reason(i.CustodyReason!.Value), EvidencePaper.OrReportedMissing(Where(i, words), i.PendingMissingEventId is not null),
              c.Value.RecordTime(i.SubmittedAtUtc!.Value, null, null), i.DueOn is { } due ? c.Value.Date(due.ToDateTime(TimeOnly.MinValue)) : null],
        i => new ExportedRecord(AuditSubjects.EvidenceItem, i.Id, null));

    /// <summary>Where the item is, as the list says it, but for "you": whoever reads the file is told who.</summary>
    private static string Where(EvidenceItemListItemDto i, Func<string, string, string> words) => i.Status switch
    {
        EvidenceStatus.Submitted => i.LocationPath is { } drop ? $"{drop}, waiting to be accepted"
            : i.PendingReceiverUserId is not null ? "Handed to a custodian to accept"
            : i.HolderUserName is { } back ? $"Sent back to {back}" : "Submitted",
        EvidenceStatus.InStorage when i.DisposedKind is not null => $"Recorded as destroyed from {i.LocationPath ?? "storage"}, {EvidencePaper.NotConfirmedYet}",
        EvidenceStatus.InStorage => i.LocationPath ?? "In storage",
        EvidenceStatus.InTransit => $"On its way from {i.HolderUserName ?? "someone"}",
        EvidenceStatus.CheckedOut => i.HolderPartyCode is { } party ? $"Out to {words(PicklistTypes.EvidenceExternalParty, party)}" : $"Checked out to {i.HolderUserName ?? "someone"}",
        EvidenceStatus.Missing => "Missing",
        _ => "Disposed of",
    };
}

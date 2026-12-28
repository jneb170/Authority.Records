using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Cases.Commands.ExportFilingPacket;

/// <summary>
/// Hands out a filing packet: the stored copy sent with a disclosure, or, for a draft, a preview built
/// from the record now and stamped as not sent. The packet carries criminal justice information, so
/// every export is recorded (who, when, which filing and disclosure) in the audit trail. For the
/// case's primary investigator, or a supervisor or admin. It lists the files and holds none of them (roadmap 1.8, D26):
/// <see cref="ExportFilingPacketBundle.ExportFilingPacketBundleCommand"/> sends them with it.
/// </summary>
/// <remarks>
/// An <see cref="AuditKind.Export"/> (roadmap 1.4 PR 4c): its access row is always written, refused, failed or not, and
/// names the filing and every record the packet sends out (<see cref="FilingPacket.ExportedRecords"/>), so "who exported
/// this record" can be answered. The packet is not handed over when that row cannot be written (D9). The filing's own
/// export log (<c>CaseFilingExport</c>) and its change row stay as they were: they are saved before that row is written,
/// so they record the attempt, and a packet refused for want of its access row (an alert, CJIS AU-5) still has its log
/// entry. Whether a packet was handed over is that access row's outcome, as for 1.7's outputs.
/// </remarks>
/// <param name="DisclosureNumber">Which disclosure's packet; null for a draft's preview.</param>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Export, Subject = AuditSubjects.CaseFiling, SubjectKey = nameof(FilingId))]
public sealed record ExportFilingPacketCommand(Guid FilingId, int? DisclosureNumber) : IRequest<FilingPacket>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseFiling(FilingId)];
}

public sealed class ExportFilingPacketValidator : AbstractValidator<ExportFilingPacketCommand>
{
    public ExportFilingPacketValidator()
    {
        RuleFor(x => x.FilingId).NotEmpty();
        RuleFor(x => x.DisclosureNumber).GreaterThan(0).When(x => x.DisclosureNumber is not null);
    }
}

public sealed class ExportFilingPacketHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService images) : IRequestHandler<ExportFilingPacketCommand, FilingPacket>
{
    public async Task<FilingPacket> Handle(ExportFilingPacketCommand request, CancellationToken cancellationToken)
    {
        var (caseRecord, filing) = await CaseFilingSupport.LoadAsync(db, request.FilingId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        await CaseFilingSupport.EnsureCanFileAsync(db, caseRecord, userId, currentUser, "print the filing packet of", cancellationToken);
        // A packet carries the report's narratives and people to the prosecutor: not made of a report a court sealed, a copy of one that
        // went before the seal neither (3.3 B9). Of an arrest a court closed a packet holds nothing already (FilingPacketRecords), and what
        // was sent before stays for whoever may open the arrest.
        await SealedMarking.RefuseOutwardAsync(db, [caseRecord.IncidentId], cancellationToken);
        // Every packet, stored or drafted, carries the incident's narratives and people: a reader of the case who may not see
        // its incident (covered only by the unit the case is assigned to: owner, 6 December 2026) is refused both.
        await CaseVisibility.EnsureIncidentSeenAsync(db, caseRecord.IncidentId, "Exporting the filing packet", cancellationToken);

        var now = DateTime.UtcNow;
        db.CaseFilingExports.Add(filing.RecordExport(request.DisclosureNumber, userId, now));

        FilingPacket packet;
        if (request.DisclosureNumber is { } number)
        {
            packet = await FilingPacketExports.StoredAsync(db, filing, number, cancellationToken);
        }
        else
        {
            var items = await CaseDisclosableItems.ReadForAsync(db, images, caseRecord, filing, cancellationToken);
            packet = await FilingPacketBuilder.BuildAsync(
                db, directory, users, currentUser, caseRecord, filing, disclosure: null, items, items, userId, now, cancellationToken);
        }
        (packet, _) = await FilingPacketFiles.ForReaderAsync(db, currentUser, caseRecord, filing, packet, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        return packet with { ExportedRecords = FilingPacketExports.RecordsIn(caseRecord, filing, packet) };
    }
}

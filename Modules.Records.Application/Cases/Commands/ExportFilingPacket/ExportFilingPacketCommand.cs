using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Cases.Commands.ExportFilingPacket;

/// <summary>
/// Hands out a filing packet: the stored copy sent with a disclosure, or, for a draft, a preview built
/// from the record now and stamped as not sent. The packet carries criminal justice information, so
/// every export is recorded (who, when, which filing and disclosure) in the audit trail. For the
/// case's primary investigator, or a supervisor or admin.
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
    IUserLookupService users) : IRequestHandler<ExportFilingPacketCommand, FilingPacket>
{
    public async Task<FilingPacket> Handle(ExportFilingPacketCommand request, CancellationToken cancellationToken)
    {
        var (caseRecord, filing) = await CaseFilingSupport.LoadAsync(db, request.FilingId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        await CaseFilingSupport.EnsureCanFileAsync(db, caseRecord, userId, currentUser, "print the filing packet of", cancellationToken);
        // Every packet, stored or drafted, carries the incident's narratives and people: a reader of the case who may not see
        // its incident (covered only by the unit the case is assigned to: owner, 6 December 2026) is refused both.
        await CaseVisibility.EnsureIncidentSeenAsync(db, caseRecord.IncidentId, "Exporting the filing packet", cancellationToken);

        var now = DateTime.UtcNow;
        db.CaseFilingExports.Add(filing.RecordExport(request.DisclosureNumber, userId, now));

        FilingPacket packet;
        if (request.DisclosureNumber is { } number)
        {
            var stored = await db.CaseFilingPackets.AsNoTracking()
                .Where(p => p.FilingId == filing.Id && p.DisclosureNumber == number)
                .Select(p => p.Content)
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException("The packet for that disclosure is no longer held.");
            // The stored packet is the record of what was disclosed to the prosecutor, so it is exported as stored to
            // anyone who may print this case's packets and see its incident, whatever else they can read now (roadmap 1.3,
            // decided in the spec).
            packet = FilingPacket.Deserialize(stored);
        }
        else
        {
            var items = await CaseDisclosableItems.ReadAsync(db, caseRecord, cancellationToken);
            packet = await FilingPacketBuilder.BuildAsync(
                db, directory, users, currentUser, caseRecord, filing, disclosure: null, items, userId, now, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        return packet with { ExportedRecords = ExportedRecords(caseRecord, filing, packet) };
    }

    /// <summary>
    /// The records the packet sends out, as it holds them: the case, its incident, the defendant and the arrest the filing
    /// names, every other person on the report (victims, witnesses, juveniles), each by the name record number the packet
    /// prints for them, and each narrative (the report and its supplements). A stored packet holds no other id for its
    /// people. The places in it (the incident's, the arrest's, the people's addresses) are named through those records.
    /// </summary>
    private static IReadOnlyList<AuditSubject> ExportedRecords(
        Modules.Records.Domain.Entities.Case caseRecord, Modules.Records.Domain.Entities.CaseFiling filing, FilingPacket packet)
    {
        var defendantNumber = packet.Defendant.NameRecordNumber();
        var records = new List<AuditSubject>
        {
            AuditSubject.ById(AuditSubjects.Case, caseRecord.Id),
            new(AuditSubjects.Incident, caseRecord.IncidentId, packet.IncidentRecordNumber),
            new(AuditSubjects.Name, filing.DefendantNameId, defendantNumber),
        };
        if (filing.ArrestId is { } arrestId)
            records.Add(AuditSubject.ById(AuditSubjects.Arrest, arrestId));
        records.AddRange(packet.Persons
            .Select(p => p.NameRecordNumber())
            .OfType<long>()
            .Where(n => n != defendantNumber)
            .Distinct()
            .Select(n => AuditSubject.ByNumber(AuditSubjects.Name, n)));
        records.AddRange(packet.Narratives
            .Select(n => AuditSubject.ByNumber(AuditSubjects.Narrative, n.RecordNumber))
            .Distinct());
        return records;
    }
}

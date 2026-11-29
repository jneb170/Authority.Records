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
/// <param name="DisclosureNumber">Which disclosure's packet; null for a draft's preview.</param>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseFiling, SubjectKey = nameof(FilingId))]
public sealed record ExportFilingPacketCommand(Guid FilingId, int? DisclosureNumber) : IRequest<FilingPacket>;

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
        CaseFilingSupport.EnsureCanFile(caseRecord, userId, currentUser, "print the filing packet of");

        var now = DateTime.UtcNow;
        db.CaseFilingExports.Add(filing.RecordExport(request.DisclosureNumber, userId, now));

        FilingPacket packet;
        if (request.DisclosureNumber is { } number)
        {
            var stored = await db.CaseFilingPackets.AsNoTracking()
                .Where(p => p.FilingId == filing.Id && p.DisclosureNumber == number)
                .Select(p => p.Content)
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException("The packet for that disclosure was not stored.");
            // The stored packet is the record of what was disclosed to the prosecutor, so it is exported as stored to
            // anyone who may print this case's packets, whatever they can read now (roadmap 1.3, decided in the spec).
            packet = FilingPacket.Deserialize(stored);
        }
        else
        {
            var items = await CaseDisclosableItems.ReadAsync(db, caseRecord, cancellationToken);
            packet = await FilingPacketBuilder.BuildAsync(
                db, directory, users, currentUser, caseRecord, filing, disclosure: null, items, userId, now, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        return packet;
    }
}

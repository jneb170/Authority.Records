using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// Records a print of a state citation form (1.7), the copy handed to the defendant. Printing the form is part of
/// issuing it, so it needs <see cref="Permissions.CitationRead"/> only; it is logged all the same. Refused unless the
/// agency's state has a citation form (<see cref="StateProfile.HasTexasCitationForm"/>), whatever page calls it.
/// Returns the output number. The form itself carries no internal marking or output number.
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.Print, Subject = AuditSubjects.Citation, SubjectKey = nameof(RecordNumber))]
public sealed record RecordCitationFormPrintCommand(long RecordNumber) : IRequest<string>;

public sealed class RecordCitationFormPrintValidator : AbstractValidator<RecordCitationFormPrintCommand>
{
    public RecordCitationFormPrintValidator() => RuleFor(x => x.RecordNumber).GreaterThan(0);
}

public sealed class RecordCitationFormPrintHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : IRequestHandler<RecordCitationFormPrintCommand, string>
{
    public async Task<string> Handle(RecordCitationFormPrintCommand request, CancellationToken cancellationToken)
    {
        var state = await AgencyStateSettings.GetAsync(db, tenant.GetAgencyId(), cancellationToken);
        if (!state.State.HasTexasCitationForm)
            throw new InvalidOperationException("Citation record not found.");

        // Only a citation the user can see (roadmap 1.3): the agency's, with the citations module on.
        var citationId = await db.Citations.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .Where(c => c.RecordNumber == request.RecordNumber)
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Citation record not found.");
        // The defendant's copy is read outside the agency: not made of a citation a court sealed (3.3 B9).
        await SealedMarking.RefuseOutwardAsync(db, [citationId], cancellationToken);

        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrint(reservation, RecordOutputs.CitationForm, RecordOutputs.Pdf, "Citation", citationId, request.RecordNumber, [], null);
        await db.SaveChangesAsync(cancellationToken);
        return reservation.DisplayNumber;
    }
}

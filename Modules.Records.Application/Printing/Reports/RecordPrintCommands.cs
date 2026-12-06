using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// Records that the name record print page was opened (1.7). The page is printed by the browser, so the output is
/// logged when the page is shown, before the record is; a page that cannot record shows nothing. Returns the output
/// number and the agency's handling marking, which the page prints in its footer.
/// </summary>
[RequiresPermission(Permissions.RecordsPrint)]
[Audited(AuditKind.Print, Subject = AuditSubjects.Name, SubjectKey = nameof(RecordNumber))]
public sealed record RecordNamePrintCommand(long RecordNumber) : IRequest<RecordedPrint>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.ByNumber("Name", RecordNumber)];
}

/// <summary>A print the browser draws: its output number, the handling line, and who printed it, to print with it.</summary>
public sealed record RecordedPrint(string OutputNumber, string Marking, string PrintedBy)
{
    /// <summary>
    /// The name print of a victim with a pseudonym in force (roadmap 1.27), for a printer who may see the true name: the
    /// pseudonym, printed in place of the name. Null for anyone else, and for a person with no pseudonym.
    /// </summary>
    public string? Pseudonym { get; init; }

    /// <summary>
    /// The person is a victim with a pseudonym in force: the print withholds the name, date and place of birth,
    /// identifiers, phones and the record number, whoever prints it, as every other print does.
    /// </summary>
    public bool NameWithheld { get; init; }
}

/// <summary>
/// Records a print of a state citation form (1.7), the copy handed to the defendant. Printing the form is part of
/// issuing it, so it needs <see cref="Permissions.CitationRead"/> only; it is logged all the same. Refused unless the
/// agency's state has a citation form (<see cref="StateProfile.HasTexasCitationForm"/>), whatever page calls it.
/// Returns the output number. The form itself carries no internal marking or output number.
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.Print, Subject = AuditSubjects.Citation, SubjectKey = nameof(RecordNumber))]
public sealed record RecordCitationFormPrintCommand(long RecordNumber) : IRequest<string>;

public sealed class RecordNamePrintValidator : AbstractValidator<RecordNamePrintCommand>
{
    public RecordNamePrintValidator() => RuleFor(x => x.RecordNumber).GreaterThan(0);
}

public sealed class RecordCitationFormPrintValidator : AbstractValidator<RecordCitationFormPrintCommand>
{
    public RecordCitationFormPrintValidator() => RuleFor(x => x.RecordNumber).GreaterThan(0);
}

public sealed class RecordNamePrintHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyTimeZoneProvider timeZones,
    IUserLookupService users)
    : IRequestHandler<RecordNamePrintCommand, RecordedPrint>
{
    public async Task<RecordedPrint> Handle(RecordNamePrintCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.HasPermission(Permissions.NameRead))
            throw new UnauthorizedAccessException("Printing a name record needs permission to read names.");

        // The jurisdiction's shared name index, through its query filters: another jurisdiction's name is not found.
        var nameId = await db.Names.AsNoTracking()
            .Where(n => n.RecordNumber == request.RecordNumber)
            .Select(n => (Guid?)n.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");

        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrint(reservation, RecordOutputs.NamePrint, RecordOutputs.BrowserPrint, "Name", nameId, request.RecordNumber, [], null);
        await db.SaveChangesAsync(cancellationToken);
        var (_, marking) = await PrintSettings.ExportSettingsAsync(db, tenant.GetAgencyId(), cancellationToken);
        var printedBy = await users.GetDisplayNameAsync(reservation.UserId, cancellationToken) ?? "Unknown user";
        // Victim pseudonyms (roadmap 1.27, the owner's ruling of 6 December 2026): like every other print, the name print
        // of a victim with a pseudonym in force carries no true name, for anyone. It names the pseudonym in its place for a
        // printer who may see the true name; anyone else gets neither, since the pseudonym beside a record they opened by
        // the true name would tie the two.
        var shown = await ScreenPseudonyms.ForNameAsync(db, currentUser, nameId, cancellationToken);
        return new RecordedPrint(reservation.DisplayNumber, marking, printedBy)
        {
            Pseudonym = shown is { Hide: false } ? shown.Pseudonym : null,
            NameWithheld = shown is not null,
        };
    }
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

        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrint(reservation, RecordOutputs.CitationForm, RecordOutputs.Pdf, "Citation", citationId, request.RecordNumber, [], null);
        await db.SaveChangesAsync(cancellationToken);
        return reservation.DisplayNumber;
    }
}

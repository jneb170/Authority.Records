using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// Prints a name record (1.7; a PDF since classic retirement B10, when the browser-printed classic page went): the
/// identity, physical description, identifiers and driver's licence of a person, or a business's name, and when the
/// record was made and changed. The name is read through the query its screen uses, so <c>name.read</c> and the name's
/// visibility apply; the print is logged before it is returned. Where the agency's screens show pseudonyms
/// (<c>PseudonymOnScreens</c>, roadmap 1.27; the name print follows the screens), a victim with a pseudonym in force, or a
/// record merged into one, is printed without their name, date and place of birth, identifiers, licence or record number,
/// whoever prints it; the pseudonym stands in their place only for a printer who may see the true name.
/// </summary>
[RequiresPermission(Permissions.RecordsPrint)]
[Audited(AuditKind.Print)]
public sealed record PrintNameReportCommand(
    Guid? Id = null, long? RecordNumber = null, IReadOnlyList<string>? Sections = null, string? Recipient = null)
    : IRequest<RecordReport>, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets =>
        [RecordTarget.Owner(AuditSubjects.Name, Id ?? Guid.Empty), .. RecordNumber is { } number ? [RecordTarget.ByNumber(AuditSubjects.Name, number)] : Array.Empty<RecordTarget>()];

    /// <summary>The name printed, by whichever key the caller gave (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Id is { } id ? [AuditSubject.ById(AuditSubjects.Name, id)]
        : RecordNumber is { } number ? [AuditSubject.ByNumber(AuditSubjects.Name, number)]
        : [];
}

public sealed class PrintNameReportValidator : AbstractValidator<PrintNameReportCommand>
{
    public PrintNameReportValidator()
    {
        RuleFor(x => x).Must(x => (x.Id is not null) ^ (x.RecordNumber is not null))
            .WithMessage("Name the name record by its id or its record number, not both.");
        RuleFor(x => x.RecordNumber).GreaterThan(0).When(x => x.RecordNumber is not null);
        // The name print has no optional sections: asking for one is a mistake, not a choice to ignore.
        RuleFor(x => x.Sections).Must(s => s is null || s.Count == 0)
            .WithMessage("The name record print has no optional sections.");
        RuleFor(x => x.Recipient).MaximumLength(RecordOutputs.RecipientMaxLength);
    }
}

public sealed class PrintNameReportHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<PrintNameReportCommand, RecordReport>
{
    /// <summary>The section codes of the name print, in its order. None is optional.</summary>
    public const string Identity = PrintSections.Front;
    public const string Physical = "physical";
    public const string Identification = "identification";
    public const string License = "license";
    public const string RecordInfo = "record";

    public async Task<RecordReport> Handle(PrintNameReportCommand request, CancellationToken cancellationToken)
    {
        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        var body = await new NameReportBuilder(sender, db, tenant, currentUser, p).BuildAsync(request, cancellationToken);
        return await p.FinishAsync(body, request.Recipient, cancellationToken);
    }

    /// <summary>The last four digits only, as the classic page printed it.</summary>
    internal static string? MaskedSsn(string? ssn)
    {
        if (string.IsNullOrWhiteSpace(ssn))
            return null;
        var digits = ssn.Replace("-", "", StringComparison.Ordinal).Trim();
        return digits.Length < 4 ? "***-**-????" : $"***-**-{digits[^4..]}";
    }
}

/// <summary>
/// The name record's own words, read as the name's screen reads them, before anything is logged.
/// </summary>
internal sealed class NameReportBuilder(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, ReportPrinter p)
{
    public async Task<RecordReportBody> BuildAsync(PrintNameReportCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.HasPermission(Permissions.NameRead))
            throw new UnauthorizedAccessException("Printing a name record needs permission to read names.");

        // The jurisdiction's shared name index, as the name's screen reads it: a name the user may not see (another
        // jurisdiction's, or a juvenile-only subject, D15) is not found.
        var name = request.Id is { } id
            ? await sender.Send(new GetNameByIdQuery(id), cancellationToken)
            : await sender.Send(new GetNameByRecordNumberQuery(request.RecordNumber!.Value), cancellationToken);
        if (name is null)
            throw new InvalidOperationException("Name record not found.");

        await p.LoadAsync(cancellationToken);

        // Victim pseudonyms (roadmap 1.27, the owner's ruling of 6 December 2026): like every other print, the name print
        // of a victim with a pseudonym in force carries no true name, for anyone. It names the pseudonym in its place for a
        // printer who may see the true name; anyone else gets neither, since the pseudonym beside a record they opened by
        // the true name would tie the two.
        var shown = await ScreenPseudonyms.ForNameAsync(db, currentUser, name.Id, cancellationToken);
        var withheld = shown is not null;
        var pseudonym = shown is { Hide: false } ? shown.Pseudonym : null;

        var labels = await LabelsAsync(name, cancellationToken);
        string? Label(Guid? itemId) => itemId is { } key ? labels.GetValueOrDefault(key) : null;
        string? Kept(string? value) => withheld ? PseudonymSubstitution.WithheldCell : Blank(value);

        var person = name.NameType == NameTypes.Person;
        // Every section printed is logged, as the other record prints log theirs (the front page is always added).
        IReadOnlyList<string> printed = person
            ? [PrintNameReportHandler.Physical, PrintNameReportHandler.Identification, PrintNameReportHandler.License, PrintNameReportHandler.RecordInfo]
            : [PrintNameReportHandler.RecordInfo];
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, p.Zone).Date;
        // A deceased person's age is their age at death.
        var age = PersonAge.On(name.DateOfBirth, name.DeceasedDate ?? today);
        // Marked as the other prints mark a juvenile, whether or not the date of birth itself is withheld from this print.
        var juvenile = person && age is { } years && years < p.AdultCriminalAge;

        var built = new List<ReportSection>();
        var identity = new List<ReportBlock>();
        if (withheld)
            identity.Add(new ReportNote(pseudonym is not null
                ? $"A victim pseudonym is on file: this person is printed as {pseudonym}, and their name, date of birth, identifiers and record number are withheld."
                : "This person's name, date of birth, identifiers and record number are withheld."));
        // A merged record still prints, as its screen still opens. The survivor is not named; whether it stands for a
        // protected victim was decided above, on the survivor (ForNameAsync follows the merge forward).
        else if (name.IsRetired)
            identity.Add(new ReportNote("This record was merged into another name and is kept read only."));
        var printedName = withheld
            ? pseudonym is not null ? $"{pseudonym} (pseudonym)" : "Name withheld"
            : name.LastOrBusinessName;
        identity.Add(new ReportFields(person
            ? [
                new("Last name", printedName + (juvenile ? " (JUVENILE)" : "")),
                new("First name", Kept(name.FirstName)),
                new("Middle name", Kept(name.MiddleName)),
                new("Suffix", Kept(Label(name.SuffixId))),
                new("Place of birth", Kept(name.PlaceOfBirth)),
                new("Deceased", Kept(name.DeceasedDate is { } died ? ReportPrinter.Date(died) : null)),
                new("US citizen", name.IsCitizen ? "Yes" : "No"),
            ]
            : [new("Business name", printedName)]));
        built.Add(new ReportSection(PrintNameReportHandler.Identity, "Identity", identity));

        if (person)
        {
            built.Add(new ReportSection(PrintNameReportHandler.Physical, "Physical description", [
                new ReportFields([
                    new("Sex", Label(name.SexId)),
                    new("Race", Label(name.RaceId)),
                    new("Date of birth", withheld ? PseudonymSubstitution.WithheldCell : ReportPrinter.Date(name.DateOfBirth)),
                    new("Age", withheld ? PseudonymSubstitution.WithheldCell : age?.ToString(CultureInfo.InvariantCulture)),
                    new("Height", name.HeightInches is { } h ? $"{h / 12}' {h % 12}\"" : null),
                    new("Weight", name.WeightLbs is { } w ? $"{w} lb" : null),
                    new("Hair", Label(name.HairColorId)),
                    new("Eyes", Label(name.EyeColorId)),
                ]),
            ]));
            built.Add(new ReportSection(PrintNameReportHandler.Identification, "Identification", [
                new ReportFields([
                    new("SSN", withheld ? PseudonymSubstitution.WithheldCell : PrintNameReportHandler.MaskedSsn(name.SocialSecurityNumber)),
                    new("FBI number", Kept(name.FbiNumber)),
                    new("Local number", Kept(name.LocalNumber)),
                ]),
            ]));
            built.Add(new ReportSection(PrintNameReportHandler.License, "Driver's license", [
                new ReportFields([
                    new("Number", Kept(name.DriversLicenseNumber)),
                    new("State", Kept(Label(name.DriversLicenseStateId))),
                ]),
            ]));
        }

        built.Add(new ReportSection(PrintNameReportHandler.RecordInfo, "Record", [
            new ReportFields([
                new("Created", p.Time(name.CreatedAtUtc)),
                new("Last changed", name.ModifiedBy.HasValue ? p.Time(name.UpdatedAtUtc) : null),
            ]),
        ]));

        // The record number would lead back to the person: withheld with the name, in the label and the file name too.
        var label = withheld ? "Name record" : $"Name {name.RecordNumber.ToString(CultureInfo.InvariantCulture)}";
        return new RecordReportBody(RecordOutputs.NamePrint, AuditSubjects.Name, name.Id, name.RecordNumber, "Name record", label,
            null, built, printed, [], juvenile);
    }

    /// <summary>The picklist labels of the codes the name carries (the jurisdiction's own lists).</summary>
    private async Task<IReadOnlyDictionary<Guid, string>> LabelsAsync(NameDto name, CancellationToken cancellationToken)
    {
        var ids = new[] { name.SexId, name.RaceId, name.HairColorId, name.EyeColorId, name.DriversLicenseStateId, name.SuffixId }
            .Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<Guid, string>();
        var jurisdictionId = tenant.GetJurisdictionId();
        return await db.PicklistItems.AsNoTracking()
            .Where(i => i.JurisdictionId == jurisdictionId && ids.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.Label, cancellationToken);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

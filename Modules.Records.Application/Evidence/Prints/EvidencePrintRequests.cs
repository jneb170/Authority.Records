using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Release.Pseudonyms;
using System.Globalization;
using System.Text;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Prints;

/// <summary>
/// Prints barcode labels for evidence items (roadmap 1.11, D20), one a label in the order named, each item once: the agency, the tag
/// in text and as a barcode, the report's number and the item's number on it when the caller may see that report, the category and
/// the intake date. Never a person, an owner, a value or an offense. The items are named by id (<paramref name="ItemIds"/>) or tag
/// (<paramref name="Tags"/>, typed or scanned); one the caller may not see is not found, and the label of one they are told of by its tag alone
/// (<see cref="EvidenceItemDto.TagOnly"/>) says the tag and nothing else. One output of the log, whatever the number of labels, naming every item.
/// </summary>
/// <remarks>Needs <c>evidence.custody</c> or <c>evidence.intake</c> besides <c>records.print</c>: whoever bags or stores the item.</remarks>
[RequiresPermission(Permissions.RecordsPrint)]
[ScopeCheckedInHandler("Prints only the items the user's records.print scope covers, as evidence.read's scope covers them.")]
[Audited(AuditKind.Print)]
public sealed record PrintEvidenceLabelsCommand(IReadOnlyList<Guid>? ItemIds = null, IReadOnlyList<string>? Tags = null)
    : IRequest<EvidenceLabelPrint>, IAuditSubjectSource
{
    /// <summary>The items the request names by id; the labels printed name every item (<see cref="EvidenceLabelPrint"/>).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.EvidenceItem, ItemIds);
}

/// <summary>
/// Prints barcode labels for storage locations (roadmap 1.11, D10 and D20), one a label in the order named, each once: the code, in
/// text and as a barcode that says <c>LOC:</c> and the code, and the name. Another agency's location is not found; one no longer in
/// use is refused. A location whose label was printed keeps its code for good (<see cref="EvidenceStorageLocation.Update"/>).
/// </summary>
/// <remarks>Needs <c>evidence.manage</c> besides <c>records.print</c>.</remarks>
[RequiresPermission(Permissions.RecordsPrint)]
[ScopeCheckedInHandler("A storage location is the agency's, of no unit and no author, and its label holds no record: any scope prints it.")]
[Audited(AuditKind.Print)]
public sealed record PrintEvidenceLocationLabelsCommand(IReadOnlyList<Guid> LocationIds) : IRequest<EvidenceLabelPrint>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.EvidenceLocation, LocationIds);
}

/// <summary>One item of a recorded hand-off: the item and its checkout or hand-over event.</summary>
public sealed record EvidenceHandOffInput(Guid ItemId, Guid EventId);

/// <summary>
/// Prints the receipt of a recorded hand-off for signature (roadmap 1.11, D7): when and by whom the items were handed over, to whom,
/// why, when they are due back and the receiver's reference, each item with its tag and what was handed over, and lines for both to
/// sign. One receipt covers one hand-off, of one item or a batch: the items must have gone together from one person to one receiver.
/// It prints the hand-off as a later correction left it; one withdrawn or set aside has no receipt. The output of the log names the
/// events, which is how the receipt's number is found from the hand-off (owner, 9 December 2026: an event cannot carry it, D6).
/// A return to the owner has one too (D17): whom the items went back to, who took them and what they showed, and the court's order and its
/// condition where the request names one.
/// </summary>
/// <remarks>
/// Needs, besides <c>records.print</c>, <c>evidence.custody</c>, or to have the item, or to have recorded handing it over: an officer
/// who gives an item to a court clerk no longer holds it, and their own <c>evidence.read</c> scope may no longer show it, when the
/// receipt is printed. That widens the scope only; a restricted report still hides its item (D24).
/// </remarks>
[RequiresPermission(Permissions.RecordsPrint)]
[ScopeCheckedInHandler("Prints only the items the user's records.print scope covers, as evidence.read's scope covers them, or handed over by the user.")]
[Audited(AuditKind.Print)]
public sealed record PrintEvidenceReceiptCommand(IReadOnlyList<EvidenceHandOffInput> HandOffs) : IRequest<RecordReport>, IAuditSubjectSource
{
    /// <summary>The items handed over.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.EvidenceItem, HandOffs?.Select(h => h.ItemId));
}

/// <summary>
/// The labels of one print, every word already formatted, for the label stock and the barcode the agency uses (its settings
/// <c>EvidenceLabelSize</c> and <c>EvidenceBarcodeSymbology</c>). Drawn by <c>EvidenceLabelPdfDocument</c>. The labels carry no output
/// number and no marking: what a label shows is fixed (D20), and the tag is what identifies the bag.
/// </summary>
/// <param name="Size">One of <see cref="EvidenceLabelSizes"/>.</param>
/// <param name="Symbology">One of <see cref="EvidenceBarcodeSymbologies"/>.</param>
/// <param name="FileName">What the PDF is called: the kind of label and the output number.</param>
/// <param name="Subjects">The records labelled, and the reports the labels name, for the audit row; not printed.</param>
public sealed record EvidenceLabelPrint(
    string OutputNumber, string Size, string Symbology, string FileName, IReadOnlyList<EvidenceLabel> Labels, IReadOnlyList<AuditSubject> Subjects)
    : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Subjects;
}

/// <summary>One label (D20).</summary>
/// <param name="Agency">The agency's name, on an item's label only.</param>
/// <param name="Text">The tag, or the location's code, as printed for people to read.</param>
/// <param name="Barcode">What the barcode says: the tag and nothing else, or <c>LOC:</c> and the location's code.</param>
/// <param name="Lines">
/// What else it says: the report and item number when the printer may see the report, the category and the intake date; or the location's name.
/// Nothing, of an item they are told of by its tag alone.
/// </param>
public sealed record EvidenceLabel(string? Agency, string Text, string Barcode, IReadOnlyList<string> Lines);

public sealed class PrintEvidenceLabelsValidator : AbstractValidator<PrintEvidenceLabelsCommand>
{
    public PrintEvidenceLabelsValidator()
    {
        RuleFor(c => (c.ItemIds == null ? 0 : c.ItemIds.Count) + (c.Tags == null ? 0 : c.Tags.Count)).InclusiveBetween(1, RecordOutputs.MaxSubjects)
            .OverridePropertyName(nameof(PrintEvidenceLabelsCommand.ItemIds))
            .WithMessage($"Name 1 to {RecordOutputs.MaxSubjects} items, by id or tag.");
        RuleForEach(c => c.ItemIds).NotEmpty();
        RuleForEach(c => c.Tags).Must(t => EvidenceTags.NormalizePrePrinted(t) is not null)
            .WithMessage($"A tag is {EvidenceTags.MinLength} to {EvidenceTags.MaxLength} letters, digits and dashes.");
    }
}

public sealed class PrintEvidenceLocationLabelsValidator : AbstractValidator<PrintEvidenceLocationLabelsCommand>
{
    public PrintEvidenceLocationLabelsValidator()
    {
        RuleFor(c => c.LocationIds).Must(ids => ids is { Count: >= 1 and <= RecordOutputs.MaxSubjects })
            .WithMessage($"Name 1 to {RecordOutputs.MaxSubjects} storage locations.");
        RuleForEach(c => c.LocationIds).NotEmpty();
    }
}

public sealed class PrintEvidenceReceiptValidator : AbstractValidator<PrintEvidenceReceiptCommand>
{
    public PrintEvidenceReceiptValidator()
    {
        RuleFor(c => c.HandOffs).Must(h => h is { Count: >= 1 and <= RecordOutputs.MaxSubjects })
            .WithMessage($"Name the hand-off of 1 to {RecordOutputs.MaxSubjects} items.");
        RuleForEach(c => c.HandOffs).Must(h => h is not null && h.ItemId != Guid.Empty && h.EventId != Guid.Empty)
            .WithMessage("Name the item and its checkout or hand-over event.");
        RuleFor(c => c.HandOffs).Must(h => h.Select(x => x.ItemId).Distinct().Count() == h.Count)
            .When(c => c.HandOffs is not null && c.HandOffs.All(h => h is not null))
            .WithMessage("Name each item once: one receipt covers one hand-off.");
    }
}

/// <summary>What the evidence prints share: the permission besides <c>records.print</c>, its scope over items, the reports that may be named.</summary>
internal static class EvidencePrintRules
{
    /// <summary>
    /// Refuses unless the user holds one of <paramref name="permissions"/>: as the module's when the agency switched evidence off, since
    /// <c>records.print</c>, which the pipeline checked, is not the module's.
    /// </summary>
    public static void RequireAny(ICurrentUserContext user, IAgencyModules modules, Guid agencyId, string what, params string[] permissions)
    {
        if (!permissions.Any(user.HasPermission))
            throw PermissionRefusal.For(modules, agencyId, permissions[0], $"Printing {what} needs {string.Join(" or ", permissions)}.");
    }

    /// <summary>
    /// How each item's report is named, for the items whose report the caller may see (<see cref="EvidenceItemViews.VisibleReportsAsync"/>):
    /// "Incident 26-000123, item 2". An item whose report they may not see has no entry, and is printed without one.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> ReportsAsync(
        IApplicationDbContext db, IReadOnlyCollection<EvidenceItem> items, CancellationToken cancellationToken)
    {
        var numbers = await ReportNumbersAsync(db, items.Select(i => (i.OwnerType, i.OwnerId)).Distinct().ToList(), cancellationToken);
        return items.Where(i => numbers.ContainsKey(i.OwnerId)).ToDictionary(i => i.Id, i => $"{numbers[i.OwnerId]}, item {i.ReportItemNumber}");
    }

    /// <summary>How each of <paramref name="reports"/> that the caller may see is named, by its id: "Incident 26-000123". One they may not see has no entry.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> ReportNumbersAsync(
        IApplicationDbContext db, IReadOnlyCollection<(string OwnerType, Guid OwnerId)> reports, CancellationToken cancellationToken)
    {
        var visible = await EvidenceItemViews.VisibleReportsAsync(db, reports, cancellationToken);
        var numbers = new Dictionary<Guid, string>();
        foreach (var kind in reports.Where(r => visible.Contains(r.OwnerId)).GroupBy(r => r.OwnerType))
        {
            var ids = kind.Select(r => r.OwnerId).Distinct().ToList();
            var found = kind.Key switch
            {
                InvolvementOwnerTypes.Incident => await db.Incidents.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Number = x.IncidentNum, x.RecordNumber }).ToListAsync(cancellationToken),
                InvolvementOwnerTypes.Arrest => await db.Arrests.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Number = x.ArrestNum, x.RecordNumber }).ToListAsync(cancellationToken),
                InvolvementOwnerTypes.Citation => await db.Citations.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Number = x.CitationNum, x.RecordNumber }).ToListAsync(cancellationToken),
                _ => [],
            };
            foreach (var report in found)
                numbers[report.Id] = $"{kind.Key} {(string.IsNullOrWhiteSpace(report.Number) ? $"#{report.RecordNumber}" : report.Number)}";
        }
        return numbers;
    }

    /// <summary>The reports a print names (<paramref name="reports"/>, by item), for its audit row, as an item's view names the report it shows.</summary>
    public static IEnumerable<AuditSubject> ReportsNamed(IEnumerable<EvidenceItem> items, IReadOnlyDictionary<Guid, string> reports) =>
        items.Where(i => reports.ContainsKey(i.Id)).Select(i => AuditSubject.ById(AuditSubjects.FromOwnerType(i.OwnerType), i.OwnerId)).Distinct();

    /// <summary>
    /// The agency's words for its evidence codes and for those of what an item is, by picklist and code, as the paper says them ("Crime laboratory", not
    /// "CrimeLaboratory"): those switched off since as well, and a code no longer on the list as itself.
    /// </summary>
    public static async Task<Func<string, string, string>> WordsAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        string[] types =
        [
            PicklistTypes.EvidenceCategory, PicklistTypes.EvidencePackaging, PicklistTypes.EvidenceExternalParty, PicklistTypes.EvidenceCheckoutPurpose,
            PicklistTypes.EvidenceDestructionMethod, PicklistTypes.ArticleType, PicklistTypes.GunType, PicklistTypes.GunMake,
        ];
        var labels = (await db.PicklistItems.AsNoTracking().Where(p => p.AgencyId == agencyId && types.Contains(p.PicklistType))
                .Select(p => new { p.PicklistType, p.Value, p.Label, p.IsActive }).ToListAsync(cancellationToken))
            .ToLookup(p => (p.PicklistType, p.Value));
        return (type, code) => labels[(type, code)].OrderByDescending(p => p.IsActive).FirstOrDefault()?.Label is { Length: > 0 } label ? label : code;
    }

    /// <summary>
    /// The pseudonyms a print about <paramref name="items"/> names victims by, to everyone (1.27): those in force on the items' reports, whatever the
    /// agency's screens show, and those that protect anyone the items were, or were to be, given back to (<paramref name="recipients"/>). One of
    /// these on another incident is found as the name print finds it: only where the agency's screens show pseudonyms.
    /// </summary>
    public static Task<PseudonymSubstitution> PseudonymsAsync(IApplicationDbContext db, ICurrentUserContext user,
        IEnumerable<EvidenceItem> items, IEnumerable<Guid> recipients, CancellationToken cancellationToken) =>
        PseudonymsAsync(db, user, items.Select(i => (i.OwnerType, i.OwnerId)), recipients, cancellationToken);

    /// <summary>The same, for a print whose typed words come from <paramref name="reports"/>.</summary>
    public static async Task<PseudonymSubstitution> PseudonymsAsync(IApplicationDbContext db, ICurrentUserContext user,
        IEnumerable<(string OwnerType, Guid OwnerId)> reports, IEnumerable<Guid> recipients, CancellationToken cancellationToken)
    {
        var incidents = new List<Guid?>();
        var named = recipients.Distinct().ToList();
        var all = reports.Distinct().ToList();
        foreach (var (ownerType, ownerId) in all)
            incidents.AddRange(await ScreenPseudonyms.IncidentsOfAsync(db, ownerType, ownerId, cancellationToken));
        // A citation's screens show the true name, so it has none there; what is printed of one goes through the incidents it is linked to, as its own print does.
        incidents.AddRange((await PrintPseudonyms.IncidentsOfCitationsAsync(db,
            all.Where(r => r.OwnerType == InvolvementOwnerTypes.Citation).Select(r => r.OwnerId), cancellationToken)).Values.SelectMany(of => of).Cast<Guid?>());
        foreach (var nameId in named)
            incidents.AddRange((await ScreenPseudonyms.IncidentsProtectingNameAsync(db, user, nameId, cancellationToken)).Cast<Guid?>());
        return (await PrintPseudonyms.LoadAsync(db, incidents, cancellationToken, named.Cast<Guid?>())).For(incidents);
    }

    /// <summary>What a paper that <see cref="VictimVehiclesAsync"/> withholds a vehicle's numbers from says of it.</summary>
    public const string VictimVehicleNotIncluded = "The VIN and other numbers of a vehicle that leads back to a victim named by a pseudonym";

    /// <summary>
    /// Those of <paramref name="items"/> that are a vehicle that leads back to a victim under <paramref name="pseudonyms"/> (the owner's ruling of 23
    /// December 2026): their numbers are printed for nobody, as the victim's name is not.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> VictimVehiclesAsync(
        IApplicationDbContext db, IReadOnlyCollection<EvidenceItem> items, PseudonymSubstitution pseudonyms, CancellationToken cancellationToken)
    {
        if (pseudonyms.IsNothing || items.Count == 0)
            return new HashSet<Guid>();
        var vehicleOf = await VictimVehicles.OfPropertyAsync(db, items.Select(i => i.PropertyItemId).Distinct().ToList(), cancellationToken);
        return items.Where(i => pseudonyms.IsVictimVehicle(vehicleOf.GetValueOrDefault(i.PropertyItemId), vin: i.IntakeCopy.SerialNumberAsMarked))
            .Select(i => i.Id).ToHashSet();
    }

    /// <summary>Everyone any version of the terms of <paramref name="requests"/> named, by the record they have now: what was typed may be of one before.</summary>
    public static async Task<IReadOnlyList<Guid>> EverNamedAsync(
        IApplicationDbContext db, Guid jurisdictionId, IEnumerable<EvidenceDispositionRequest> requests, CancellationToken cancellationToken) =>
        (await EvidenceRecipients.SurvivorsAsync(db, jurisdictionId,
            requests.SelectMany(r => r.TermsVersions.Select(t => t.RecipientNameId).Append(r.RecipientNameId)).OfType<Guid>().Distinct().ToList(), cancellationToken))
        .Values.Distinct().ToList();

    /// <summary>
    /// <paramref name="requests"/> without the changes that were only about an order of the court order register, which a paper that leaves the agency
    /// tells nobody of: a change that shows nothing changed would tell its reader that there may be one. The terms such a change left as they were
    /// are said as they were first set, by whoever set them, a recipient's name as it was then included.
    /// </summary>
    /// <param name="stored">The same requests with every version of their terms, read after them.</param>
    public static async Task<IReadOnlyList<EvidenceDispositionDto>> WithoutOrderChangesAsync(IApplicationDbContext db, Guid jurisdictionId,
        IReadOnlyList<EvidenceDispositionDto> requests, IReadOnlyCollection<EvidenceDispositionRequest> stored, CancellationToken cancellationToken)
    {
        // A recipient's record that was merged since is the same person: the version set after the merge names the record they have now.
        var survivors = await EvidenceRecipients.SurvivorsAsync(db, jurisdictionId,
            stored.SelectMany(r => r.TermsVersions).Select(t => t.RecipientNameId).OfType<Guid>().Distinct().ToList(), cancellationToken);
        return requests.Select(request =>
        {
            var versions = stored.Single(r => r.Id == request.Id).TermsVersions.ToDictionary(t => t.Version, t => t.Terms);
            var told = new List<EvidenceDispositionTermsDto>();
            // Each is compared with the one just before it, told or not: an order named and then taken off again is two changes about an order.
            EvidenceDispositionTerms? before = null;
            foreach (var terms in request.EarlierTerms.Append(request.Terms).OrderBy(t => t.Version))
            {
                var after = versions[terms.Version];
                if (before is null || !IsOnlyAboutAnOrder(before, after))
                    told.Add(terms);
                before = after;
            }
            // Newest first, as the request gives them.
            told.Reverse();
            return request with { Terms = told[0], EarlierTerms = told[1..] };
        }).ToList();

        bool IsOnlyAboutAnOrder(EvidenceDispositionTerms before, EvidenceDispositionTerms after) =>
            (before.CourtOrderId, before.OrderDirectsDisposition) != (after.CourtOrderId, after.OrderDirectsDisposition) && Rest(before) == Rest(after);
        EvidenceDispositionTerms Rest(EvidenceDispositionTerms terms) => terms with
        {
            CourtOrderId = null, OrderDirectsDisposition = false, RecipientNameId = terms.RecipientNameId is { } id ? survivors[id] : null,
        };
    }

    /// <summary>An agency user as the paper names them: their name and their badge or staff number.</summary>
    public static string Person(EvidencePerson person) => Named(person.Name, person.Number);

    /// <summary>A name with the number beside it, on one line.</summary>
    public static string Named(string name, string? number) => OneLine(number is null ? name : $"{name} ({number})");

    /// <summary>What was counted or weighed: an amount of money, or a gross weight with its unit.</summary>
    public static string? Measured(EvidencePackage package) =>
        package.CurrencyAmount is { } amount ? amount.ToString("$#,##0.00", CultureInfo.InvariantCulture)
        : package.GrossWeight is { } weight ? $"{weight.ToString("0.###", CultureInfo.InvariantCulture)} {package.WeightUnit}"
        : null;

    /// <summary>The kind of identification whoever took an item back showed.</summary>
    public static string Shown(EvidenceIdentification? identification) => identification switch
    {
        EvidenceIdentification.DriverLicense => "Driver license",
        EvidenceIdentification.StateIdentificationCard => "State identification card",
        EvidenceIdentification.Passport => "Passport",
        EvidenceIdentification.MilitaryIdentification => "Military identification",
        EvidenceIdentification.TribalIdentification => "Tribal identification",
        EvidenceIdentification.ForeignIdentification => "Foreign government identification",
        _ => "Other photo identification",
    };

    /// <summary>
    /// Refuses the items beyond the scope at which the caller may print (<c>records.print</c> may be held for some records only,
    /// roadmap 1.3 PR 5); <paramref name="exempt"/> are those they may print whatever the scope.
    /// </summary>
    public static async Task EnsurePrintScopeAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Guid> itemIds, IReadOnlySet<Guid> exempt, CancellationToken cancellationToken)
    {
        if (SystemAccess.IsActive || db.Access.ScopeFor(Permissions.RecordsPrint) == PermissionScope.Agency)
            return;
        var ids = itemIds.Where(id => !exempt.Contains(id)).ToList();
        if (ids.Count == 0)
            return;
        var covered = await EvidenceItemRules.VisibleOrTagOnly(db, agencyId).WhereScopeCovers(db.Access, Permissions.RecordsPrint)
            .CountAsync(i => ids.Contains(i.Id), cancellationToken);
        if (covered != ids.Count)
            throw new EvidencePrintScopeException(itemIds);
    }

    /// <summary>
    /// A typed text on one line, as a label or a signed paper says it: a line break or another control character in it reads as a
    /// space, and an invisible or direction-changing one is left out, so nobody's name writes a line of its own on a receipt.
    /// </summary>
    public static string OneLine(string text)
    {
        var line = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator:
                    line.Append(' ');
                    break;
                case UnicodeCategory.Format:
                    break;
                default:
                    line.Append(rune.ToString());
                    break;
            }
        }
        return string.Join(' ', line.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

/// <summary>
/// The items are the caller's to see, but not every one is within the scope at which they may print. The refusal's audit row names
/// them, however the request did: labels are asked for by tag as well, which the row does not hold.
/// </summary>
public sealed class EvidencePrintScopeException(IReadOnlyCollection<Guid> itemIds)
    : UnauthorizedAccessException($"Your {Permissions.RecordsPrint} reaches only some records, and not every one of these items."), IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.EvidenceItem, itemIds);
}

public sealed class PrintEvidenceLabelsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<PrintEvidenceLabelsCommand, EvidenceLabelPrint>
{
    public async Task<EvidenceLabelPrint> Handle(PrintEvidenceLabelsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        EvidencePrintRules.RequireAny(currentUser, modules, agencyId, "evidence labels", Permissions.EvidenceIntake, Permissions.EvidenceCustody);

        var ids = request.ItemIds ?? [];
        var tags = (request.Tags ?? []).Select(t => EvidenceTags.NormalizePrePrinted(t)!).ToList();
        var found = await EvidenceItemRules.VisibleOrTagOnly(db, agencyId).AsNoTracking()
            .Where(i => ids.Contains(i.Id) || tags.Contains(i.TagNumber))
            .ToListAsync(cancellationToken);
        // In the order named, an item named twice once: one label an item.
        var items = ids.Select(id => found.FirstOrDefault(i => i.Id == id))
            .Concat(tags.Select(tag => found.FirstOrDefault(i => i.TagNumber == tag)))
            .Select(i => i ?? throw new InvalidOperationException(EvidenceItemRules.NotFoundMessage))
            .Distinct()
            .ToList();
        var itemIds = items.Select(i => i.Id).ToList();
        await EvidencePrintRules.EnsurePrintScopeAsync(db, agencyId, itemIds, new HashSet<Guid>(), cancellationToken);
        // The label stays on the bag for everybody in the property room to read, whoever printed it.
        var tagOnly = await EvidenceItemRules.TagOnlyOnPaperAsync(db, agencyId, itemIds, cancellationToken);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var reports = await EvidencePrintRules.ReportsAsync(db, items.Where(i => !tagOnly.Contains(i.Id)).ToList(), cancellationToken);
        var words = await EvidencePrintRules.WordsAsync(db, agencyId, cancellationToken);
        // When the item was taken in, as its first event says: the item keeps the server's time of recording it, which is later when
        // the intake was entered late (D8).
        var takenIn = await db.EvidenceCustodyEvents.AsNoTracking()
            .Where(e => e.AgencyId == agencyId && itemIds.Contains(e.EvidenceItemId) && e.Kind == EvidenceCustodyKind.Submitted)
            .ToDictionaryAsync(e => e.EvidenceItemId, e => e.OccurredAtUtc, cancellationToken);
        var labels = items.Select(i => new EvidenceLabel(printer.Settings.HeaderText, i.TagNumber, i.TagNumber, tagOnly.Contains(i.Id) ? [] :
        [
            .. reports.TryGetValue(i.Id, out var report) ? [report] : Array.Empty<string>(),
            words(PicklistTypes.EvidenceCategory, i.CategoryCode),
            $"Taken in {printer.AgencyDate(takenIn[i.Id])}",
        ])).ToList();

        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrintOfSeveral(reservation, RecordOutputs.EvidenceLabels, RecordOutputs.Pdf, AuditSubjects.EvidenceItem, itemIds,
            itemIds.Select(id => (RecordOutputSubject.EvidenceItem, id)).ToList());
        await db.SaveChangesAsync(cancellationToken);
        return EvidenceLabelPrints.Of(settings, reservation, "Evidence-labels", labels,
            itemIds.Select(id => AuditSubject.ById(AuditSubjects.EvidenceItem, id)).Concat(EvidencePrintRules.ReportsNamed(items, reports)));
    }
}

public sealed class PrintEvidenceLocationLabelsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<PrintEvidenceLocationLabelsCommand, EvidenceLabelPrint>
{
    public async Task<EvidenceLabelPrint> Handle(PrintEvidenceLocationLabelsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceLocationRules.RequireAgency(tenant);
        EvidencePrintRules.RequireAny(currentUser, modules, agencyId, "storage location labels", Permissions.EvidenceManage);

        // The number first: its save commits whatever the context tracks, and the locations are read to write their tokens.
        var log = new RecordOutputLog(db, tenant, timeZones);
        var ids = request.LocationIds.Distinct().ToList();
        if (await db.EvidenceStorageLocations.CountAsync(l => l.AgencyId == agencyId && ids.Contains(l.Id), cancellationToken) != ids.Count)
            throw new InvalidOperationException("Evidence location record not found.");
        var reservation = await log.ReserveAsync(cancellationToken);

        var found = await db.EvidenceStorageLocations.Where(l => l.AgencyId == agencyId && ids.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, cancellationToken);
        var locations = ids.Select(id => found[id]).ToList();
        if (locations.FirstOrDefault(l => !l.IsActive) is { } inactive)
            throw new DomainException("evidence-location.inactive", $"The location {inactive.Code} is no longer in use. Reactivate it to print its label.");
        // A printed code is never changed: a change of it saved at this moment makes this save conflict, or this makes that one.
        foreach (var location in locations)
            db.TouchConcurrencyToken(location);
        log.AddPrintOfSeveral(reservation, RecordOutputs.EvidenceLocationLabels, RecordOutputs.Pdf, AuditSubjects.EvidenceLocation, ids,
            ids.Select(id => (RecordOutputSubject.EvidenceLocation, id)).ToList());
        await EvidenceLocationRules.SaveAsync(db, cancellationToken);

        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return EvidenceLabelPrints.Of(settings, reservation, "Location-labels",
            locations.Select(l => new EvidenceLabel(null, l.Code, l.LabelBarcode, [EvidencePrintRules.OneLine(l.Name)])).ToList(),
            ids.Select(id => AuditSubject.ById(AuditSubjects.EvidenceLocation, id)));
    }
}

internal static class EvidenceLabelPrints
{
    public static EvidenceLabelPrint Of(AgencySettings settings, RecordOutputLog.Reservation reservation, string name,
        IReadOnlyList<EvidenceLabel> labels, IEnumerable<AuditSubject> subjects) => new(
        reservation.DisplayNumber,
        EvidenceLabelSizes.FromSetting(settings.Effective(ConfigurationKeys.EvidenceLabelSize)),
        EvidenceBarcodeSymbologies.FromSetting(settings.Effective(ConfigurationKeys.EvidenceBarcodeSymbology)),
        $"{name}-{reservation.DisplayNumber}.pdf", labels, subjects.ToList());
}

public sealed class PrintEvidenceReceiptHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<PrintEvidenceReceiptCommand, RecordReport>
{
    public async Task<RecordReport> Handle(PrintEvidenceReceiptCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        EvidencePrintRules.RequireAny(currentUser, modules, agencyId, "an evidence receipt", Permissions.EvidenceRead);
        var me = tenant.GetUserId();

        // The items the caller sees, and those whose hand-off, one of these events, they recorded themselves: an officer who gave an
        // item to an outside party holds it no more, and their own scope would lose it just when its receipt is signed. The report's
        // restrictions hold for both (D24).
        var itemIds = request.HandOffs.Select(h => h.ItemId).ToList();
        var eventIds = request.HandOffs.Select(h => h.EventId).ToList();
        var given = await db.EvidenceItems.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && itemIds.Contains(i.Id) && db.EvidenceCustodyEvents.Any(e => e.AgencyId == agencyId
                && e.EvidenceItemId == i.Id && eventIds.Contains(e.Id) && e.RecordedByUserId == me
                && (e.Kind == EvidenceCustodyKind.CheckedOut || e.Kind == EvidenceCustodyKind.HandedOver || e.Kind == EvidenceCustodyKind.ReleasedToOwner)))
            .WhereEvidenceReportAllows(db.Access, i => i.OwnerId)
            .ToListAsync(cancellationToken);
        var gave = given.Select(i => i.Id).ToHashSet();
        var seen = await EvidenceItemRules.Visible(db, agencyId).AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToListAsync(cancellationToken);
        var items = given.Concat(seen).DistinctBy(i => i.Id).ToDictionary(i => i.Id);
        if (items.Count != itemIds.Count)
            throw await EvidenceItemRules.NotFoundAsync(db, agencyId, itemIds, cancellationToken);
        await EvidencePrintRules.EnsurePrintScopeAsync(db, agencyId, itemIds, gave, cancellationToken);
        // A receipt is handed to its receiver: not made of an item from a report a court sealed (3.3 B9).
        await SealedMarking.RefuseOutwardAsync(db, items.Values.Select(i => i.OwnerId).Distinct().ToList(), cancellationToken);
        if (!currentUser.HasPermission(Permissions.EvidenceCustody) && items.Values.Any(i => i.HolderUserId != me && !gave.Contains(i.Id)))
            throw new UnauthorizedAccessException(
                $"A receipt is printed by a holder of {Permissions.EvidenceCustody}, or by the person who has the item or handed it over.");

        var chains = (await db.EvidenceCustodyEvents.AsNoTracking().Where(e => e.AgencyId == agencyId && itemIds.Contains(e.EvidenceItemId))
            .ToListAsync(cancellationToken)).ToLookup(e => e.EvidenceItemId);
        var handOffs = request.HandOffs.Select(h => (Item: items[h.ItemId], HandOff: EvidenceHandOff.Read(chains[h.ItemId].ToList(), h.EventId))).ToList();
        var handOff = handOffs[0].HandOff;
        if (handOffs.Any(h => !h.HandOff.IsOneActWith(handOff)))
            throw new DomainException("evidence.receipt.several", 
                "One receipt covers items handed over together, to one receiver, for one purpose and due date. Print these separately.");

        var returned = handOff.Event.Kind == EvidenceCustodyKind.ReleasedToOwner ? await ReturnedAsync(agencyId, handOff.Event, items.Values, cancellationToken) : null;

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);
        // Marked as the other prints mark a juvenile (1.7), by the recipient's age the day they were given it back.
        var toJuvenile = returned is not null && Printing.Export.ExportContext.WasJuvenile([returned.RecipientBorn],
            [AgencyTimeZone.ToAgencyTime(DateTime.SpecifyKind(handOff.Event.OccurredAtUtc, DateTimeKind.Utc), printer.Zone)], printer.AdultCriminalAge);
        var reports = await EvidencePrintRules.ReportsAsync(db, items.Values, cancellationToken);
        var words = await EvidencePrintRules.WordsAsync(db, agencyId, cancellationToken);

        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrintOfSeveral(reservation, RecordOutputs.EvidenceReceipt, RecordOutputs.Pdf, AuditSubjects.EvidenceItem, itemIds,
            eventIds.Select(id => (RecordOutputSubject.EvidenceCustodyEvent, id)).ToList());
        await db.SaveChangesAsync(cancellationToken);

        return new RecordReport(
            await printer.HeaderAsync(reservation, recipient: null, containsJuvenile: toJuvenile, cancellationToken),
            returned is null ? "Evidence hand-off receipt" : "Evidence return receipt",
            handOffs.Count == 1 ? $"Evidence {handOffs[0].Item.TagNumber}" : $"{handOffs.Count} evidence items",
            Watermark: null,
            Sections(printer, handOff, returned, toJuvenile, returned?.Pseudonyms is { } pseudonyms ? await printer.PseudonymNoteAsync(pseudonyms, cancellationToken) : null,
                handOffs.OrderBy(h => h.Item.TagNumber, StringComparer.Ordinal).ToList(), reports, words),
            NotIncluded: [])
        {
            AlsoNames = EvidencePrintRules.ReportsNamed(items.Values, reports).ToList(),
        };
    }

    /// <summary>A return as its receipt says it: whom it went back to, who took it for them, and the order it was made on.</summary>
    /// <param name="RecipientBorn">Their date of birth, which only marks the page as a juvenile's; null for an organization.</param>
    /// <param name="Pseudonyms">The pseudonyms in force that the receipt names a victim by one of; null where it says everything as it was typed.</param>
    private sealed record Return(
        string Recipient, string? TakenBy, string? Order, string? Condition, DateTime? RecipientBorn, PseudonymSubstitution? Pseudonyms = null);

    /// <summary>
    /// What the request says of a return, on the terms it was carried out on. A victim with a pseudonym on a report of the items, or whom the
    /// name index's screens show by one, is printed by it to everyone, whatever the agency's screens show, as on every print (1.27): the receipt
    /// names the report beside them. Whoever took it for them is then not named, and what was typed of the order says it neither. Nor does what was
    /// typed name such a victim the request gave the items back to before it was changed. Of anyone else the caller may not see in the name index,
    /// the recipient or one before, they print no receipt; nor of a request with an item from a report sealed to them (1.20), whose order,
    /// condition and taker may be that item's too.
    /// </summary>
    private async Task<Return> ReturnedAsync(
        Guid agencyId, EvidenceCustodyEvent release, IReadOnlyCollection<EvidenceItem> items, CancellationToken cancellationToken)
    {
        var request = await db.EvidenceDispositionRequests.AsNoTracking().Include(r => r.TermsVersions)
            .SingleAsync(r => r.AgencyId == agencyId && r.Id == release.DispositionRequestId, cancellationToken);
        var terms = request.TermsInForce;
        var order = request.Terms.NamesAnOrder ? EvidencePrintRules.OneLine($"{terms.OrderCourt}, {terms.OrderNumber}") : null;
        var condition = terms.OrderCondition is { } text ? EvidencePrintRules.OneLine(text) : null;
        var everNamed = await EvidencePrintRules.EverNamedAsync(db, request.JurisdictionId, [request], cancellationToken);
        var pseudonyms = await EvidencePrintRules.PseudonymsAsync(db, currentUser, items, everNamed, cancellationToken);
        var taker = release.ReceivedByName is { } name ? EvidencePrintRules.OneLine(name) : null;
        var (orderSaid, conditionSaid, takerSaid) = (pseudonyms.Text(order), pseudonyms.Text(condition), pseudonyms.Text(taker));
        if ((await EvidenceRecipients.WithSealedItemAsync(db, agencyId, [request.Id], cancellationToken)).Count > 0
            || (await EvidenceRecipients.UnseenAsync(db, currentUser, request.JurisdictionId, everNamed, cancellationToken)).Any(id => pseudonyms.VictimNamedBy(id) is null))
            throw new DomainException(EvidenceDispositionAccess.UnseenCode, EvidenceDispositionAccess.UnseenMessage);
        DateTime? born = null;
        if (request.RecipientNameId is { } recipientId)
        {
            born = await db.Names.AsNoTracking().ReadToDecide(db.Access).Where(n => n.Id == recipientId).Select(n => n.DateOfBirth).FirstOrDefaultAsync(cancellationToken);
            if (pseudonyms.VictimOf(recipientId, release.RecipientName, born) is { } victim)
                return new Return(victim.NameCell, null, orderSaid, conditionSaid, born, pseudonyms);
        }
        return new Return(EvidencePrintRules.OneLine(release.RecipientName!), takerSaid, orderSaid, conditionSaid, born,
            (orderSaid, conditionSaid, takerSaid) == (order, condition, taker) ? null : pseudonyms);
    }

    private static IReadOnlyList<ReportSection> Sections(ReportPrinter printer, EvidenceHandOff handOff, Return? returned, bool toJuvenile, ReportNote? pseudonymNote,
        IReadOnlyList<(EvidenceItem Item, EvidenceHandOff HandOff)> items, IReadOnlyDictionary<Guid, string> reports, Func<string, string, string> words)
    {
        var giver = EvidencePrintRules.Person(handOff.GivenBy);
        var (receiver, organisation) = returned is not null
            ? (returned.TakenBy ?? returned.Recipient, returned.TakenBy is null ? null : $"for {returned.Recipient}")
            : handOff.To!.Party is { } party
                ? (EvidencePrintRules.Named(party.PersonName, party.PersonNumber), words(PicklistTypes.EvidenceExternalParty, party.PartyCode))
                : (EvidencePrintRules.Person(handOff.To.User!), printer.Settings.HeaderText);
        var late = handOff.Event.IsLateEntry ? $" (entered late, {printer.Time(handOff.Event.RecordedAtUtc)})" : "";

        return
        [
            new("hand-off", returned is null ? "Hand-off" : "Return",
            [
                returned is not null ? new ReportFields(
                [
                    new("Returned", printer.Time(handOff.Event.OccurredAtUtc) + late),
                    new("Items", items.Count.ToString(CultureInfo.InvariantCulture)),
                    new("From", $"{giver}, {printer.Settings.HeaderText}"),
                    new("Returned to", returned.Recipient + (toJuvenile ? " (JUVENILE)" : "")),
                    new("Taken by", returned.TakenBy),
                    new("Identification shown", EvidencePrintRules.Shown(handOff.Event.IdentificationSeen)),
                    new("Court order", returned.Order),
                    new("Condition of the order", returned.Condition),
                ]) : new ReportFields(
                [
                    new("Handed over", printer.Time(handOff.Event.OccurredAtUtc) + late),
                    new("Items", items.Count.ToString(CultureInfo.InvariantCulture)),
                    // Who gave it, never the storage location it came from: the receipt leaves the building.
                    new("From", $"{giver}, {printer.Settings.HeaderText}"),
                    new("To", $"{receiver}, {organisation}"),
                    new("Purpose", handOff.PurposeCode is { } purpose ? words(PicklistTypes.EvidenceCheckoutPurpose, purpose) : null),
                    new("Due back", handOff.DueOn?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)),
                    new("Receiver's reference", handOff.ExternalReference is { } reference ? EvidencePrintRules.OneLine(reference) : null),
                ]),
                .. handOff.IsCorrected ? [new ReportNote("Printed as a later correction recorded it.")] : Array.Empty<ReportBlock>(),
                .. pseudonymNote is not null ? [pseudonymNote] : Array.Empty<ReportBlock>(),
            ]),
            new("items", "Items",
            [
                new ReportTable(["Tag", "Report", "Category", "Quantity", "Packaging", "Seal", "Amount or weight"],
                    items.Select(i => (IReadOnlyList<string?>)
                    [
                        i.Item.TagNumber,
                        reports.GetValueOrDefault(i.Item.Id),
                        words(PicklistTypes.EvidenceCategory, i.HandOff.Classification.CategoryCode),
                        i.HandOff.Package.Quantity.ToString(CultureInfo.InvariantCulture),
                        i.HandOff.Package.PackagingCode is { } packaging ? words(PicklistTypes.EvidencePackaging, packaging) : null,
                        i.HandOff.Package.SealNumber is { } seal ? EvidencePrintRules.OneLine(seal) : null,
                        EvidencePrintRules.Measured(i.HandOff.Package),
                    ]).ToList(),
                    Widths: [3, 3, 2.5f, 1.2f, 2, 2, 2]),
            ]),
            new("signatures", "Signatures",
            [
                new ReportSignatures(
                [
                    new("Released by", giver, printer.Settings.HeaderText),
                    new("Received by", receiver, organisation),
                ]),
            ]),
        ];
    }
}

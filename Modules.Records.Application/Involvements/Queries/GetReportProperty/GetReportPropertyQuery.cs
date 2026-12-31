using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Involvements.Queries.GetReportProperty;

/// <summary>
/// The property on a report, in item number then role order: the report's copy of each item and
/// what the report says about it (roadmap 1.10). Null when the report is not visible to the caller,
/// so another agency's report and a missing one look the same. Unlinked involvements are left out.
/// </summary>
[RequiresPermission(Permissions.PropertyRead)]
[Audited(AuditKind.View)]
public sealed record GetReportPropertyQuery(string OwnerType, Guid OwnerId) : IRequest<IReadOnlyList<ReportPropertyDto>?>, IAuditSubjectSource
{
    /// <summary>The record whose property is shown (roadmap 1.4); its type is in the request.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];

    /// <summary>
    /// The property as recorded, with no victim pseudonym honoured (roadmap 1.27): for the incident print, which
    /// substitutes pseudonyms itself. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}

/// <summary>One property item in one role on a report. The item is null only when it is withheld (<see cref="ItemWithheld"/>).</summary>
public sealed record ReportPropertyDto(
    Guid InvolvementId,
    Guid? PropertyItemId,
    long ItemRecordNumber,
    int ItemNumber,
    Guid RoleId,
    string RoleValue,
    string RoleLabel,
    string? NibrsLossType,
    int SequenceNumber,
    DateTime? InvolvedOn,
    string PropertyDescriptionCode,
    string PropertyDescriptionLabel,
    bool IsIdentifiable,
    string? ArticleTypeCode,
    string? Make,
    string? Model,
    string SerialNumberState,
    string? SerialNumberAsMarked,
    string? OwnerAppliedNumberAsMarked,
    string? Color,
    string? Description,
    string? GunMakeCode,
    string? Caliber,
    int? Quantity,
    long? Value,
    bool IsValueUnknown,
    Guid? ValueSourceId,
    Guid? LocationId,
    Guid? OwnerNameId,
    string? Remarks,
    IReadOnlyList<ReportPropertyDrugLineDto> DrugLines,
    DateTime? CopiedAtUtc,
    bool VehicleWithheld = false)
{
    /// <summary>
    /// The owner is a victim with a pseudonym in force on the report (roadmap 1.27): the pseudonym, shown beside the owner's
    /// name, or in its place for a caller who may not see it (<see cref="OwnerWithheld"/>).
    /// </summary>
    public string? OwnerPseudonym { get; init; }

    /// <summary>
    /// The caller may not see the owner's name (roadmap 1.27): <see cref="OwnerNameId"/> is null, and a save that sends
    /// none keeps the owner.
    /// </summary>
    public bool OwnerWithheld { get; init; }

    /// <summary>
    /// The item is a vehicle that leads back to a victim with a pseudonym on the report, whom the caller may not see (the owner's ruling of
    /// 23 December 2026): its own page names the vehicle, so <see cref="PropertyItemId"/> is null and <see cref="ItemRecordNumber"/> 0,
    /// and its serial (the VIN) and owner-applied number are left out. What it looks like stays.
    /// </summary>
    public bool ItemWithheld { get; init; }

    /// <summary>
    /// <see cref="Remarks"/> holds a pseudonym victim's name, phone, address or date of birth, replaced for a caller who may
    /// not see it; only a caller who may can change it (roadmap 1.27).
    /// </summary>
    public bool RemarksWithheld { get; init; }

    /// <summary>
    /// The version of the incident this entry was read with, null on an arrest's or a citation's (roadmap 1.27 follow-up):
    /// send it back as <c>expectedVersion</c> with the entry's save, which is refused (409 <c>concurrency</c>) once the
    /// incident has moved on, as it does when a victim's pseudonym is withdrawn (<c>IncidentEntryVersions</c>).
    /// </summary>
    public Guid? IncidentVersion { get; init; }

    /// <summary>
    /// For an item copied from a vehicle record, whose <see cref="Make"/> and <see cref="Color"/> are its codes: their words.
    /// Null for every other item, and for a caller who may not read the vehicle index.
    /// </summary>
    public ReportPropertyVehicleWordsDto? VehicleWords { get; init; }
}

/// <summary>
/// A vehicle's make and colour in words ("TOYOTA", "BLUE over WHITE"), as the report's vehicles label them; each null where
/// the record holds none or holds a code nothing names.
/// </summary>
public sealed record ReportPropertyVehicleWordsDto(string? Make, string? Color);

public sealed record ReportPropertyDrugLineDto(
    Guid DrugTypeId, string DrugTypeCode, decimal? Quantity, Guid MeasurementId, string MeasurementCode);

public sealed class GetReportPropertyHandler : IRequestHandler<GetReportPropertyQuery, IReadOnlyList<ReportPropertyDto>?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetReportPropertyHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<ReportPropertyDto>?> Handle(GetReportPropertyQuery request, CancellationToken cancellationToken)
    {
        // The same owner check as the report's persons, so a later permission on the owner type applies to both.
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken))
            return null;

        // The incident's version, read before the property and the pseudonyms screening it (roadmap 1.27 follow-up).
        var incidentVersion = await IncidentEntryVersions.ReadAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken);

        var involvements = await _dbContext.PropertyInvolvements
            .AsNoTracking()
            .Include(x => x.DrugLines)
            .Where(x => x.OwnerType == request.OwnerType && x.OwnerId == request.OwnerId)
            .ToListAsync(cancellationToken);

        // Roadmap 1.9 D24: a copy taken from a vehicle record holds the vehicle's VIN, owner-applied number, make and model,
        // which only a reader who may read the vehicle index is shown; the others see the serial as unknown and a flag.
        var canReadVehicles = _currentUser.HasPermission(Permissions.VehicleRead);

        // A deleted item's number is withheld from a reader who may not see deleted property items (D30), as a deleted
        // name's is from the report's persons; the report keeps its copy of what was described.
        var itemIds = involvements.Select(x => x.PropertyItemId).Distinct().ToList();
        var deletedItems = _dbContext.Access.CanSeeDeletedPropertyItems || itemIds.Count == 0
            ? []
            : (await _dbContext.PropertyItems.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(p => itemIds.Contains(p.Id) && p.IsDeleted)
                .Select(p => p.Id)
                .ToListAsync(cancellationToken)).ToHashSet();

        var roleIds = involvements.Select(x => x.RoleId).Distinct().ToList();
        var roles = await _dbContext.PicklistItems.AsNoTracking()
            .Where(p => roleIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => new { p.Value, p.Label }, cancellationToken);

        // A copy taken from a vehicle record holds codes: their words, by the lookup the report's vehicles use.
        var vehicleCodes = involvements.Select(x => x.Snapshot)
            .Where(c => c is { TakenFromVehicle: true } && canReadVehicles)
            .SelectMany(c => ColorCodes(c!.Color).Select(code => (PicklistTypes.VehicleColor, (string?)code))
                .Append((PicklistTypes.VehicleMake, c!.Make)));
        var label = await VehicleRules.LabelsAsync(_dbContext, _tenantProvider, vehicleCodes, cancellationToken);
        ReportPropertyVehicleWordsDto Words(string? make, string? color)
        {
            var colors = ColorCodes(color).Select(code => label(PicklistTypes.VehicleColor, code)).OfType<string>().ToList();
            // A vehicle with no colour leaves the item's own, typed in words: where a part is neither named nor shaped like a
            // code ("RED/WHITE"), the whole is kept as typed.
            var typed = ColorCodes(color).Any(code => label(PicklistTypes.VehicleColor, code) is null
                && !(code.Length == 3 && code.All(char.IsAsciiLetterUpper)));
            return new(label(PicklistTypes.VehicleMake, make), typed ? color : colors.Count == 0 ? null : string.Join(" over ", colors));
        }

        var rows = involvements
            .OrderBy(x => x.ItemNumber).ThenBy(x => roles.GetValueOrDefault(x.RoleId)?.Label).ThenBy(x => x.SequenceNumber)
            .Select(x =>
            {
                var role = roles.GetValueOrDefault(x.RoleId);
                var copy = x.Snapshot;
                var code = copy?.PropertyDescriptionCode ?? string.Empty;
                var withheld = copy?.TakenFromVehicle == true && !canReadVehicles;
                return new ReportPropertyDto(
                    x.Id, x.PropertyItemId, deletedItems.Contains(x.PropertyItemId) ? 0 : copy?.SourceRecordNumber ?? 0, x.ItemNumber,
                    x.RoleId, role?.Value ?? string.Empty, role?.Label ?? string.Empty,
                    PropertyInvolvementRoles.LossTypeOf(role?.Value), x.SequenceNumber, x.InvolvedOn,
                    code, NibrsCodes.PropertyDescription.MeaningOf(code) ?? code, copy?.IsIdentifiable ?? true,
                    copy?.ArticleTypeCode, withheld ? null : copy?.Make, withheld ? null : copy?.Model,
                    withheld ? PropertySerialStates.Unknown : copy?.SerialNumberState ?? PropertySerialStates.Unknown,
                    withheld ? null : copy?.SerialNumberAsMarked, withheld ? null : copy?.OwnerAppliedNumberAsMarked,
                    withheld ? null : copy?.Color, copy?.Description,
                    copy?.GunMakeCode, copy?.Caliber,
                    x.Quantity, x.Value, x.IsValueUnknown, x.ValueSourceId, x.LocationId, x.OwnerNameId, x.Remarks,
                    x.DrugLines.OrderBy(d => d.LineNumber)
                        .Select(d => new ReportPropertyDrugLineDto(d.DrugTypeId, d.DrugTypeCode, d.Quantity, d.MeasurementId, d.MeasurementCode))
                        .ToList(),
                    copy?.CopiedAtUtc,
                    withheld)
                {
                    IncidentVersion = incidentVersion,
                    VehicleWords = copy?.TakenFromVehicle == true && canReadVehicles ? Words(copy.Make, copy.Color) : null,
                };
            })
            .ToList();
        if (request.AsRecorded || rows.Count == 0)
            return rows;

        // Victim pseudonyms (roadmap 1.27): an owner who is a victim with one in force, and their details in the text.
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken);
        var screen = (await ScreenPseudonyms.LoadAsync(_dbContext, _currentUser, incidents, cancellationToken, asking: rows.Select(r => r.OwnerNameId))).For(incidents);
        if (screen.IsNothing)
            return rows;
        var vehicleOf = await VictimVehicles.OfPropertyAsync(_dbContext, itemIds, cancellationToken);
        var serialOf = involvements.ToDictionary(x => x.Id, x => x.Snapshot?.SerialNumberAsMarked);
        return rows.Select(r =>
        {
            var remarks = screen.Text(r.Remarks);
            var screened = r with
            {
                Description = screen.Text(r.Description),
                Remarks = remarks,
                RemarksWithheld = !string.Equals(remarks, r.Remarks, StringComparison.Ordinal),
            };
            if (screen.HidesVehicle(vehicleOf.GetValueOrDefault(r.PropertyItemId!.Value), vin: serialOf[r.InvolvementId]))
                screened = screened with
                {
                    ItemWithheld = true, PropertyItemId = null, ItemRecordNumber = 0,
                    SerialNumberState = PropertySerialStates.Unknown, SerialNumberAsMarked = null, OwnerAppliedNumberAsMarked = null,
                };
            if (screen.Person(r.OwnerNameId) is not { } owner)
                return screened;
            return owner.Hide
                ? screened with { OwnerNameId = null, OwnerPseudonym = owner.PseudonymShown, OwnerWithheld = true }
                : screened with { OwnerPseudonym = owner.PseudonymShown };
        }).ToList();
    }

    /// <summary>A vehicle copy's colour is one code, or two joined by a slash (two-tone, the first one first).</summary>
    private static string[] ColorCodes(string? color) => color?.Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
}

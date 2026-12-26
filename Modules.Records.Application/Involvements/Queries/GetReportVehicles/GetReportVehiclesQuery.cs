using Modules.Records.Application.Release.Pseudonyms;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Involvements.Queries.GetReportVehicles;

/// <summary>
/// The vehicles on an incident or arrest, in vehicle number then role order: the report's copy of each vehicle with the
/// plate seen, and what the report says about it (roadmap 1.9, D12). Null when the report is not visible to the caller,
/// so another agency's report and a missing one look the same; a screen or print without <see cref="Permissions.VehicleRead"/>
/// never asks, and leaves the vehicle section out. Unlinked involvements are left out.
/// <para>
/// D24: a stolen or recovered vehicle is property on the report naming the vehicle; those property entries are listed
/// beside, read-only, in <see cref="ReportVehiclesDto.PropertyVehicles"/>, only for a caller with
/// <see cref="Permissions.PropertyRead"/> (withheld, null, without it, never shown as none).
/// </para>
/// </summary>
[RequiresPermission(Permissions.VehicleRead)]
[Audited(AuditKind.View)]
public sealed record GetReportVehiclesQuery(string OwnerType, Guid OwnerId) : IRequest<ReportVehiclesDto?>, IAuditSubjectSource
{
    /// <summary>The record whose vehicles are shown (roadmap 1.4); its type is in the request.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];

    /// <summary>
    /// The vehicles as recorded, with no victim pseudonym honoured (roadmap 1.27): for a print, which substitutes pseudonyms
    /// itself. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}

/// <param name="Vehicles">The vehicle involvements.</param>
/// <param name="PropertyVehicles">Property on the report that names a vehicle (D24); null without the property read.</param>
public sealed record ReportVehiclesDto(
    IReadOnlyList<ReportVehicleDto> Vehicles,
    IReadOnlyList<ReportPropertyVehicleDto>? PropertyVehicles);

/// <summary>
/// One vehicle in one role on a report. The description and plate are the report's copy (codes, with the reader's labels);
/// <see cref="VehicleRecordNumber"/> is the index record's, 0 when the vehicle is no longer visible to the reader.
/// <see cref="VehicleId"/> is null only when the vehicle is withheld (<see cref="VehicleWithheld"/>).
/// </summary>
public sealed record ReportVehicleDto(
    Guid InvolvementId,
    Guid? VehicleId,
    long VehicleRecordNumber,
    int VehicleNumber,
    Guid RoleId,
    string RoleValue,
    string RoleLabel,
    int SequenceNumber,
    DateTime? InvolvedOn,
    string VinState,
    string? Vin,
    IReadOnlyList<string> VinWarnings,
    int? ModelYear,
    string? MakeCode,
    string? MakeLabel,
    string? ModelCode,
    string? Model,
    string? StyleCode,
    string? StyleLabel,
    string? PrimaryColorCode,
    string? PrimaryColorLabel,
    string? SecondaryColorCode,
    string? SecondaryColorLabel,
    string? VehicleTypeCode,
    string? VehicleTypeLabel,
    string? OwnerAppliedNumberAsMarked,
    string? Features,
    Guid? PlateId,
    string? PlateNumber,
    string? PlateStateCode,
    int? PlateExpiryYear,
    bool PlateIsNonExpiring,
    string? PlateTypeCode,
    Guid? DriverNameId,
    Guid? OwnerNameId,
    bool IsCommercial,
    bool CarriesHazardousMaterial,
    string? Damage,
    string? Remarks,
    DateTime? CopiedAtUtc)
{
    /// <summary>
    /// The driver is a victim with a pseudonym in force on the report's incident (roadmap 1.27): the pseudonym, beside the
    /// true name for a caller who may see it, or in its place (<see cref="DriverWithheld"/>).
    /// </summary>
    public string? DriverPseudonym { get; init; }

    /// <summary>
    /// The driver is shown only by <see cref="DriverPseudonym"/>: <see cref="DriverNameId"/> is withheld, and a save that
    /// sends none keeps the driver (one that names anyone is refused alike).
    /// </summary>
    public bool DriverWithheld { get; init; }

    /// <summary>As <see cref="DriverPseudonym"/>, for the owner.</summary>
    public string? OwnerPseudonym { get; init; }

    /// <summary>As <see cref="DriverWithheld"/>, for the owner.</summary>
    public bool OwnerWithheld { get; init; }

    /// <summary>
    /// The vehicle is one that leads back to a victim with a pseudonym in force on the report's incident, whom the caller may not see (the
    /// owner's ruling of 23 December 2026): its record, plate, VIN and owner-applied number are left out, since its own page names
    /// its owner. What it looks like stays. A save that sends no plate keeps the one recorded; one that names a plate is refused.
    /// </summary>
    public bool VehicleWithheld { get; init; }

    /// <summary>
    /// The damage or remarks name a victim with a pseudonym and were shown with their details replaced (roadmap 1.27). Only
    /// a user who may see them can change them; sent back as shown, they are kept as recorded.
    /// </summary>
    public bool TextWithheld { get; init; }

    /// <summary>
    /// The version of the incident this entry was read with, null on an arrest's or a citation's (roadmap 1.27 follow-up):
    /// send it back as <c>expectedVersion</c> with the entry's save, which is refused (409 <c>concurrency</c>) once the
    /// incident has moved on, as it does when a victim's pseudonym is withdrawn (<c>IncidentEntryVersions</c>).
    /// </summary>
    public Guid? IncidentVersion { get; init; }
}

/// <summary>
/// A property entry on the report whose item names a vehicle (D24): read-only here, changed through the property requests. The item
/// and the vehicle are null when the vehicle is withheld as <see cref="ReportVehicleDto.VehicleWithheld"/> says: the item's page names it.
/// </summary>
public sealed record ReportPropertyVehicleDto(
    Guid InvolvementId,
    Guid? PropertyItemId,
    Guid? VehicleId,
    int ItemNumber,
    Guid RoleId,
    string RoleValue,
    string RoleLabel,
    string? NibrsLossType,
    DateTime? InvolvedOn,
    long? Value,
    bool IsValueUnknown,
    bool VehicleWithheld = false);

public sealed class GetReportVehiclesHandler : IRequestHandler<GetReportVehiclesQuery, ReportVehiclesDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetReportVehiclesHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<ReportVehiclesDto?> Handle(GetReportVehiclesQuery request, CancellationToken cancellationToken)
    {
        // The same owner check as the report's persons and property, so a later permission on the owner type applies to all.
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken))
            return null;

        // The incident's version, read before the vehicles and the pseudonyms screening them (roadmap 1.27 follow-up).
        var incidentVersion = await IncidentEntryVersions.ReadAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken);

        var involvements = await _dbContext.VehicleInvolvements
            .AsNoTracking()
            .Where(x => x.OwnerType == request.OwnerType && x.OwnerId == request.OwnerId)
            .ToListAsync(cancellationToken);

        // The index record's number only for a vehicle the reader still sees through the filters.
        var vehicleIds = involvements.Select(x => x.VehicleId).Distinct().ToList();
        var visible = vehicleIds.Count == 0
            ? []
            : await _dbContext.Vehicles.AsNoTracking()
                .Where(v => vehicleIds.Contains(v.Id))
                .ToDictionaryAsync(v => v.Id, v => v.RecordNumber, cancellationToken);

        var roleIds = involvements.Select(x => x.RoleId).Distinct().ToList();
        var roles = await _dbContext.PicklistItems.AsNoTracking()
            .Where(p => roleIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => new { p.Value, p.Label }, cancellationToken);

        var copies = involvements.Select(x => x.Snapshot).Where(c => c is not null).ToList();
        var label = await VehicleRules.LabelsAsync(_dbContext, _tenantProvider,
            copies.SelectMany(c => new (string, string?)[]
            {
                (PicklistTypes.VehicleMake, c!.MakeCode), (PicklistTypes.VehicleStyle, c.StyleCode),
                (PicklistTypes.VehicleColor, c.PrimaryColorCode), (PicklistTypes.VehicleColor, c.SecondaryColorCode),
                (PicklistTypes.VehicleType, c.VehicleTypeCode),
            }),
            cancellationToken);

        var vehicles = involvements
            .OrderBy(x => x.VehicleNumber).ThenBy(x => roles.GetValueOrDefault(x.RoleId)?.Label).ThenBy(x => x.SequenceNumber)
            .Select(x =>
            {
                var role = roles.GetValueOrDefault(x.RoleId);
                var c = x.Snapshot;
                return new ReportVehicleDto(
                    x.Id, x.VehicleId, visible.GetValueOrDefault(x.VehicleId), x.VehicleNumber,
                    x.RoleId, role?.Value ?? string.Empty, role?.Label ?? string.Empty, x.SequenceNumber, x.InvolvedOn,
                    c?.VinState ?? VehicleVinStates.Unknown, c?.Vin,
                    string.IsNullOrEmpty(c?.VinWarnings) ? [] : c.VinWarnings.Split(','),
                    c?.ModelYear,
                    c?.MakeCode, label(PicklistTypes.VehicleMake, c?.MakeCode),
                    c?.ModelCode, c?.Model,
                    c?.StyleCode, label(PicklistTypes.VehicleStyle, c?.StyleCode),
                    c?.PrimaryColorCode, label(PicklistTypes.VehicleColor, c?.PrimaryColorCode),
                    c?.SecondaryColorCode, label(PicklistTypes.VehicleColor, c?.SecondaryColorCode),
                    c?.VehicleTypeCode, label(PicklistTypes.VehicleType, c?.VehicleTypeCode),
                    c?.OwnerAppliedNumberAsMarked, c?.Features,
                    x.PlateId, c?.PlateNumber, c?.PlateStateCode, c?.PlateExpiryYear, c?.PlateIsNonExpiring ?? false, c?.PlateTypeCode,
                    x.DriverNameId, x.OwnerNameId, x.IsCommercial, x.CarriesHazardousMaterial, x.Damage, x.Remarks,
                    c?.CopiedAtUtc)
                {
                    IncidentVersion = incidentVersion,
                };
            })
            .ToList();

        var property = await PropertyVehiclesAsync(request, cancellationToken);
        var asRecorded = new ReportVehiclesDto(vehicles, property?.Select(p => p.Row).ToList());
        if (request.AsRecorded || (vehicles.Count == 0 && property is null or { Count: 0 }))
            return asRecorded;
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken);
        var screen = (await ScreenPseudonyms.LoadAsync(_dbContext, _currentUser, incidents, cancellationToken,
            asking: vehicles.SelectMany(v => new[] { v.DriverNameId, v.OwnerNameId }))).For(incidents);
        return screen.IsNothing
            ? asRecorded
            : new ReportVehiclesDto(vehicles.Select(v => Screened(screen, v)).ToList(), property?.Select(p => Screened(screen, p.Row, p.Serial)).ToList());
    }

    /// <summary>
    /// Victim pseudonyms (roadmap 1.27): a driver or owner who is a victim with one in force on the report's incident is
    /// shown by the pseudonym, with no id that leads to their name record, to a caller who may not see the name; their
    /// details in the damage and remarks are replaced; and a vehicle that leads back to them is not identified.
    /// </summary>
    private static ReportVehicleDto Screened(ScreenSubstitution screen, ReportVehicleDto v)
    {
        var damage = screen.Text(v.Damage);
        var remarks = screen.Text(v.Remarks);
        var screened = v with
        {
            Damage = damage,
            Remarks = remarks,
            TextWithheld = !string.Equals(damage, v.Damage, StringComparison.Ordinal) || !string.Equals(remarks, v.Remarks, StringComparison.Ordinal),
        };
        if (screen.Person(v.DriverNameId) is { } driver)
            screened = driver.Hide
                ? screened with { DriverNameId = null, DriverPseudonym = driver.PseudonymShown, DriverWithheld = true }
                : screened with { DriverPseudonym = driver.PseudonymShown };
        if (screen.Person(v.OwnerNameId) is { } owner)
            screened = owner.Hide
                ? screened with { OwnerNameId = null, OwnerPseudonym = owner.PseudonymShown, OwnerWithheld = true }
                : screened with { OwnerPseudonym = owner.PseudonymShown };
        if (screen.HidesVehicle(v.VehicleId, v.PlateNumber, v.Vin))
            screened = screened with
            {
                VehicleWithheld = true, VehicleId = null, VehicleRecordNumber = 0,
                VinState = VehicleVinStates.Unknown, Vin = null, VinWarnings = [], OwnerAppliedNumberAsMarked = null,
                Features = screen.Text(v.Features),
                PlateId = null, PlateNumber = null, PlateStateCode = null, PlateExpiryYear = null, PlateIsNonExpiring = false, PlateTypeCode = null,
            };
        return screened;
    }

    private static ReportPropertyVehicleDto Screened(ScreenSubstitution screen, ReportPropertyVehicleDto p, string? serial) =>
        screen.HidesVehicle(p.VehicleId, vin: serial) ? p with { PropertyItemId = null, VehicleId = null, VehicleWithheld = true } : p;

    /// <summary>D24: the report's property entries whose item names a vehicle the reader can see, or null without the property read.</summary>
    private async Task<IReadOnlyList<(ReportPropertyVehicleDto Row, string? Serial)>?> PropertyVehiclesAsync(
        GetReportVehiclesQuery request, CancellationToken cancellationToken)
    {
        if (!_currentUser.HasPermission(Permissions.PropertyRead))
            return null;

        // Items through their filters (a deleted one, or another agency's that cannot be told apart, is left out) and
        // vehicles through theirs.
        var rows = await _dbContext.PropertyInvolvements.AsNoTracking()
            .Where(x => x.OwnerType == request.OwnerType && x.OwnerId == request.OwnerId)
            .Join(_dbContext.PropertyItems.AsNoTracking().Where(p => p.VehicleId != null),
                x => x.PropertyItemId, p => p.Id, (x, p) => new { Involvement = x, VehicleId = p.VehicleId!.Value })
            .Where(r => _dbContext.Vehicles.Any(v => v.Id == r.VehicleId))
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
            return [];

        var roleIds = rows.Select(r => r.Involvement.RoleId).Distinct().ToList();
        var roles = await _dbContext.PicklistItems.AsNoTracking()
            .Where(p => roleIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => new { p.Value, p.Label }, cancellationToken);

        return rows
            .OrderBy(r => r.Involvement.ItemNumber).ThenBy(r => r.Involvement.SequenceNumber)
            .Select(r =>
            {
                var x = r.Involvement;
                var role = roles.GetValueOrDefault(x.RoleId);
                return (new ReportPropertyVehicleDto(
                    x.Id, x.PropertyItemId, r.VehicleId, x.ItemNumber, x.RoleId, role?.Value ?? string.Empty, role?.Label ?? string.Empty,
                    PropertyInvolvementRoles.LossTypeOf(role?.Value), x.InvolvedOn, x.Value, x.IsValueUnknown), x.Snapshot?.SerialNumberAsMarked);
            })
            .ToList();
    }
}

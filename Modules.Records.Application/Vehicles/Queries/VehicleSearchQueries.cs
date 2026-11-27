using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Vehicles.Queries;

/// <summary>
/// "Search before create" for the vehicle index (roadmap 1.9, D11): the vehicles in the jurisdiction that may be the
/// vehicle described, ranked, with the evidence. Numbers are compared in their normal form. Writes nothing. The
/// candidates carry no numbers, and <see cref="ToString"/> hides them from logs.
/// </summary>
[RequiresPermission(Permissions.VehicleRead)]
[Audited(AuditKind.Search)]
public sealed record FindVehicleMatchesQuery(
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)] string? Vin = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.PlateNumber)] string? PlateNumber = null,
    [property: AuditKeep] string? PlateStateCode = null,
    [property: AuditKeep] string? PlateTypeCode = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)] string? OwnerAppliedNumber = null,
    [property: AuditKeep] string? MakeCode = null,
    int? ModelYear = null,
    Guid? ExcludeVehicleId = null) : IRequest<IReadOnlyList<VehicleMatchCandidateDto>>
{
    public override string ToString() =>
        $"{nameof(FindVehicleMatchesQuery)} {{ Make = {MakeCode}, Exclude = {ExcludeVehicleId} }}";
}

public sealed class FindVehicleMatchesQueryValidator : AbstractValidator<FindVehicleMatchesQuery>
{
    public FindVehicleMatchesQueryValidator()
    {
        RuleFor(x => x.Vin).MaximumLength(40);
        RuleFor(x => x.PlateNumber).MaximumLength(20);
        RuleFor(x => x.PlateStateCode).MaximumLength(VehiclePlate.CodeMaxLength);
        RuleFor(x => x.PlateTypeCode).MaximumLength(VehiclePlate.CodeMaxLength);
        RuleFor(x => x.OwnerAppliedNumber).MaximumLength(Vehicle.OwnerAppliedNumberAsMarkedMaxLength);
        RuleFor(x => x.MakeCode).MaximumLength(Vehicle.CodeMaxLength);
        RuleFor(x => x)
            .Must(x => VehicleNumbers.NormalizeVin(x.Vin) is { Length: >= VehicleNumbers.VinMinLength }
                       || VehicleNumbers.NormalizePlate(x.PlateNumber) is { Length: >= VehicleNumbers.MinimumPlateMatchLength }
                       || PropertyNumbers.Normalize(x.OwnerAppliedNumber) is { Length: >= VehicleNumbers.MinimumPlateMatchLength })
            .WithName(nameof(FindVehicleMatchesQuery.Vin))
            .WithMessage($"Enter a VIN of at least {VehicleNumbers.VinMinLength} letters and digits, or a plate or owner-applied number of at least {VehicleNumbers.MinimumPlateMatchLength}.");
    }
}

public sealed class FindVehicleMatchesHandler : IRequestHandler<FindVehicleMatchesQuery, IReadOnlyList<VehicleMatchCandidateDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICaseAssigneeDirectory _directory;

    public FindVehicleMatchesHandler(IApplicationDbContext db, ITenantProvider tenantProvider, ICaseAssigneeDirectory directory)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _directory = directory;
    }

    public async Task<IReadOnlyList<VehicleMatchCandidateDto>> Handle(FindVehicleMatchesQuery request, CancellationToken cancellationToken)
    {
        var plate = VehicleNumbers.NormalizePlate(request.PlateNumber);
        var probe = new VehicleMatchProfile
        {
            Vin = VehicleNumbers.NormalizeVin(request.Vin) is { Length: >= VehicleNumbers.VinMinLength } vin ? vin : null,
            OwnerAppliedNumber = PropertyNumbers.Normalize(request.OwnerAppliedNumber),
            MakeCode = Code(request.MakeCode),
            ModelYear = request.ModelYear,
            // A plate searched for is matched as if current: the user is looking at it now.
            Plates = plate is null ? [] : [new VehicleMatchPlate(plate, Code(request.PlateStateCode), IsCurrent: true, Code(request.PlateTypeCode))]
        };

        var scored = await new VehicleMatchFinder(_db).FindAsync(
            _tenantProvider.GetJurisdictionId(), probe, request.ExcludeVehicleId, cancellationToken);
        return await VehicleStatusNotices.WithNoticesAsync(_db, _directory,
            await VehicleMatchFinder.ToDtosAsync(_db, _tenantProvider, scored, cancellationToken), _tenantProvider.GetAgencyId(), cancellationToken);
    }

    private static string? Code(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
}

/// <summary>
/// The vehicles in the jurisdiction that may be the same vehicle as this one, worked out now from the index (D11):
/// nothing is stored, so a correction to either vehicle shows at once. Null when the vehicle is not visible to the
/// caller.
/// </summary>
[RequiresPermission(Permissions.VehicleRead)]
// A search by the vehicle's numbers under another name: it names every vehicle it showed (roadmap 1.4).
[Audited(AuditKind.Search, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record GetVehicleCrossReferencesQuery(Guid VehicleId) : IRequest<IReadOnlyList<VehicleMatchCandidateDto>?>;

public sealed class GetVehicleCrossReferencesQueryValidator : AbstractValidator<GetVehicleCrossReferencesQuery>
{
    public GetVehicleCrossReferencesQueryValidator() => RuleFor(x => x.VehicleId).NotEmpty();
}

public sealed class GetVehicleCrossReferencesHandler
    : IRequestHandler<GetVehicleCrossReferencesQuery, IReadOnlyList<VehicleMatchCandidateDto>?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICaseAssigneeDirectory _directory;

    public GetVehicleCrossReferencesHandler(IApplicationDbContext db, ITenantProvider tenantProvider, ICaseAssigneeDirectory directory)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _directory = directory;
    }

    public async Task<IReadOnlyList<VehicleMatchCandidateDto>?> Handle(
        GetVehicleCrossReferencesQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var vehicle = await _db.Vehicles
            .AsNoTracking()
            .Include(v => v.Plates)
            .FirstOrDefaultAsync(v => v.Id == request.VehicleId && v.JurisdictionId == jurisdictionId, cancellationToken);
        if (vehicle is null)
            return null;

        var scored = await new VehicleMatchFinder(_db).FindAsync(
            jurisdictionId, VehicleMatchFinder.ProfileOf(vehicle), vehicle.Id, cancellationToken);
        return await VehicleStatusNotices.WithNoticesAsync(_db, _directory,
            await VehicleMatchFinder.ToDtosAsync(_db, _tenantProvider, scored, cancellationToken), _tenantProvider.GetAgencyId(), cancellationToken);
    }
}

/// <summary>
/// Vehicles with a plate that fits a pattern (roadmap 1.9): <c>?</c> stands for one unknown character and <c>*</c>
/// for any run, as a witness reads a partial plate. The pattern needs at least
/// <see cref="VehiclePlateSearch.MinimumKnownCharacters"/> known letters and digits, so the search cannot page
/// through the jurisdiction's plates; the state narrows it when given, though a plate recorded with its state unknown
/// still fits (it may be that state's), as the matcher counts it. Current and past plates count, removed ones
/// never. Newest first, paged, and capped at <see cref="ListPaging.MaxPageSize"/> vehicles with no total beyond the
/// cap. Plates are read only through the vehicle read model, so its filters decide what is visible. The pattern
/// stays out of logs and URLs.
/// </summary>
[RequiresPermission(Permissions.VehicleRead)]
[Audited(AuditKind.Search)]
public sealed record SearchVehiclesByPlateQuery(
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.PlateNumber)] string Pattern,
    [property: AuditKeep] string? StateCode = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<VehicleListItemDto>>
{
    public override string ToString() =>
        $"{nameof(SearchVehiclesByPlateQuery)} {{ State = {StateCode}, PageNumber = {PageNumber} }}";
}

/// <summary>The plate pattern rules, shared by the validator and the handler.</summary>
public static class VehiclePlateSearch
{
    public const int MinimumKnownCharacters = 4;
    public const int PatternMaxLength = 20;

    /// <summary>
    /// The pattern as a SQL LIKE pattern over normalised plate numbers: letters and digits upper-cased, <c>?</c> as
    /// <c>_</c> and <c>*</c> as <c>%</c>, everything else (spaces, hyphens) dropped. Null when it has too few known
    /// characters. The result holds only letters, digits, <c>_</c> and <c>%</c>, so nothing needs escaping.
    /// </summary>
    public static string? ToLikePattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return null;

        var builder = new System.Text.StringBuilder(pattern.Length);
        var known = 0;
        foreach (var ch in pattern.ToUpperInvariant())
        {
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                builder.Append(ch);
                known++;
            }
            else if (ch == '?')
                builder.Append('_');
            else if (ch == '*' && (builder.Length == 0 || builder[^1] != '%'))
                builder.Append('%');
        }

        return known >= MinimumKnownCharacters ? builder.ToString() : null;
    }
}

public sealed class SearchVehiclesByPlateQueryValidator : AbstractValidator<SearchVehiclesByPlateQuery>
{
    public SearchVehiclesByPlateQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.StateCode).MaximumLength(VehiclePlate.CodeMaxLength);
        RuleFor(x => x.Pattern)
            .MaximumLength(VehiclePlateSearch.PatternMaxLength)
            .Must(p => VehiclePlateSearch.ToLikePattern(p) is not null)
            .WithMessage($"Enter at least {VehiclePlateSearch.MinimumKnownCharacters} letters and digits of the plate; use ? for one unknown character and * for any number.");
    }
}

public sealed class SearchVehiclesByPlateHandler : IRequestHandler<SearchVehiclesByPlateQuery, PagedResult<VehicleListItemDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public SearchVehiclesByPlateHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task<PagedResult<VehicleListItemDto>> Handle(SearchVehiclesByPlateQuery request, CancellationToken cancellationToken)
    {
        var like = VehiclePlateSearch.ToLikePattern(request.Pattern)!;
        var state = string.IsNullOrWhiteSpace(request.StateCode) ? null : request.StateCode.Trim().ToUpperInvariant();
        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        var withPlate = _db.VehiclePlates
            .Where(p => p.JurisdictionId == jurisdictionId && p.RemovedAtUtc == null && EF.Functions.Like(p.Number, like))
            .Where(p => state == null || p.StateCode == state || p.StateCode == null)
            .Select(p => p.VehicleId);

        // The read model's filters (jurisdiction, the D1 agency rule) decide what is visible; a deleted vehicle has no
        // row. Capped before paging, so the total never counts past the cap.
        var query = _db.VehicleReadModels
            .AsNoTracking()
            .Where(r => r.JurisdictionId == jurisdictionId && r.IsIdentified && withPlate.Contains(r.Id))
            .OrderByDescending(r => r.RecordNumber)
            .ThenBy(r => r.Id)
            .Take(ListPaging.MaxPageSize);

        var (rows, totalCount, page) = await query.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<VehicleListItemDto>(
            await VehicleListItems.ToDtosAsync(_db, _tenantProvider, rows, cancellationToken), totalCount, page, request.PageSize);
    }
}

/// <summary>
/// Vehicles by VIN (roadmap 1.9): the whole VIN (from 5 characters, as short as a VIN may be), or its last
/// <see cref="VehicleVinSearch.MinimumSuffixLength"/> to <see cref="VehicleVinSearch.MaximumSuffixLength"/>
/// characters (the serial part, as read off a partly hidden plate on the dash). Normalised first. Newest first, paged
/// and capped as the plate search is. The VIN stays out of logs and URLs.
/// </summary>
[RequiresPermission(Permissions.VehicleRead)]
[Audited(AuditKind.Search)]
public sealed record SearchVehiclesByVinQuery(
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)] string Vin,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<VehicleListItemDto>>
{
    public override string ToString() => $"{nameof(SearchVehiclesByVinQuery)} {{ PageNumber = {PageNumber} }}";
}

public static class VehicleVinSearch
{
    public const int MinimumSuffixLength = 6;
    public const int MaximumSuffixLength = 8;

    /// <summary>Whether a normalised VIN of this length is searched as the end of longer VINs too.</summary>
    public static bool IsSuffix(string normalized) =>
        normalized.Length is >= MinimumSuffixLength and <= MaximumSuffixLength;
}

public sealed class SearchVehiclesByVinQueryValidator : AbstractValidator<SearchVehiclesByVinQuery>
{
    public SearchVehiclesByVinQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Vin)
            .MaximumLength(40)
            // A whole VIN may be as short as a VIN can be; a shorter one than a suffix is looked up whole only.
            .Must(v => VehicleNumbers.NormalizeVin(v) is { Length: >= VehicleNumbers.VinMinLength and <= VehicleNumbers.VinMaxLength })
            .WithMessage($"Enter the whole VIN, or at least its last {VehicleVinSearch.MinimumSuffixLength} letters and digits.");
    }
}

public sealed class SearchVehiclesByVinHandler : IRequestHandler<SearchVehiclesByVinQuery, PagedResult<VehicleListItemDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public SearchVehiclesByVinHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task<PagedResult<VehicleListItemDto>> Handle(SearchVehiclesByVinQuery request, CancellationToken cancellationToken)
    {
        var vin = VehicleNumbers.NormalizeVin(request.Vin)!;
        var suffix = VehicleVinSearch.IsSuffix(vin);
        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        var query = _db.VehicleReadModels
            .AsNoTracking()
            .Where(r => r.JurisdictionId == jurisdictionId && r.VinState == VehicleVinStates.Known && r.Vin != null)
            .Where(r => r.Vin == vin || (suffix && r.Vin.EndsWith(vin)))
            .OrderByDescending(r => r.RecordNumber)
            .ThenBy(r => r.Id)
            .Take(ListPaging.MaxPageSize);

        var (rows, totalCount, page) = await query.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<VehicleListItemDto>(
            await VehicleListItems.ToDtosAsync(_db, _tenantProvider, rows, cancellationToken), totalCount, page, request.PageSize);
    }
}

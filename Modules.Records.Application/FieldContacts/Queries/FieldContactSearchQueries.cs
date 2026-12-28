using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Search;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts.Queries;

/// <summary>
/// The agency's contacts found by a person, a plate, a vehicle or a place (roadmap 1.17, D21), newest first: every part given
/// has to fit, and those about one person or one vehicle have to fit the same one. It never looks in what an officer wrote (the
/// narrative, the legal basis, a description), and never lists everything: without one of those four it is refused.
/// <para>
/// A row names the person who matched, and says nothing of anyone else on the contact (D9); one found by a plate, a vehicle or a
/// place names the first person, as the list does. Someone the caller is shown only by a pseudonym is not found by their name,
/// date of birth, plate or vehicle (<see cref="FieldContactPseudonyms.HiddenLinesAsync"/>).
/// </para>
/// </summary>
/// <param name="NameId">A name record. Needs <see cref="Permissions.NameRead"/>, as <paramref name="Name"/> and <paramref name="DateOfBirth"/> do.</param>
/// <param name="Name">Typed as in the search box: names, a date or a year of birth beside one, or a record number.</param>
/// <param name="PlatePattern">A plate, <c>?</c> for one unknown character and <c>*</c> for any run (<see cref="VehiclePlateSearch"/>).</param>
/// <param name="PlateStateCode">Narrows the plate; one recorded with its state unknown still fits.</param>
/// <param name="VehicleId">A vehicle record. Needs <see cref="Permissions.VehicleRead"/>.</param>
/// <param name="LocationId">A location record. Needs <see cref="Permissions.LocationRead"/>, as <paramref name="AddressContains"/> does.</param>
/// <param name="AddressContains">Typed as in the search box: words of a street address or an intersection, a city, a ZIP code or any of a place's names.</param>
/// <param name="From">Contacts on or after this day in the agency's time zone.</param>
/// <param name="To">Contacts on or before this day.</param>
/// <param name="Purpose">Why the search is made, kept readable with it in the audit log; the agency may require it (D21).</param>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.Search)]
public sealed record SearchFieldContactsQuery(
    Guid? NameId = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Name = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.DateOfBirth)] DateOnly? DateOfBirth = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.PlateNumber)] string? PlatePattern = null,
    [property: AuditKeep] string? PlateStateCode = null,
    Guid? VehicleId = null,
    Guid? LocationId = null,
    [property: AuditRedact(AuditMask.FreeText)] string? AddressContains = null,
    DateOnly? From = null,
    DateOnly? To = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Purpose = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<FieldContactListItemDto>>
{
    /// <summary>As much as the audit log keeps of a text.</summary>
    public const int PurposeMaxLength = 200;

    /// <summary>The date of birth typed in <see cref="Name"/>, for the audit's lookup, as the name searches give it.</summary>
    [AuditRedact(AuditMask.Token, AuditIdentifier.DateOfBirth)]
    public DateTime? NameDateOfBirthToken => NameSearchTerm.DateOfBirthToken(Name);

    internal bool AsksForPerson => NameId is not null || DateOfBirth is not null || !string.IsNullOrWhiteSpace(Name);
    internal bool AsksForVehicle => VehicleId is not null || !string.IsNullOrWhiteSpace(PlatePattern);
    internal bool AsksForPlace => LocationId is not null || !string.IsNullOrWhiteSpace(AddressContains);

    /// <summary>The words of <see cref="AddressContains"/>, as the search box reads them, a comma being a space.</summary>
    internal static IReadOnlyList<string> AddressWordsOf(string? address) =>
        (address ?? string.Empty).Replace(',', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Any(char.IsLetterOrDigit)).ToList();

    /// <summary>Without what was searched for, as the audit log's own rules keep it.</summary>
    public override string ToString() => $"{nameof(SearchFieldContactsQuery)} {{ PageNumber = {PageNumber} }}";
}

/// <summary>
/// The contacts a name's page lists (roadmap 1.17, D22), newest first, each row this person as that contact has them. Null for a
/// name the caller cannot see. Needs <see cref="Permissions.NameRead"/> too, checked in the handler.
/// </summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.List)]
public sealed record GetFieldContactsForNameQuery(Guid NameId, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<FieldContactsOnNameDto?>, IAuditSubjectSource
{
    /// <summary>The name whose contacts are listed; the contacts are named by the answer.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.Name, NameId)];
}

/// <summary>
/// The contacts a vehicle's page lists (D22), newest first: those that have this vehicle record on them. One with someone shown
/// to the caller only by a pseudonym, or this vehicle shown without its record, is not there, and nothing says so: the vehicle would say whose it is. Null for a vehicle the
/// caller cannot see. Needs <see cref="Permissions.VehicleRead"/> too.
/// </summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.List)]
public sealed record GetFieldContactsForVehicleQuery(Guid VehicleId, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<FieldContactListItemDto>?>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.Vehicle, VehicleId)];
}

/// <summary>
/// The contacts a location's page lists (D22), newest first. A place is shown beside a pseudonym on every screen, so none is left
/// out for one. Null for a location the caller cannot see. Needs <see cref="Permissions.LocationRead"/> too.
/// </summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.List)]
public sealed record GetFieldContactsForLocationQuery(Guid LocationId, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<FieldContactListItemDto>?>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.Location, LocationId)];
}

public sealed class SearchFieldContactsQueryValidator : AbstractValidator<SearchFieldContactsQuery>
{
    public const string NothingToSearchForMessage =
        "Search by a person, a date of birth, a plate, a vehicle or a place. Dates alone are a filter of the list.";

    public SearchFieldContactsQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Name).Must((x, _) => x.AsksForPerson || x.AsksForVehicle || x.AsksForPlace).WithMessage(NothingToSearchForMessage);

        When(x => !string.IsNullOrWhiteSpace(x.Name), () => RuleFor(x => x.Name).Cascade(CascadeMode.Stop)
            .MaximumLength(SearchTermReader.MaxLength)
            .Must(n => NameSearchTerm.WordCount(n) <= NameSearchTerm.MaxWords)
            .WithMessage($"Enter at most {NameSearchTerm.MaxWords} words of the name.")
            .Must(NamesSomeone)
            .WithMessage("Enter a word of the name of at least two letters, a date of birth, or a record number."));

        When(x => !string.IsNullOrWhiteSpace(x.PlatePattern), () => RuleFor(x => x.PlatePattern).Cascade(CascadeMode.Stop)
            .MaximumLength(VehiclePlateSearch.PatternMaxLength)
            .Must(p => VehiclePlateSearch.ToLikePattern(p) is not null)
            .WithMessage($"Enter at least {VehiclePlateSearch.MinimumKnownCharacters} letters and digits of the plate; use ? for one unknown character and * for any number."));
        RuleFor(x => x.PlateStateCode).MaximumLength(VehiclePlate.CodeMaxLength);
        RuleFor(x => x.PlateStateCode).Must(string.IsNullOrWhiteSpace).When(x => string.IsNullOrWhiteSpace(x.PlatePattern))
            .WithMessage("Enter the plate with its state.");

        When(x => !string.IsNullOrWhiteSpace(x.AddressContains), () => RuleFor(x => x.AddressContains).Cascade(CascadeMode.Stop)
            .MaximumLength(SearchTermReader.MaxLength)
            .Must(a => SearchFieldContactsQuery.AddressWordsOf(a).Count <= SearchTermReader.MaxWords)
            .WithMessage($"Enter at most {SearchTermReader.MaxWords} words of the address.")
            .Must(a => a!.Count(char.IsLetterOrDigit) >= SearchTermReader.MinimumCharacters)
            .WithMessage($"Enter at least {SearchTermReader.MinimumCharacters} letters or digits of the address."));

        RuleFor(x => x.To).GreaterThanOrEqualTo(x => x.From).When(x => x.From is not null && x.To is not null)
            .WithMessage("The last day cannot be before the first.");
        RuleFor(x => x.Purpose).MaximumLength(SearchFieldContactsQuery.PurposeMaxLength);
    }

    /// <summary>What is typed holds something that tells one person from another: a year or a single letter would list everyone.</summary>
    private static bool NamesSomeone(string? text)
    {
        var term = NameSearchTerm.Read(text, DateOnly.MaxValue);
        return term.RecordNumber is not null || term.DateOfBirth is not null || term.Words.Any(w => w.Lower.Count(char.IsLetterOrDigit) >= 2);
    }
}

public sealed class GetFieldContactsForNameQueryValidator : AbstractValidator<GetFieldContactsForNameQuery>
{
    public GetFieldContactsForNameQueryValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetFieldContactsForVehicleQueryValidator : AbstractValidator<GetFieldContactsForVehicleQuery>
{
    public GetFieldContactsForVehicleQueryValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetFieldContactsForLocationQueryValidator : AbstractValidator<GetFieldContactsForLocationQuery>
{
    public GetFieldContactsForLocationQueryValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

/// <param name="time">The clock that dates the agency's today, which bounds a typed date or year of birth.</param>
public sealed class FieldContactSearchHandlers(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyModules modules, FieldContactPresenter presenter,
    TimeProvider? time = null) :
    IRequestHandler<SearchFieldContactsQuery, PagedResult<FieldContactListItemDto>>,
    IRequestHandler<GetFieldContactsForNameQuery, FieldContactsOnNameDto?>,
    IRequestHandler<GetFieldContactsForVehicleQuery, PagedResult<FieldContactListItemDto>?>,
    IRequestHandler<GetFieldContactsForLocationQuery, PagedResult<FieldContactListItemDto>?>
{
    public const string PurposeRequiredMessage = "Say why you are making this search. The answer is kept with it in the audit log.";

    /// <summary>As <see cref="NameSearchScreen.ShownAsync"/> answers when the two reads of one search differ: it names nothing.</summary>
    private const string TryAgainMessage = "The search could not be completed. Try it again.";

    public async Task<PagedResult<FieldContactListItemDto>> Handle(SearchFieldContactsQuery request, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
        if (string.IsNullOrWhiteSpace(request.Purpose)
            && settings.Effective(ConfigurationKeys.FieldContactSearchPurpose) == FieldContactSearchPurposes.Required)
            throw new ValidationException([new ValidationFailure(nameof(request.Purpose), PurposeRequiredMessage)]);
        if (request.AsksForPerson)
            EnsureMayRead(Permissions.NameRead);
        if (request.VehicleId is not null)
            EnsureMayRead(Permissions.VehicleRead);
        if (request.AsksForPlace)
            EnsureMayRead(Permissions.LocationRead);

        var rows = await InPeriodAndPlaceAsync(request, settings, cancellationToken);
        if (request.AsksForVehicle)
        {
            var on = Vehicles(request).Select(v => v.FieldContactId);
            rows = rows.Where(c => on.Contains(c.Id));
        }
        if (!request.AsksForPerson)
        {
            if (request.AsksForVehicle)
                rows = await HidingNobodyAsync(rows, cancellationToken);
            return Audited(await PageAsync(rows, request.PageNumber, request.PageSize, cancellationToken, hidesNobody: request.AsksForVehicle));
        }

        var screen = await ScreenPseudonyms.ForNameSearchAsync(db, currentUser, cancellationToken, settings);
        var names = (await NamesAsync(request, screen, settings, cancellationToken)).Select(n => n.Id);
        var people = Contacts().SelectMany(c => c.Persons, (c, p) => p).Where(p => p.NameId != null && names.Contains(p.NameId.Value));
        if (request.AsksForVehicle)
            rows = await HidingNobodyAsync(rows, cancellationToken);
        var (page, _, shown) = await PeoplePageAsync(rows, people, request.PageNumber, request.PageSize, cancellationToken);
        // Records each protected name shown to someone who may see it, and fails the search if one would not be shown.
        await screen.ShownAsync(shown, cancellationToken);
        return Audited(page);
    }

    public async Task<FieldContactsOnNameDto?> Handle(GetFieldContactsForNameQuery request, CancellationToken cancellationToken)
    {
        EnsureMayRead(Permissions.NameRead);
        var jurisdictionId = tenant.GetJurisdictionId();
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(db, MasterIndexTypes.Name, request.NameId, cancellationToken)
            || !await db.Names.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(n => n.Id == request.NameId && n.JurisdictionId == jurisdictionId, cancellationToken))
            return null;
        var people = Contacts().SelectMany(c => c.Persons, (c, p) => p).Where(p => p.NameId == request.NameId);
        var (page, withheld, _) = await PeoplePageAsync(Rows(), people, request.PageNumber, request.PageSize, cancellationToken);
        return new FieldContactsOnNameDto(page, withheld);
    }

    public async Task<PagedResult<FieldContactListItemDto>?> Handle(GetFieldContactsForVehicleQuery request, CancellationToken cancellationToken)
    {
        EnsureMayRead(Permissions.VehicleRead);
        var jurisdictionId = tenant.GetJurisdictionId();
        if (!await db.Vehicles.AnyAsync(v => v.Id == request.VehicleId && v.JurisdictionId == jurisdictionId, cancellationToken))
            return null;
        var on = Contacts().SelectMany(c => c.Vehicles, (c, v) => v).Where(v => v.VehicleId == request.VehicleId).Select(v => v.FieldContactId);
        var rows = await HidingNobodyAsync(Rows().Where(c => on.Contains(c.Id)), cancellationToken);
        return await PageAsync(rows, request.PageNumber, request.PageSize, cancellationToken, hidesNobody: true);
    }

    public async Task<PagedResult<FieldContactListItemDto>?> Handle(GetFieldContactsForLocationQuery request, CancellationToken cancellationToken)
    {
        EnsureMayRead(Permissions.LocationRead);
        var jurisdictionId = tenant.GetJurisdictionId();
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(db, MasterIndexTypes.Location, request.LocationId, cancellationToken)
            || !await db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(l => l.Id == request.LocationId && l.JurisdictionId == jurisdictionId, cancellationToken))
            return null;
        return await PageAsync(Rows().Where(c => c.LocationId == request.LocationId), request.PageNumber, request.PageSize, cancellationToken);
    }

    /// <summary>A second permission, refused as the pipeline would: an agency that switched the module off is told so.</summary>
    private void EnsureMayRead(string permission)
    {
        if (!currentUser.HasPermission(permission))
            throw PermissionRefusal.For(modules, db.Access.AgencyId, permission);
    }

    /// <summary>
    /// The page of a search. Where a row shows someone who may see it the true name behind a pseudonym, the audit row names the
    /// pseudonym, so what was typed is kept there only as its token (1.14, D16), however the contact was found.
    /// </summary>
    private static PagedResult<FieldContactListItemDto> Audited(PagedResult<FieldContactListItemDto> page)
    {
        if (AuditScope.Current is { ProtectedShown.Count: > 0 } scope)
            scope.WithholdTypedCriteria();
        return page;
    }

    private IQueryable<FieldContactReadModel> Rows() =>
        db.FieldContactReadModels.AsNoTracking().WhereVisibleTo(db.Access).Where(c => !c.IsDeleted);

    /// <summary>The contacts themselves, as the caller may see them, for who and what is on them, which no row holds.</summary>
    private IQueryable<FieldContact> Contacts() => db.FieldContacts.AsNoTracking().WhereVisibleTo(db.Access);

    private async Task<IQueryable<FieldContactReadModel>> InPeriodAndPlaceAsync(
        SearchFieldContactsQuery request, AgencySettings settings, CancellationToken cancellationToken)
    {
        var rows = Rows();
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        if (request.From is { } from)
        {
            var start = AgencyTimeZone.DayStartUtc(from, zone);
            rows = rows.Where(c => c.ContactedAtUtc >= start);
        }
        if (request.To is { } to && to < DateOnly.MaxValue)
        {
            var end = AgencyTimeZone.DayStartUtc(to.AddDays(1), zone);
            rows = rows.Where(c => c.ContactedAtUtc < end);
        }
        if (!request.AsksForPlace)
            return rows;

        var jurisdictionId = tenant.GetJurisdictionId();
        var places = db.LocationReadModels.AsNoTracking().WhereVisibleTo(db.Access).Where(l => l.JurisdictionId == jurisdictionId);
        if (request.LocationId is { } locationId)
            places = places.Where(l => l.Id == locationId);
        if (!string.IsNullOrWhiteSpace(request.AddressContains))
        {
            var placeNames = await ScreenPseudonyms.ForPlaceNameSearchAsync(db, currentUser, cancellationToken, settings);
            foreach (var word in await LocationSearchSource.WordTestsAsync(
                         db, jurisdictionId, SearchFieldContactsQuery.AddressWordsOf(request.AddressContains), placeNames, cancellationToken))
                places = places.Where(word);
            await placeNames.FoundAsync(places, cancellationToken);
        }
        var placeIds = places.Select(l => l.Id);
        return rows.Where(c => c.LocationId != null && placeIds.Contains(c.LocationId.Value));
    }

    /// <summary>The lines of the contacts' vehicles that fit all the search says of one, the record it names being one the caller may see.</summary>
    private IQueryable<FieldContactVehicle> Vehicles(SearchFieldContactsQuery request)
    {
        var lines = Contacts().SelectMany(c => c.Vehicles, (c, v) => v);
        if (request.VehicleId is { } vehicleId)
        {
            var jurisdictionId = tenant.GetJurisdictionId();
            var seen = db.Vehicles.AsNoTracking().Where(v => v.Id == vehicleId && v.JurisdictionId == jurisdictionId).Select(v => v.Id);
            lines = lines.Where(v => v.VehicleId != null && seen.Contains(v.VehicleId.Value));
        }
        if (!string.IsNullOrWhiteSpace(request.PlatePattern))
        {
            var like = VehiclePlateSearch.ToLikePattern(request.PlatePattern)!;
            var state = string.IsNullOrWhiteSpace(request.PlateStateCode) ? null : request.PlateStateCode.Trim().ToUpperInvariant();
            lines = lines.Where(v => v.PlateNumber != null && EF.Functions.Like(v.PlateNumber, like)
                && (state == null || v.PlateStateCode == state || v.PlateStateCode == null));
        }
        return lines;
    }

    /// <summary>The people of the name index that fit all the search says of one, as the name searches find them for this caller.</summary>
    private async Task<IQueryable<NameReadModel>> NamesAsync(
        SearchFieldContactsQuery request, NameSearchScreen screen, AgencySettings settings, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var names = screen.Findable(db.NameReadModels.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null));
        if (request.NameId is { } nameId)
            names = names.Where(n => n.Id == nameId);
        var match = await NameMatchContext.ReadAsync(db, jurisdictionId, settings, time ?? TimeProvider.System, cancellationToken);
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            var term = NameSearchTerm.Read(request.Name, match.Today);
            // A date still to come is nobody's date of birth. Reading leaves it out, and what is left of the term would find more than was asked.
            var asked = NameSearchTerm.Read(request.Name, DateOnly.MaxValue).DateOfBirth;
            names = term.IsEmpty || asked != term.DateOfBirth ? names.Where(_ => false) : names.Matching(match, term, NameTypes.Person);
        }
        return request.DateOfBirth is { } born
            ? names.Matching(match, new NameSearchTerm([], born, null, null), NameTypes.Person)
            : names;
    }

    /// <summary><paramref name="rows"/> without the contacts that hide anyone, or a vehicle that leads back to them, from the caller.</summary>
    private async Task<IQueryable<FieldContactReadModel>> HidingNobodyAsync(IQueryable<FieldContactReadModel> rows, CancellationToken cancellationToken)
    {
        var hiding = (await HiddenLinesAsync(rows, cancellationToken)).Keys.ToList();
        return hiding.Count == 0 ? rows : rows.Where(c => !hiding.Contains(c.Id));
    }

    private Task<IReadOnlyDictionary<Guid, FieldContactPseudonyms.HiddenLines>> HiddenLinesAsync(
        IQueryable<FieldContactReadModel> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(c => c.Id);
        return FieldContactPseudonyms.HiddenLinesAsync(db, currentUser, Contacts().Where(c => ids.Contains(c.Id)), cancellationToken);
    }

    /// <param name="hidesNobody">Contacts that hide someone were left out, so a row that hides one is a change made meanwhile.</param>
    private async Task<PagedResult<FieldContactListItemDto>> PageAsync(
        IQueryable<FieldContactReadModel> rows, int pageNumber, int pageSize, CancellationToken cancellationToken, bool hidesNobody = false)
    {
        var (found, totalCount, page) = await Newest(rows).ReadPageAsync(pageNumber, pageSize, cancellationToken);
        var items = await presenter.RowsAsync(found, cancellationToken);
        if (hidesNobody && items.Any(i => i.Person is { NameWithheld: true }))
            throw new InvalidOperationException(TryAgainMessage);
        return new PagedResult<FieldContactListItemDto>(items, totalCount, page, pageSize);
    }

    /// <summary>
    /// The page of <paramref name="rows"/> that have one of <paramref name="people"/> on them, each row naming that person, the
    /// first of them the caller is shown. A contact that has them only as someone shown by a pseudonym is left out before the
    /// page is counted.
    /// </summary>
    /// <returns>The page, whether any contact was left out, and the name records of the people the rows name.</returns>
    private async Task<(PagedResult<FieldContactListItemDto> Page, bool LeftOut, IReadOnlyList<Guid> Names)> PeoplePageAsync(
        IQueryable<FieldContactReadModel> rows, IQueryable<FieldContactPerson> people, int pageNumber, int pageSize, CancellationToken cancellationToken)
    {
        var on = people.Select(p => p.FieldContactId);
        rows = rows.Where(c => on.Contains(c.Id));
        var hidden = await HiddenLinesAsync(rows, cancellationToken);
        var leftOut = new List<Guid>();
        if (hidden.Count > 0)
        {
            var ids = hidden.Keys.ToList();
            var lines = await people.Where(p => ids.Contains(p.FieldContactId)).Select(p => new { p.FieldContactId, p.Id }).ToListAsync(cancellationToken);
            leftOut = lines.GroupBy(l => l.FieldContactId).Where(c => c.All(l => hidden[c.Key].Persons.Contains(l.Id))).Select(c => c.Key).ToList();
            rows = rows.Where(c => !leftOut.Contains(c.Id));
        }

        var (found, totalCount, page) = await Newest(rows).ReadPageAsync(pageNumber, pageSize, cancellationToken);
        var shown = found.Select(c => c.Id).ToList();
        var named = (await people.Where(p => shown.Contains(p.FieldContactId))
                .Select(p => new { p.FieldContactId, p.Id, p.Sequence, p.NameId }).ToListAsync(cancellationToken))
            .Where(p => !hidden.TryGetValue(p.FieldContactId, out var lines) || !lines.Persons.Contains(p.Id))
            .GroupBy(p => p.FieldContactId).Select(c => c.MinBy(p => p.Sequence)!).ToList();
        var items = await presenter.RowsAsync(found, cancellationToken, named.ToDictionary(p => p.FieldContactId, p => p.Id));
        // Only a change between the reads of one request (a pseudonym recorded, a person taken off) can reach this.
        if (items.Any(i => i.Person is null or { NameWithheld: true }))
            throw new InvalidOperationException(TryAgainMessage);
        return (new PagedResult<FieldContactListItemDto>(items, totalCount, page, pageSize), leftOut.Count > 0,
            named.Select(p => p.NameId).OfType<Guid>().Distinct().ToList());
    }

    private static IOrderedQueryable<FieldContactReadModel> Newest(IQueryable<FieldContactReadModel> rows) =>
        rows.OrderByDescending(c => c.ContactedAtUtc).ThenByDescending(c => c.RecordNumber);
}

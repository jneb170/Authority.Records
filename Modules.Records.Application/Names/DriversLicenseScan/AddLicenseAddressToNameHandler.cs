using Modules.Records.Application.Common.Text;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Application.Names.DriversLicenseScan;

public sealed class AddLicenseAddressToNameHandler : IRequestHandler<AddLicenseAddressToNameCommand, AddLicenseAddressResult>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyWallClock _clock;

    public AddLicenseAddressToNameHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser,
        IAgencyWallClock clock)
    {
        _clock = clock;
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser         = currentUser;
    }

    public async Task<AddLicenseAddressResult> Handle(AddLicenseAddressToNameCommand request, CancellationToken cancellationToken)
    {
        // The address is found in the location index, or added to it (1.25 PR 12b review): location.read, as choosing an
        // address's location needs (1.25 PR 12a), and location.write, as adding a location does. Asked before anything is
        // looked up, so the refusal says nothing about the index or the name.
        if (!_dbContext.Access.CanReadLocations || !_currentUser.HasPermission(Permissions.LocationWrite))
            throw new UnauthorizedAccessException(
                $"You need {Permissions.LocationRead} and {Permissions.LocationWrite} to add the card's address: it is found in or added to the location index.");

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.Address, cancellationToken);

        // The card's state and country are the agency's picklist items, as the scan maps them (1.25 PR 12b: they were
        // taken from the client unchecked).
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.State, request.StateId, null, "state", cancellationToken);
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.Country, request.CountryId, null, "country", cancellationToken);

        var directions = await LocationSeedPlaceCommandFactory.LoadPicklistAsync(_dbContext, PicklistTypes.Direction, jurisdictionId, agencyId, cancellationToken);
        var streetTypes = await LocationSeedPlaceCommandFactory.LoadPicklistAsync(_dbContext, PicklistTypes.StreetType, jurisdictionId, agencyId, cancellationToken);

        // Cards print in capitals; the location index is in ordinary case. Here rather than in the page's service
        // (1.25 PR 12b), so every caller's capitals are cased alike, and a line already in mixed case ("PO Box 12",
        // "FM 1960", "Apt 4B") is kept as typed.
        var street = LicenseStreet.Parse(CardCase(request.Street1), directions, streetTypes);
        var city = CardCase(request.City);
        var apt = string.IsNullOrWhiteSpace(request.Street2) ? null : CardCase(request.Street2);
        var zip = string.IsNullOrWhiteSpace(request.PostalCode) ? null : request.PostalCode.Trim();

        var content = new LocationContent
        {
            StreetNumber = street.Number,
            PreDirectionId = street.PreDirectionId,
            StreetAddress = street.Name,
            StreetTypeId = street.StreetTypeId,
            PostDirectionId = street.PostDirectionId,
            AptSuite = apt,
            City = city,
            StateId = request.StateId,
            CountryId = request.CountryId,
            Zip = zip,
        }.Normalized();
        var location = await FindExistingAsync(jurisdictionId, content, cancellationToken);
        var created = location is null;
        if (location is null)
        {
            location = new LocationFactory().Create(jurisdictionId, content);
            await LocationMatchKeyBuilder.SetAsync(_dbContext, location, cancellationToken);
            _dbContext.Locations.Add(location);
        }

        var address = name.AddAddress(location.Id, addressTypeId: null, request.AsOf?.Date, toDate: null, source: null, _clock.Calendar, _modificationContext);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return new AddLicenseAddressResult(address.Id, location.RecordNumber, created);
    }

    /// <summary>A card's line in capitals put into ordinary case; one with a lower-case letter is someone's typing, kept.</summary>
    private static string CardCase(string? line) =>
        line is null ? string.Empty
        : line.Any(char.IsLower) ? line.Trim()
        : NameCaseConverter.ToNameCase(line)?.Trim() ?? string.Empty;

    /// <summary>
    /// The location of the index that is the card's address by the strong rule of <see cref="LocationMatcher"/>, the first recorded: the same
    /// number, street, unit and city, however each is written. Someone's home is never an intersection or a park, though a licence line with no
    /// house number ("HWY 21") reads like the first street of one. A match whose city, state or ZIP code differs, and one that was deleted, is
    /// not taken: nobody is asked here, and a location added twice is better than a person put at someone else's address.
    /// </summary>
    private async Task<Location?> FindExistingAsync(Guid jurisdictionId, LocationContent content, CancellationToken cancellationToken) =>
        (await new LocationMatchFinder(_dbContext, _currentUser, jurisdictionId).FindStrongAsync(content, excludeLocationId: null, cancellationToken))
            .Where(m => !m.Result.HasConflicts && !m.Location.IsDeleted)
            .Select(m => m.Location)
            .MinBy(l => l.RecordNumber);
}

/// <summary>A licence's street line split into the location index's parts: "123 N Main St" is 123, N, Main, St.</summary>
internal sealed record LicenseStreet(string? Number, Guid? PreDirectionId, string Name, Guid? PostDirectionId, Guid? StreetTypeId)
{
    public static LicenseStreet Parse(string line, Dictionary<string, Guid> directions, Dictionary<string, Guid> streetTypes)
    {
        var text = string.Join(' ', line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var space = text.IndexOf(' ');
        string? number = null;
        var rest = text;
        // A leading house number ("123", "123A", "12-14"); "PO BOX 1" has none.
        if (space > 0 && char.IsAsciiDigit(text[0]) && text[..space].Length <= 20)
        {
            number = text[..space];
            rest = text[(space + 1)..];
        }

        var (pre, name, post, type) = StreetParser.Parse(rest, directions, streetTypes);
        return string.IsNullOrWhiteSpace(name)
            ? new LicenseStreet(number, null, rest, null, null)
            : new LicenseStreet(number, pre, name, post, type);
    }
}

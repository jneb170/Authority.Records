using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations.Queries.GetLocationById;

namespace Modules.Records.UI.Services;

public sealed class LocationService : ILocationService
{
    private readonly ISender _sender;

    public LocationService(ISender sender) => _sender = sender;

    public Task<LocationDto?> GetByIdAsync(Guid id) =>
        _sender.Send(GetLocationByIdQuery.ForCitationForm(id));
}

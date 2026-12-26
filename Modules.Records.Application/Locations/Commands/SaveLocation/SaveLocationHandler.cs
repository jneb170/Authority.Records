using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Locations.Commands.SaveLocation;

public sealed class SaveLocationHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    IModificationContext modificationContext) : IRequestHandler<SaveLocationCommand>
{
    public async Task Handle(SaveLocationCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var location = await dbContext.Locations
            .Include(l => l.PlaceNames)
            .FirstOrDefaultAsync(l => l.Id == request.LocationId && l.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Location record not found.");

        var content = await LocationContents.OfAsync(dbContext, jurisdictionId, request, cancellationToken);
        // What this user was not shown of the location's words, because it names a protected person, is kept (roadmap 1.12).
        var kept = (await ScreenPseudonyms.ForPlacesAsync(dbContext, currentUser, [location], cancellationToken)).SaveOf(location);
        if (LocationRules.Check(content).FirstOrDefault(problem => LocationContents.LacksName(content, problem)) is { } nameless
            && !(location.Kind == LocationKinds.NamedPlace && kept.ShowsNoName))
            throw new ValidationException([new ValidationFailure(nameless.Field, nameless.Message)]);
        var namesSent = content.PlaceNames;
        var dismisses = request.DismissUnreadCoordinates && content.Latitude is null && location.Latitude is null;
        var coordinatesSent = string.IsNullOrWhiteSpace(content.Coordinates) ? null : content.Coordinates.Trim();
        content = content with
        {
            PlaceNames = kept.Names(content.PlaceNames),
            PlaceDescription = kept.Description(content.PlaceDescription),
            Comments = kept.Comments(content.Comments),
            // An intersection's line is the server's (LocationContents.OfAsync), whatever stood there.
            Address = content.Kind == LocationKinds.Intersection ? content.Address : kept.Address(content.Address),
            // With neither a point nor a text, a full save keeps the text that nobody could read as it is.
            // Asked to take it away, the save is refused for a caller who was not shown all of it.
            Coordinates = dismisses ? kept.Coordinates(null)
                : content is { Latitude: null, Coordinates: { } sent } ? kept.Coordinates(sent)?.Trim() : content.Coordinates,
        };
        var addressChanges = location.ChangesAddress(content);
        var asks = request.CheckMatches
            && ((content.Kind == LocationKinds.NamedPlace && kept.AddsAName(namesSent))
                || (addressChanges && await LocationDuplicateCheck.ChangesWhatMatchesAsync(dbContext, jurisdictionId, location.Content(), content, cancellationToken)));
        var pointChanges = (location.Latitude, location.Longitude) != (content.Latitude, content.Longitude);
        // Text that nobody has read as a point is kept by a save that gives none, so sending it back says nothing. Any other text is a
        // point its sender would lose, also when the save takes the recorded text away.
        var unreadText = location.Latitude is null ? location.Coordinates?.Trim() : null;

        // The lock and the version first, so a caller who does not hold the location is told that and nothing else.
        location.Save(content, modificationContext, kept.Version(request.ExpectedVersion), dismisses);
        kept.EnsureNoneRefused();
        if (content.Latitude is null && (dismisses ? coordinatesSent : content.Coordinates) is { } text && text != unreadText)
            throw new ValidationException([new ValidationFailure(nameof(request.Coordinates),
                "With the location's kind, send its point as latitude and longitude. The coordinate text is not read.")]);

        // What the agency asks for is asked of a save that says where the location is, not of one that adds a name or a comment to a
        // location recorded before the agency asked (Documents/rulings/1.12.md). New coordinates are asked to be coordinates.
        if (addressChanges || pointChanges)
            await LocationContents.EnsureRequiredFieldsAsync(
                dbContext, tenantProvider.GetAgencyId(), content, coordinatesOnly: !addressChanges, cancellationToken);

        // Nor is a location that was in the index twice before asked about by a save that leaves what matches as it was. Whether it
        // has a new name, and what its names match, goes by those that were sent and shown: one that was not shown must not make a difference.
        if (asks)
            location.ConfirmDifferentFrom(await LocationDuplicateCheck.EnsureConfirmedAsync(
                dbContext, currentUser, jurisdictionId, tenantProvider.GetAgencyId(), request, content with { PlaceNames = namesSent }, location.Id, cancellationToken));

        await LocationMatchKeyBuilder.SetAsync(dbContext, location, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

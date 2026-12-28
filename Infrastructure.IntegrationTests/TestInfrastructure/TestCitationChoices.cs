using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// What the citation page's pickers offer, saved for a test: a court and a violation source in the agency's picklists,
/// and two locations in the jurisdiction (the offense's place and the court's). The citation save holds its choices to
/// these (1.25 slice C), so a test that saves a complete citation names real ones.
/// </summary>
internal sealed record TestCitationChoices(Guid CourtId, Guid ViolationSourceTypeId, Guid LocationId, Guid CourtLocationId)
{
    public static TestCitationChoices Seed(AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        var court = new PicklistItem(jurisdictionId, agencyId, PicklistTypes.Court, "MC", "Municipal Court", sortOrder: 1);
        var source = new PicklistItem(jurisdictionId, agencyId, PicklistTypes.ViolationSourceType, "STATE", "State Statute", sortOrder: 1);
        var place = new LocationFactory().Create(jurisdictionId, "100 Main St", "Plano");
        var courtPlace = new LocationFactory().Create(jurisdictionId, "200 Court St", "Plano");
        db.PicklistItems.AddRange(court, source);
        db.Locations.AddRange(place, courtPlace);
        db.SaveChanges();
        return new TestCitationChoices(court.Id, source.Id, place.Id, courtPlace.Id);
    }
}

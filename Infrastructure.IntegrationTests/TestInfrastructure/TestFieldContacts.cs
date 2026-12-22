using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// Field contacts for a test of something other than writing them (roadmap 1.17): through the factory and saved directly.
/// The requests that write one are tested through <c>FieldContactHarness</c>.
/// </summary>
internal static class TestFieldContacts
{
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    /// <summary>A detention two days ago, mid-morning at the agency, of <paramref name="persons"/>.</summary>
    public static FieldContact New(Guid jurisdictionId, Guid agencyId, Guid locationId, Guid author, params FieldContactPersonInput[] persons) =>
        New(jurisdictionId, agencyId, locationId, author, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), persons);

    public static FieldContact New(
        Guid jurisdictionId, Guid agencyId, Guid locationId, Guid author, DateTime contactedAtLocal, params FieldContactPersonInput[] persons) =>
        new FieldContactFactory().Create(jurisdictionId, agencyId, new FieldContactDetails
        {
            Kind = FieldContactKind.Detention,
            ReasonId = Guid.NewGuid(),
            ContactedAt = AgencyLocalTime.FromLocal(DateTime.SpecifyKind(contactedAtLocal, DateTimeKind.Unspecified), Central),
            LocationId = locationId,
            LegalBasis = "Matched the broadcast description",
            Narrative = "Spoke for twelve minutes",
            Persons = persons,
        }, author);

    /// <summary>Someone with a name record, with the copy of it taken now.</summary>
    public static FieldContactPersonInput Named(Name name, Guid author, FieldContactPersonRole role = FieldContactPersonRole.Contacted) => new()
    {
        Role = role, NameId = name.Id, Snapshot = ReportPersonSnapshot.Of(name, null, author), DescriptionAtTime = "Red cap",
    };

    /// <summary>Someone who is not identified, with an estimated age.</summary>
    public static FieldContactPersonInput Unidentified(
        int? low, int? high, FieldContactPersonRole role = FieldContactPersonRole.Contacted) => new()
    {
        Role = role, DescriptionAtTime = "Tall, green jacket", EstimatedAgeLow = low, EstimatedAgeHigh = high,
    };
}

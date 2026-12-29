using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Common;

public class LocationAddressTextTests
{
    /// <summary>Roadmap 1.12: part of a protected person's name would not be found in the copy, so a long description is cut between words.</summary>
    [Theory]
    [InlineData(465, "the house of Rhea…, Austin")]
    [InlineData(450, "the house of Rhea Complainanta, Austin")]
    public void A_description_too_long_to_copy_is_cut_between_words(int before, string end)
    {
        var description = new string('x', before - 1) + " the house of Rhea Complainanta";
        var location = new LocationFactory().Create(Guid.NewGuid(),
            new LocationContent { Kind = LocationKinds.DescribedPlace, PlaceDescription = description, City = "Austin" });

        var text = LocationAddressText.Format(location, PlaceWords.AsRecorded)!;

        Assert.InRange(text.Length, 1, LocationAddressText.MaxLength);
        Assert.EndsWith(" " + end, text);
    }

    /// <summary>Roadmap 1.12 PR 10: a point is two numbers, and a place known by its point alone is written with them, on a record and in a filing packet.</summary>
    [Fact]
    public void A_place_known_by_its_point_alone_is_written_with_its_numbers()
    {
        var location = new LocationFactory().Create(Guid.NewGuid(),
            new LocationContent { Kind = LocationKinds.CoordinatesOnly, City = "Plano", Latitude = 33.0198, Longitude = -96.6989 });

        Assert.Equal("33.0198,-96.6989, Plano", LocationAddressText.Format(location, PlaceWords.AsRecorded));
        Assert.Equal("33.0198,-96.6989, Plano", LocationAddressText.Format(LocationReadModel.From(location), PlaceWords.AsRecorded));
        Assert.Equal("33.0198,-96.6989, Plano", FilingPacketBuilder.FormatLocation(location));
    }
}

using Modules.Records.Application.Common;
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
}

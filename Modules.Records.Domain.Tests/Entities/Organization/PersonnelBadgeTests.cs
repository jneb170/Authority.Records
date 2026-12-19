using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Domain.Tests.Entities.Organization;

/// <summary>
/// Post-MVP item 1: a person's badge or ID number in the agency, which a report copies when it names them as an officer.
/// Kept trimmed, with inner spaces made one and letters in capitals; letters, digits, spaces and - / . # only, at most 20.
/// </summary>
public sealed class PersonnelBadgeTests
{
    private static Personnel NewPersonnel() => Personnel.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData(" 1234 ", "1234")]
    [InlineData("b-77", "B-77")]
    [InlineData("Unit  4 / 12.5 #3", "UNIT 4 / 12.5 #3")]
    public void A_badge_is_kept_tidy(string? typed, string? kept)
    {
        Assert.Equal(kept, Personnel.NormalizeBadgeNumber(typed));
    }

    [Theory]
    [InlineData("12345678901234567890X", "personnel.badge.length")]
    [InlineData("12<34>", "personnel.badge.characters")]
    [InlineData("12\t34", "personnel.badge.characters")]
    [InlineData("１２３", "personnel.badge.characters")]
    public void A_badge_with_anything_else_is_refused(string typed, string code)
    {
        Assert.Equal(code, Assert.Throws<DomainException>(() => Personnel.NormalizeBadgeNumber(typed)).Code);
    }

    [Fact]
    public void Setting_changing_and_clearing_a_badge_each_raise_one_event_with_the_wording()
    {
        var personnel = NewPersonnel();

        personnel.SetBadgeNumber("1234", "Oscar Officer");
        personnel.SetBadgeNumber(" 1234 ", "Oscar Officer"); // the same number: nothing to record
        personnel.SetBadgeNumber("b-77", "Oscar Officer");
        personnel.SetBadgeNumber(null);

        Assert.Null(personnel.BadgeNumber);
        Assert.Collection(personnel.DomainEvents.OfType<PersonnelBadgeChangedDomainEvent>(),
            e => Assert.Equal(((string?)null, (string?)"1234", "Oscar Officer: Badge or ID number set to 1234"), (e.PreviousBadgeNumber, e.BadgeNumber, e.Description)),
            e => Assert.Equal(("1234", (string?)"B-77", "Oscar Officer: Badge or ID number changed from 1234 to B-77"), (e.PreviousBadgeNumber, e.BadgeNumber, e.Description)),
            e => Assert.Equal(("B-77", (string?)null, "Badge or ID number B-77 cleared"), (e.PreviousBadgeNumber, e.BadgeNumber, e.Description)));
    }
}

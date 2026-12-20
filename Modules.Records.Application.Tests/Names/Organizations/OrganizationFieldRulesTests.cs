using FluentValidation;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;
using Modules.Records.Application.Names.Validators;
using Modules.Records.Application.Tests.Common;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Names.Organizations;

/// <summary>
/// An organization's type and closed date on the requests that carry them (roadmap 1.13, D2, D7): a known type in any letter
/// case, never on a person, and a closed date not after the agency's today.
/// </summary>
public sealed class OrganizationFieldRulesTests
{
    // 03:00 UTC on 2 March is still 1 March in Plano: the agency's today, not the UTC date.
    private static readonly DateTime UtcNow = new(2026, 3, 2, 3, 0, 0, DateTimeKind.Utc);
    private static readonly IValidator<CreateNameCommand> Create = new CreateNameCommandValidator(TestAgencyClocks.Central(UtcNow));
    private static readonly IValidator<SaveOrganizationDetailsCommand> Save = new SaveOrganizationDetailsCommandValidator(TestAgencyClocks.Central(UtcNow));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(OrganizationTypes.School)]
    [InlineData("financialinstitution")]
    [InlineData(" School ")]
    public void A_known_type_or_none_is_taken(string? type)
    {
        Assert.True(Create.Validate(Business() with { OrganizationType = type }).IsValid);
        Assert.True(Save.Validate(new SaveOrganizationDetailsCommand(Guid.NewGuid(), type, null, Guid.NewGuid())).IsValid);
    }

    [Theory]
    [InlineData("Bank")]
    [InlineData("Gang")]
    [InlineData("Schools")]
    public void An_unknown_type_is_refused_on_its_field(string type)
    {
        Assert.Contains(Create.Validate(Business() with { OrganizationType = type }).Errors,
            e => e.PropertyName == nameof(CreateNameCommand.OrganizationType));
        Assert.Contains(Save.Validate(new SaveOrganizationDetailsCommand(Guid.NewGuid(), type, null, Guid.NewGuid())).Errors,
            e => e.PropertyName == nameof(SaveOrganizationDetailsCommand.OrganizationType));
    }

    [Fact]
    public void A_person_has_no_type_and_no_premises()
    {
        var errors = Create.Validate(Person() with { OrganizationType = OrganizationTypes.Business, PremisesLocationId = Guid.NewGuid() }).Errors;

        Assert.Contains(errors, e => e.PropertyName == nameof(CreateNameCommand.OrganizationType));
        Assert.Contains(errors, e => e.PropertyName == nameof(CreateNameCommand.PremisesLocationId));
        Assert.True(Create.Validate(Business() with { PremisesLocationId = Guid.NewGuid() }).IsValid);
    }

    [Fact]
    public void The_closed_date_may_be_the_agencys_today_but_not_after_it()
    {
        Assert.True(Save.Validate(new SaveOrganizationDetailsCommand(Guid.NewGuid(), null, new DateOnly(2026, 3, 1), Guid.NewGuid())).IsValid);
        Assert.Contains(Save.Validate(new SaveOrganizationDetailsCommand(Guid.NewGuid(), null, new DateOnly(2026, 3, 2), Guid.NewGuid())).Errors,
            e => e.PropertyName == nameof(SaveOrganizationDetailsCommand.ClosedOn));
    }

    [Fact]
    public void A_save_needs_the_version_it_read()
        => Assert.Contains(Save.Validate(new SaveOrganizationDetailsCommand(Guid.NewGuid(), null, null, null)).Errors,
            e => e.PropertyName == nameof(SaveOrganizationDetailsCommand.ExpectedVersion));

    private static CreateNameCommand Person() => new(
        NameTypes.Person, "Smith", "John", null, null, null, null, null, null, null, null, null, null,
        null, null, null, null, null, IsCitizen: false, DeceasedDate: null);

    private static CreateNameCommand Business() => new(
        NameTypes.Business, "Acme Pawn", null, null, null, null, null, null, null, null, null, null, null,
        null, null, null, null, null, IsCitizen: false, DeceasedDate: null, PrimaryPhone: "972-555-0100");
}

using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Nibrs;

/// <summary>
/// A Texas Segment 9 line (roadmap 1.2, specification section 3) whose lists a client sent as null is
/// refused with a validation message, not an error in the save.
/// </summary>
public sealed class TexasSexOffenseLineValidatorTests
{
    private readonly AddTexasSexOffenseValidator _validator = new();

    [Fact]
    public void A_line_with_no_code_list_is_refused()
    {
        var result = _validator.Validate(new AddTexasSexOffenseCommand(Guid.NewGuid(), new TexasSexOffenseLine(1, 1, null!, null)));

        Assert.Contains(result.Errors, e => e.PropertyName == "Line.Codes");
    }

    [Fact]
    public void An_extended_block_with_a_null_list_is_refused()
    {
        var extended = new TexasSexOffenseDetails { Weapons = null!, Injuries = null!, OffenderSuspectedOfUsing = null!, BiasMotivations = null! };

        var result = _validator.Validate(new AddTexasSexOffenseCommand(Guid.NewGuid(), new TexasSexOffenseLine(1, 1, ["03"], extended)));

        Assert.Equal(
            ["Line.Extended.BiasMotivations", "Line.Extended.Injuries", "Line.Extended.OffenderSuspectedOfUsing", "Line.Extended.Weapons"],
            result.Errors.Select(e => e.PropertyName).Order().ToArray());
    }

    [Fact]
    public void An_extended_block_with_empty_lists_passes()
    {
        var result = _validator.Validate(new AddTexasSexOffenseCommand(Guid.NewGuid(),
            new TexasSexOffenseLine(1, 1, ["03"], new TexasSexOffenseDetails())));

        Assert.True(result.IsValid);
    }
}

using Modules.Records.Application.Incidents.Nibrs.Commands;

namespace Modules.Records.Application.Tests.Nibrs;

/// <summary>
/// The offense's property answer (roadmap 1.10N, D8 and D16): 1 = None, 8 = Unknown or nothing; anything else is a
/// validation message, before the domain's refusal.
/// </summary>
public sealed class SetOffensePropertyLossValidatorTests
{
    private readonly SetOffensePropertyLossValidator _validator = new();

    [Theory]
    [InlineData("1")]
    [InlineData("8")]
    [InlineData(" 1 ")]
    [InlineData(null)]
    [InlineData("")]
    public void None_unknown_or_no_answer_is_valid(string? answer) =>
        Assert.True(_validator.Validate(new SetOffensePropertyLossCommand(Guid.NewGuid(), Guid.NewGuid(), answer)).IsValid);

    [Theory]
    [InlineData("7")]
    [InlineData("5")]
    [InlineData("None")]
    [InlineData("81")]
    public void Any_other_answer_is_refused(string answer)
    {
        var result = _validator.Validate(new SetOffensePropertyLossCommand(Guid.NewGuid(), Guid.NewGuid(), answer));

        Assert.Equal(nameof(SetOffensePropertyLossCommand.PropertyLoss), Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public void The_incident_and_the_offense_are_required()
    {
        var result = _validator.Validate(new SetOffensePropertyLossCommand(Guid.Empty, Guid.Empty, "1"));

        Assert.Equal(
            [nameof(SetOffensePropertyLossCommand.IncidentId), nameof(SetOffensePropertyLossCommand.OffenseId)],
            result.Errors.Select(e => e.PropertyName).Order());
    }
}

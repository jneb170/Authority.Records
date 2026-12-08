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
        Assert.True(_validator.Validate(new SetOffensePropertyLossCommand(Guid.NewGuid(), Guid.NewGuid(), answer, null)).IsValid);

    [Theory]
    [InlineData("7")]
    [InlineData("5")]
    [InlineData("None")]
    [InlineData("81")]
    public void Any_other_answer_is_refused(string answer)
    {
        var result = _validator.Validate(new SetOffensePropertyLossCommand(Guid.NewGuid(), Guid.NewGuid(), answer, null));

        Assert.Equal(nameof(SetOffensePropertyLossCommand.PropertyLoss), Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public void The_incident_and_the_offense_are_required()
    {
        var result = _validator.Validate(new SetOffensePropertyLossCommand(Guid.Empty, Guid.Empty, "1", null));

        Assert.Equal(
            [nameof(SetOffensePropertyLossCommand.IncidentId), nameof(SetOffensePropertyLossCommand.OffenseId)],
            result.Errors.Select(e => e.PropertyName).Order());
    }

    // ---------------------------------------------------------------------
    // The drug types not seized (D10)
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData("E")]
    [InlineData("a, e")]
    [InlineData("A,E,X")]
    [InlineData("U")]
    [InlineData("")]
    public void Up_to_three_drug_types_with_none_are_valid(string drugs) =>
        Assert.True(_validator.Validate(new SetOffensePropertyLossCommand(Guid.NewGuid(), Guid.NewGuid(), "1", Split(drugs))).IsValid);

    [Theory]
    [InlineData("A,B,C,D", "at most 3")]
    [InlineData("Q", "A to P, U or X")]
    [InlineData("E,e", "once")]
    [InlineData("U,U", "once")]
    [InlineData("A,X", "two most important")]
    public void Drug_types_the_fbi_would_reject_are_refused(string drugs, string message)
    {
        var result = _validator.Validate(new SetOffensePropertyLossCommand(Guid.NewGuid(), Guid.NewGuid(), "1", Split(drugs)));

        var error = Assert.Single(result.Errors);
        Assert.Equal(nameof(SetOffensePropertyLossCommand.DrugTypesNotSeized), error.PropertyName);
        Assert.Contains(message, error.ErrorMessage);
    }

    [Theory]
    [InlineData("8")]
    [InlineData(null)]
    public void Drug_types_go_only_with_the_answer_none(string? answer)
    {
        var result = _validator.Validate(new SetOffensePropertyLossCommand(Guid.NewGuid(), Guid.NewGuid(), answer, ["E"]));

        Assert.Contains("1 = None", Assert.Single(result.Errors).ErrorMessage);
    }

    private static string[] Split(string drugs) => drugs.Split(',', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>The drug types an incident reports first (roadmap 1.10N, D7): up to two different codes, A to P or U.</summary>
public sealed class SetIncidentDrugPriorityValidatorTests
{
    private readonly SetIncidentDrugPriorityValidator _validator = new();

    [Theory]
    [InlineData("E,A")]
    [InlineData("p")]
    [InlineData("U")]
    [InlineData("")]
    public void Up_to_two_different_drug_types_or_none_are_valid(string drugs) =>
        Assert.True(_validator.Validate(new SetIncidentDrugPriorityCommand(Guid.NewGuid(), drugs.Split(',', StringSplitOptions.RemoveEmptyEntries))).IsValid);

    [Fact]
    public void No_choice_at_all_is_valid() =>
        Assert.True(_validator.Validate(new SetIncidentDrugPriorityCommand(Guid.NewGuid(), null)).IsValid);

    [Theory]
    [InlineData("A,B,C", "at most 2")]
    [InlineData("X", "reported by itself")]
    [InlineData("Q", "A to P or U")]
    [InlineData("E,e", "two different")]
    public void Anything_else_is_refused(string drugs, string message)
    {
        var result = _validator.Validate(new SetIncidentDrugPriorityCommand(Guid.NewGuid(), drugs.Split(',')));

        var error = Assert.Single(result.Errors);
        Assert.Equal(nameof(SetIncidentDrugPriorityCommand.DrugTypes), error.PropertyName);
        Assert.Contains(message, error.ErrorMessage);
    }

    [Fact]
    public void The_incident_is_required() =>
        Assert.Equal(nameof(SetIncidentDrugPriorityCommand.IncidentId),
            Assert.Single(_validator.Validate(new SetIncidentDrugPriorityCommand(Guid.Empty, [])).Errors).PropertyName);
}

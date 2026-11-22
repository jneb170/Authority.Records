using Modules.Records.Application.Involvements.Commands.RefreshReportPerson;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Involvements;

public sealed class ReportPersonValidatorTests
{
    private static readonly UpdateReportPersonCommandValidator Update = new();

    private static UpdateReportPersonCommand Command(int? low = null, int? high = null, string? description = null, Guid? id = null, Guid? role = null) =>
        new(id ?? Guid.NewGuid(), role ?? Guid.NewGuid(), true, low, high, description);

    [Fact]
    public void Update_AcceptsARange_OneNumber_OrNoAge()
    {
        Assert.True(Update.Validate(Command(20, 30)).IsValid);
        Assert.True(Update.Validate(Command(25)).IsValid);
        Assert.True(Update.Validate(Command(high: 25)).IsValid);
        Assert.True(Update.Validate(Command()).IsValid);
        Assert.True(Update.Validate(Command(0, PersonAge.Maximum)).IsValid);
    }

    [Theory]
    [InlineData(30, 20)]
    [InlineData(-1, null)]
    [InlineData(null, PersonAge.Maximum + 1)]
    public void Update_RejectsAnImpossibleAge(int? low, int? high)
    {
        Assert.False(Update.Validate(Command(low, high)).IsValid);
    }

    [Fact]
    public void Update_RejectsATooLongDescription_AndAMissingInvolvementOrRole()
    {
        Assert.False(Update.Validate(Command(description: new string('x', NameInvolvement.DescriptionMaxLength + 1))).IsValid);
        Assert.False(Update.Validate(Command(id: Guid.Empty)).IsValid);
        Assert.False(Update.Validate(Command(role: Guid.Empty)).IsValid);
    }

    [Fact]
    public void Update_MeasuresTheDescriptionAsStored_AfterTrimming()
    {
        var padded = "  " + new string('x', NameInvolvement.DescriptionMaxLength) + "   ";

        Assert.True(Update.Validate(Command(description: padded)).IsValid);
    }

    [Fact]
    public void Update_KeepsTheDescriptionOutOfItsText()
    {
        var text = Command(description: "Red hoodie with a skull").ToString();

        Assert.DoesNotContain("skull", text);
        Assert.Contains("StatementTaken", text);
    }

    [Fact]
    public void Refresh_RequiresTheInvolvement()
    {
        var validator = new RefreshReportPersonCommandValidator();

        Assert.True(validator.Validate(new RefreshReportPersonCommand(Guid.NewGuid())).IsValid);
        Assert.False(validator.Validate(new RefreshReportPersonCommand(Guid.Empty)).IsValid);
    }
}

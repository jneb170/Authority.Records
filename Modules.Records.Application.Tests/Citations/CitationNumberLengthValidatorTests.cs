using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.Citations.Validators;
using Modules.Records.Application.Tests.Common;

namespace Modules.Records.Application.Tests.Citations;

/// <summary>
/// A citation number is typed by the officer and its column is character varying(50): PostgreSQL refuses a longer
/// value, SQLite never did, so each command that carries the number has to refuse it first (roadmap 1.6D).
/// </summary>
public sealed class CitationNumberLengthValidatorTests
{
    [Theory]
    [InlineData(50, true)]
    [InlineData(51, false)]
    public async Task CreateCitation_RefusesANumberLongerThanItsColumn(int length, bool valid)
    {
        var command = new CreateCitationCommand("Speeding", DateTime.UtcNow.AddMinutes(-5), [], new string('C', length));

        var result = await new CreateCitationCommandValidator(TestAgencyClocks.Utc()).ValidateAsync(command);

        Assert.Equal(valid, result.IsValid);
        Assert.Equal(!valid, result.Errors.Any(e => e.PropertyName == nameof(CreateCitationCommand.CitationNum)));
    }

    [Theory]
    [InlineData(50, true)]
    [InlineData(51, false)]
    public async Task SaveCitationPage_RefusesANumberLongerThanItsColumn(int length, bool valid)
    {
        var command = new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: null,
            Description: "Speeding",
            IssueDate: DateTime.UtcNow.AddMinutes(-5),
            CourtId: null,
            CitationNum: new string('C', length));

        var result = await new SaveCitationPageCommandValidator(TestAgencyClocks.Utc()).ValidateAsync(command);

        Assert.Equal(valid, result.IsValid);
        Assert.Equal(!valid, result.Errors.Any(e => e.PropertyName == nameof(SaveCitationPageCommand.CitationNum)));
    }

    [Theory]
    [InlineData(50, true)]
    [InlineData(51, false)]
    public async Task UpdateCitationDetails_RefusesANumberLongerThanItsColumn(int length, bool valid)
    {
        var command = new UpdateCitationDetailsCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: null,
            Description: "Speeding",
            IssueDate: DateTime.UtcNow.AddMinutes(-5),
            CourtId: null,
            CitationNum: new string('C', length));

        var result = await new UpdateCitationDetailsCommandValidator(TestAgencyClocks.Utc()).ValidateAsync(command);

        Assert.Equal(valid, result.IsValid);
        Assert.Equal(!valid, result.Errors.Any(e => e.PropertyName == nameof(UpdateCitationDetailsCommand.CitationNum)));
    }
}

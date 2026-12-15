using FluentValidation;
using Modules.Records.Application.Tests.Common;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Validators;

namespace Modules.Records.Application.Tests.Arrests;

public sealed class SaveArrestPageCommandValidatorTests
{
    private readonly IValidator<SaveArrestPageCommand> _validator = new SaveArrestPageCommandValidator(TestAgencyClocks.Utc());

    [Fact]
    public async Task Validate_WithValidPayload_IsValid()
    {
        var command = new SaveArrestPageCommand(
            ArrestId: Guid.NewGuid(),
            NameId: Guid.NewGuid(),
            ArrestedAt: DateTime.UtcNow.AddMinutes(-5),
            ArrestTypeId: null,
            ArrestNum: "AR-100",
            IncidentIdsToAdd: [Guid.NewGuid()],
            IncidentIdsToRemove: [Guid.NewGuid()],
            ChargeIdsToAdd: [Guid.NewGuid()],
            ChargeIdsToRemove: [Guid.NewGuid()], ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task Validate_WithEmptyNameId_IsInvalid()
    {
        var command = new SaveArrestPageCommand(
            ArrestId: Guid.NewGuid(),
            NameId: Guid.Empty,
            ArrestedAt: DateTime.UtcNow.AddMinutes(-5),
            ArrestTypeId: null,
            ArrestNum: "AR-100", ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(command.NameId));
    }

    [Fact]
    public async Task Validate_WithPrimaryIncidentInRemoveSet_IsInvalid()
    {
        var primaryId = Guid.NewGuid();
        var command = new SaveArrestPageCommand(
            ArrestId: Guid.NewGuid(),
            NameId: Guid.NewGuid(),
            ArrestedAt: DateTime.UtcNow.AddMinutes(-5),
            ArrestTypeId: null,
            ArrestNum: "AR-100",
            PrimaryIncidentId: primaryId,
            IncidentIdsToRemove: [primaryId], ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(command.IncidentIdsToRemove));
    }
}

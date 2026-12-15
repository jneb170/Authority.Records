using FluentValidation;
using Modules.Records.Application.Tests.Common;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Validators;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Tests.Citations;

public sealed class SaveCitationPageCommandValidatorTests
{
    private readonly IValidator<SaveCitationPageCommand> _validator = new SaveCitationPageCommandValidator(TestAgencyClocks.Utc());

    [Fact]
    public async Task Validate_WithValidPayload_IsValid()
    {
        var command = new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: Guid.NewGuid(),
            Description: "Updated citation",
            IssueDate: DateTime.UtcNow.AddMinutes(-5),
            CourtId: null,
            CitationNum: "CT-100",
            AtTimeOfName: new NameSnapshotInput("Person", "Driver", "Jamie"),
            OfficerProfile: new CitationOfficerProfileInput(Guid.NewGuid(), 1234, "Officer Riley", "Officer", "B-42", "U-7"),
            TexasDetails: new CitationTexasDetailsInput("DKT-77", "2"),
            OffenseDetails: new CitationOffenseDetailsInput(Guid.NewGuid(), "545.351", Guid.NewGuid(), "Speeding", 72, 55, Guid.NewGuid(), "Unsafe speed", "IH-35", DateTime.UtcNow.AddDays(14), Guid.NewGuid(), DateTime.UtcNow.Date, "Officer Riley", "Jamie Driver", "Bond accepted", "RCPT-12"),
            ViolationFlags: [Modules.Records.Domain.Common.Violations.ViolationFlagKey.NoSignal],
            Vehicle: new CitationVehicleInput("TX-ABC123", Guid.NewGuid(), 2025, 2022, "Ford", "SUV", "Blue", true, false),
            IncidentIdsToAdd: [Guid.NewGuid()],
            IncidentIdsToRemove: [Guid.NewGuid()],
            ChargeIdsToAdd: [Guid.NewGuid()],
            ChargeIdsToRemove: [Guid.NewGuid()], ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task Validate_WithFutureIssueDate_IsInvalid()
    {
        var command = new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: null,
            Description: "Updated citation",
            IssueDate: DateTime.UtcNow.AddMinutes(5),
            CourtId: null,
            CitationNum: "CT-100", ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(command.IssueDate));
    }

    [Fact]
    public async Task Validate_WithAtTimeOfNameMissingLastName_IsInvalid()
    {
        var command = new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: Guid.NewGuid(),
            Description: "Updated citation",
            IssueDate: DateTime.UtcNow.AddMinutes(-5),
            CourtId: null,
            CitationNum: "CT-100",
            AtTimeOfName: new NameSnapshotInput("Person", string.Empty), ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == "AtTimeOfName.LastOrBusinessName");
    }

    [Fact]
    public async Task Validate_WithOfficerProfileMissingOfficerName_IsInvalid()
    {
        var command = new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: Guid.NewGuid(),
            Description: "Updated citation",
            IssueDate: DateTime.UtcNow.AddMinutes(-5),
            CourtId: null,
            CitationNum: "CT-100",
            OfficerProfile: new CitationOfficerProfileInput(Guid.NewGuid(), 1234, string.Empty), ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == "OfficerProfile.OfficerName");
    }

    [Fact]
    public async Task Validate_WithTexasDetailsOverlongDocket_IsInvalid()
    {
        var command = new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: Guid.NewGuid(),
            Description: "Updated citation",
            IssueDate: DateTime.UtcNow.AddMinutes(-5),
            CourtId: null,
            CitationNum: "CT-100",
            TexasDetails: new CitationTexasDetailsInput(new string('D', 51)), ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == "TexasDetails.DocketNumber");
    }

    [Fact]
    public async Task Validate_WithOffenseDetailsOverlongSection_IsInvalid()
    {
        var command = new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: Guid.NewGuid(),
            Description: "Updated citation",
            IssueDate: DateTime.UtcNow.AddMinutes(-5),
            CourtId: null,
            CitationNum: "CT-100",
            OffenseDetails: new CitationOffenseDetailsInput(ViolationSection: new string('S', 51)), ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == "OffenseDetails.ViolationSection");
    }

    [Theory]
    [InlineData("Robot", null, null, 0, "AtTimeOfName.NameType")]
    [InlineData("Person", -5, null, 0, "AtTimeOfName.HeightInches")]
    [InlineData("Person", null, "12-345", 0, "AtTimeOfName.SocialSecurityNumber")]
    [InlineData("Person", null, null, 3, "AtTimeOfName.DateOfBirth")]
    public async Task Validate_WithASnapshotOutsideTheNamesRules_IsInvalid(string nameType, int? heightInches, string? ssn, int birthDaysAhead, string property)
    {
        // 1.25 slice C: the defendant as they were holds what a name holds, as the page's inputs bounded it.
        var command = new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: null,
            Description: "Updated citation",
            IssueDate: DateTime.UtcNow.AddMinutes(-5),
            CourtId: null,
            CitationNum: "CT-100",
            AtTimeOfName: new NameSnapshotInput(nameType, "Driver", "Jamie",
                HeightInches: heightInches,
                SocialSecurityNumber: ssn,
                DateOfBirth: birthDaysAhead > 0 ? DateTime.UtcNow.Date.AddDays(birthDaysAhead) : null), ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == property);
    }

    [Fact]
    public async Task Validate_WithOverlongCitationNumber_IsInvalid()
    {
        var command = new SaveCitationPageCommand(
            CitationId: Guid.NewGuid(),
            DefendantNameId: null,
            Description: "Updated citation",
            IssueDate: DateTime.UtcNow.AddMinutes(-5),
            CourtId: null,
            CitationNum: new string('9', 51), ExpectedVersion: Guid.NewGuid());

        var result = await _validator.ValidateAsync(command);

        Assert.Contains(result.Errors, error => error.PropertyName == nameof(command.CitationNum));
    }
}

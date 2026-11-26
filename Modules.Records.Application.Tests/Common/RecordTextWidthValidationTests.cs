using FluentValidation.Results;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.UpdateArrestDetails;
using Modules.Records.Application.Arrests.Validators;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.Citations.Validators;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Tests.Common;

/// <summary>
/// 1.25 PR 6: every text an arrest or citation create or save takes is refused when it is wider than its column, as a
/// validation error on the field, not a database error (a 500 on SQL Server and PostgreSQL; SQLite does not enforce
/// widths, so the integration tests would not see it). A value exactly as wide as its column is saved.
/// </summary>
public sealed class RecordTextWidthValidationTests
{
    private static string Text(int length) => new('x', length);
    private static readonly DateTime Earlier = DateTime.UtcNow.AddHours(-1);

    private static void AssertRefused(ValidationResult result, string property) =>
        Assert.Contains(result.Errors, e => e.PropertyName == property);

    [Fact]
    public async Task ArrestNumbers_AreNoWiderThanTheirColumn_OnCreateAndSave()
    {
        var create = new CreateArrestCommandValidator(TestAgencyClocks.Utc());
        var save = new SaveArrestPageCommandValidator(TestAgencyClocks.Utc());
        CreateArrestCommand Create(int length) => new(Guid.NewGuid(), Earlier, [], ArrestNum: Text(length));
        SaveArrestPageCommand Save(int length) => new(Guid.NewGuid(), Guid.NewGuid(), Earlier, null, Text(length));

        Assert.True((await create.ValidateAsync(Create(50))).IsValid);
        AssertRefused(await create.ValidateAsync(Create(51)), "ArrestNum");
        Assert.True((await save.ValidateAsync(Save(50))).IsValid);
        AssertRefused(await save.ValidateAsync(Save(51)), "ArrestNum");

        // The details-only update, which no page sends today, has the same rules.
        var update = new UpdateArrestDetailsCommandValidator(TestAgencyClocks.Utc());
        AssertRefused(await update.ValidateAsync(new UpdateArrestDetailsCommand(Guid.NewGuid(), Guid.NewGuid(), Earlier, null, Text(51))), "ArrestNum");
        AssertRefused(await update.ValidateAsync(new UpdateArrestDetailsCommand(Guid.NewGuid(), Guid.NewGuid(), Earlier, null, "AR-1",
            AtTimeOfName: new NameSnapshotInput("Person", "Driver", Text(101)))), "AtTimeOfName.FirstName");
    }

    [Fact]
    public async Task CitationNumbers_AreNoWiderThanTheirColumn_OnCreateAndBothSaves()
    {
        var create = new CreateCitationCommandValidator(TestAgencyClocks.Utc());
        var save = new SaveCitationPageCommandValidator(TestAgencyClocks.Utc());
        var update = new UpdateCitationDetailsCommandValidator(TestAgencyClocks.Utc());

        Assert.True((await create.ValidateAsync(new CreateCitationCommand("Speeding", Earlier, [], CitationNum: Text(50)))).IsValid);
        AssertRefused(await create.ValidateAsync(new CreateCitationCommand("Speeding", Earlier, [], CitationNum: Text(51))), "CitationNum");
        AssertRefused(await save.ValidateAsync(new SaveCitationPageCommand(Guid.NewGuid(), null, "Speeding", Earlier, null, Text(51))), "CitationNum");
        AssertRefused(await update.ValidateAsync(new UpdateCitationDetailsCommand(Guid.NewGuid(), null, "Speeding", Earlier, null, Text(51))), "CitationNum");
    }

    /// <summary>The defendant as they were is held to what the arrestee is: a name's rules and the snapshot's widths.</summary>
    [Fact]
    public async Task ACitationsDefendantSnapshot_IsHeldToTheNamesRules_OnBothSaves()
    {
        var save = new SaveCitationPageCommandValidator(TestAgencyClocks.Utc());
        var update = new UpdateCitationDetailsCommandValidator(TestAgencyClocks.Utc());
        var cases = new (NameSnapshotInput Snapshot, string Property)[]
        {
            (new NameSnapshotInput("Person", Text(251), "Jamie"), "AtTimeOfName.LastOrBusinessName"),
            (new NameSnapshotInput("Person", "Driver", Text(101)), "AtTimeOfName.FirstName"),
            (new NameSnapshotInput("Person", "Driver", "Jamie", DriversLicenseNumber: Text(51)), "AtTimeOfName.DriversLicenseNumber"),
            (new NameSnapshotInput("Person", "Driver", "Jamie", PrimaryPhone: Text(26)), "AtTimeOfName.PrimaryPhone"),
            (new NameSnapshotInput("Person", "Driver", "Jamie", FbiNumber: Text(21)), "AtTimeOfName.FbiNumber"),
            (new NameSnapshotInput("Individual", "Driver", "Jamie"), "AtTimeOfName.NameType"),
            // A valid number padded past the column's 11 characters: the pattern reads it trimmed, the column does not.
            (new NameSnapshotInput("Person", "Driver", "Jamie", SocialSecurityNumber: " 123-45-6789 "), "AtTimeOfName.SocialSecurityNumber"),
            (new NameSnapshotInput("Person", "Driver", "Jamie", PrimaryAddress: new NameSnapshotAddressDto(null, null, Text(501))), "AtTimeOfName.PrimaryAddress.Address"),
        };

        foreach (var (snapshot, property) in cases)
        {
            AssertRefused(await save.ValidateAsync(new SaveCitationPageCommand(Guid.NewGuid(), null, "Speeding", Earlier, null, "CT-1", AtTimeOfName: snapshot)), property);
            AssertRefused(await update.ValidateAsync(new UpdateCitationDetailsCommand(Guid.NewGuid(), null, "Speeding", Earlier, null, "CT-1", AtTimeOfName: snapshot)), property);
        }

        var valid = new NameSnapshotInput("Person", "Driver", "Jamie", SocialSecurityNumber: "123-45-6789");
        Assert.True((await save.ValidateAsync(new SaveCitationPageCommand(Guid.NewGuid(), null, "Speeding", Earlier, null, "CT-1", AtTimeOfName: valid))).IsValid);
    }

    /// <summary>The details-only update had no field rules; it now has the full save's for what it sends.</summary>
    [Fact]
    public async Task TheCitationDetailsUpdate_BoundsTheOfficerTheVehicleAndTheTexasDetails()
    {
        var update = new UpdateCitationDetailsCommandValidator(TestAgencyClocks.Utc());
        UpdateCitationDetailsCommand With(CitationOfficerProfileInput? officer = null, CitationVehicleInput? vehicle = null, CitationTexasDetailsInput? texas = null) =>
            new(Guid.NewGuid(), null, "Speeding", Earlier, null, "CT-1", OfficerProfile: officer, Vehicle: vehicle, TexasDetails: texas);

        AssertRefused(await update.ValidateAsync(With(officer: new CitationOfficerProfileInput(null, null, "Officer Riley", Text(101), null, null))), "OfficerProfile.Title");
        AssertRefused(await update.ValidateAsync(With(vehicle: new CitationVehicleInput(Text(21), null, null, null, null, null, null, false, false))), "Vehicle.PlateNumber");
        AssertRefused(await update.ValidateAsync(With(texas: new CitationTexasDetailsInput(null, Text(26)))), "TexasDetails.PageNumber");
        Assert.True((await update.ValidateAsync(With(
            new CitationOfficerProfileInput(null, null, "Officer Riley", "Officer", "B-42", "U-7"),
            new CitationVehicleInput("TX-ABC123", null, 2025, 2022, "Ford", "SUV", "Blue", true, false),
            new CitationTexasDetailsInput("DKT-77", "2")))).IsValid);
    }
}

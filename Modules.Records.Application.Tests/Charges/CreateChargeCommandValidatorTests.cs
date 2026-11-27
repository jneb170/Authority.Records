using Modules.Records.Domain.Common;
using FluentValidation;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Charges.Commands.CreateCharge;

namespace Modules.Records.Application.Tests.Charges;

public sealed class CreateChargeCommandValidatorTests
{
    private static readonly Guid AgencyId = Guid.NewGuid();
    private readonly RecordPageSaveTestDbContext _db = RecordPageSaveTestDbContextFactory.Create();
    private readonly IValidator<CreateChargeCommand> _validator;

    public CreateChargeCommandValidatorTests() =>
        _validator = new CreateChargeCommandValidator(new SameContext(_db), new TestTenantProvider(Guid.NewGuid(), AgencyId, Guid.NewGuid()));

    /// <summary>Hands out the test's own context, which the test disposes.</summary>
    private sealed class SameContext(Modules.Records.Application.Abstractions.IApplicationDbContext db)
        : Modules.Records.Application.Abstractions.IApplicationDbContextFactory
    {
        public Modules.Records.Application.Abstractions.ApplicationDbContextLease Create() => new(db, ownsContext: false);
    }

    [Theory]
    [InlineData(OffenseLevel.ClassCMisdemeanor, false)]
    [InlineData(OffenseLevel.StateJailFelony, false)]
    [InlineData(OffenseLevel.MisdemeanorUnspecified, true)]
    [InlineData(OffenseLevel.FelonyUnspecified, true)]
    public async Task Validate_InAgencyOutsideTexas_AllowsOnlyFelonyOrMisdemeanor(OffenseLevel level, bool valid)
    {
        _db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), AgencyId, ConfigurationKeys.AgencyState, "CA"));
        await _db.SaveChangesAsync();

        var result = await _validator.ValidateAsync(
            new CreateChargeCommand("Disturbing the Peace", "Part II", "Group B", "Society", "90C", level, false));

        Assert.Equal(valid, result.IsValid);
        if (!valid)
            Assert.Contains("Texas offense level", Assert.Single(result.Errors).ErrorMessage);
    }

    [Fact]
    public async Task Validate_WithRequiredFields_IsValid()
    {
        var command = new CreateChargeCommand(
            "Public Intoxication",
            "Part II",
            "Group B",
            "Society",
            "90Z",
            OffenseLevel.ClassCMisdemeanor,
            true);

        var result = await _validator.ValidateAsync(command);

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task Validate_WithoutOffenseName_IsInvalid()
    {
        var command = new CreateChargeCommand(
            string.Empty,
            "Part II",
            "Group B",
            "Society",
            "90Z",
            OffenseLevel.ClassCMisdemeanor,
            true);

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(command.OffenseName));
    }

    [Theory]
    [InlineData("1234567", "PC")]
    [InlineData("1234567A", "PC")]
    [InlineData("12345678", "P.C.")]
    public async Task Validate_WithMalformedDpsCodeOrStatute_IsInvalid(string dpsCode, string statute)
    {
        var command = new CreateChargeCommand(
            "Local Ordinance",
            "Part II",
            "Group B",
            "Society",
            "90Z",
            OffenseLevel.ClassCMisdemeanor,
            true,
            StatuteCode: statute,
            StatuteCitation: "1.01",
            DpsOffenseCode: dpsCode);

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task Validate_WithStatuteAndDpsCode_IsValid()
    {
        var command = new CreateChargeCommand(
            "Burglary of Habitation",
            "Part I",
            "Group A",
            "Property",
            "220",
            OffenseLevel.SecondDegreeFelony,
            false,
            StatuteCode: "PC",
            StatuteCitation: "30.02(c)(2)",
            DpsOffenseCode: "22990002");

        Assert.True((await _validator.ValidateAsync(command)).IsValid);
    }

    [Fact]
    public async Task Validate_TrafficChargeWithoutNibrsClassification_IsValid()
    {
        // NIBRS does not collect traffic offenses other than DUI (#126).
        var command = new CreateChargeCommand(
            "Driving Without License", string.Empty, string.Empty, string.Empty, string.Empty,
            OffenseLevel.ClassCMisdemeanor, true);

        Assert.True((await _validator.ValidateAsync(command)).IsValid);
    }

    [Theory]
    [InlineData("90A", "Group B", "Property", "UcrCode")]   // retired 2021
    [InlineData("13X", "Group A", "Person", "UcrCode")]     // not a code
    [InlineData("26H", "Group A", "Society", "UcrCode")]    // federal and tribal agencies only
    [InlineData("13A", "Group B", "Person", "NibrsGroup")]
    [InlineData("13C", "Group A", "Society", "CrimeAgainst")]
    [InlineData("", "Group B", "", "NibrsGroup")]           // no code, so no group
    [InlineData("", "", "Society", "CrimeAgainst")]
    public async Task Validate_WithInconsistentNibrsClassification_IsInvalid(string code, string group, string crimeAgainst, string property)
    {
        var command = new CreateChargeCommand(
            "Local Charge", "Part II", group, crimeAgainst, code, OffenseLevel.ClassBMisdemeanor, false);

        var result = await _validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == property);
    }

    [Theory]
    [InlineData("90Z", "Group B", "Person")]
    [InlineData("90Z", "Group B", "Property")]
    [InlineData("13C", "Group A", "Person")]
    public async Task Validate_WithConsistentNibrsClassification_IsValid(string code, string group, string crimeAgainst)
    {
        var command = new CreateChargeCommand(
            "Local Charge", "Part II", group, crimeAgainst, code, OffenseLevel.ClassBMisdemeanor, false);

        Assert.True((await _validator.ValidateAsync(command)).IsValid);
    }
}

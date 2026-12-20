using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Validators;
using Modules.Records.Application.Tests.Common;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Tests.Names;

/// <summary>The decision table for the duplicate check on create (issue #128) and its settings.</summary>
public sealed class NameCreateDuplicateCheckTests
{
    private static readonly Guid Texas = Guid.NewGuid();
    private static readonly DateTime Dob = new(1994, 3, 12);

    private static NameMatchProfile Carter(
        string last = "Carter", string? first = "Marcus", DateTime? dob = null, string? dl = "41872256",
        Guid? dlState = null, string? fbi = null, string? ssn = null, bool unidentified = false) => new()
    {
        NameType = NameTypes.Person,
        LastOrBusinessName = last,
        FirstName = first,
        DateOfBirth = dob,
        DriversLicenseNumber = dl,
        DriversLicenseStateId = dlState,
        FbiNumber = fbi,
        SocialSecurityNumber = ssn,
        IsUnidentified = unidentified
    };

    private static NameCreateMatchAction Action(
        NameMatchProfile probe, NameMatchProfile existing, bool identifierBlocks = true, bool strongNeedsReason = false) =>
        NameCreateDuplicateCheck.ActionFor(NameMatcher.Compare(probe, existing), identifierBlocks, strongNeedsReason);

    private static readonly NameMatchProfile Existing = Carter(dob: Dob, dlState: Texas);

    [Fact]
    public void SameLicenceAndState_WithTheSameName_Blocks() =>
        Assert.Equal(NameCreateMatchAction.Block, Action(Carter(dob: Dob, dlState: Texas), Existing));

    [Fact]
    public void SameLicenceAndState_WithTheSameName_NeedsAReason_WhenTheAgencyAllowsOverride() =>
        Assert.Equal(NameCreateMatchAction.ConfirmWithReason, Action(Carter(dob: Dob, dlState: Texas), Existing, identifierBlocks: false));

    [Fact]
    public void SameFbiNumber_WithTheSameName_Blocks() =>
        Assert.Equal(NameCreateMatchAction.Block,
            Action(Carter(dl: null, fbi: "123456AB7"), Carter(dl: null, fbi: "123456-ab7")));

    [Fact]
    public void SameLicence_WithAConflictingDateOfBirth_NeedsAReason() =>
        Assert.Equal(NameCreateMatchAction.ConfirmWithReason, Action(Carter(dob: new DateTime(1971, 8, 2), dlState: Texas), Existing));

    [Fact]
    public void SameLicence_WithAnotherName_NeedsAReason() =>
        Assert.Equal(NameCreateMatchAction.ConfirmWithReason, Action(Carter("Okafor", "Chidi", dlState: Texas), Existing));

    [Fact]
    public void SameLicence_OnAnUnidentifiedEntry_NeedsAReason() =>
        Assert.Equal(NameCreateMatchAction.ConfirmWithReason, Action(Carter("Doe", "John", dlState: Texas, unidentified: true), Existing));

    [Fact]
    public void SameSsn_NeverBlocks_ButNeedsAReason() =>
        Assert.Equal(NameCreateMatchAction.ConfirmWithReason,
            Action(Carter(dl: null, dob: Dob, ssn: "212-55-1234"), Carter(dl: null, dob: Dob, ssn: "212551234")));

    [Fact]
    public void SameNameAndDob_AsksForConfirmation_OrAReasonWhenTheAgencySaysSo()
    {
        var probe = Carter(dl: null, dob: Dob);
        Assert.Equal(NameCreateMatchAction.Confirm, Action(probe, Existing));
        Assert.Equal(NameCreateMatchAction.ConfirmWithReason, Action(probe, Existing, strongNeedsReason: true));
    }

    [Fact]
    public void ModerateAndWeakMatches_DoNotStopTheCreate()
    {
        Assert.Equal(NameCreateMatchAction.None, Action(Carter("Karter", dl: null, dob: Dob), Existing)); // sound-alike
        Assert.Equal(NameCreateMatchAction.None, Action(Carter(dl: null), Existing));                     // no date of birth
        Assert.Equal(NameCreateMatchAction.None, Action(Carter("Jones", "Alan", dl: null, dob: Dob), Existing));
        Assert.Equal(NameCreateMatchAction.None, Action(Carter(dl: "41872256", dlState: Guid.NewGuid()), Carter(dlState: Texas))); // other state
    }

    [Fact]
    public void Settings_DefaultToTheConservativeChoice_AndAnUnknownValueBlocks()
    {
        Assert.True(NameDuplicateIdentifierModes.Blocks(null));
        Assert.True(NameDuplicateIdentifierModes.Blocks("Nonsense"));
        Assert.False(NameDuplicateIdentifierModes.Blocks(" RequireReason "));
        Assert.False(NameDuplicateStrongMatchModes.RequiresReason(null));
        Assert.True(NameDuplicateStrongMatchModes.RequiresReason("RequireReason"));
    }

    [Fact]
    public void SettingValidator_AcceptsOnlyTheKnownModes()
    {
        var set = new SetAgencyConfigurationCommandValidator();
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.NameDuplicateIdentifierMatch, "Block")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.NameDuplicateIdentifierMatch, "RequireReason")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.NameDuplicateIdentifierMatch, "Off")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.NameDuplicateStrongMatch, "Confirm")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.NameDuplicateStrongMatch, "RequireReason")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.NameDuplicateStrongMatch, "Off")).IsValid);
    }

    [Fact]
    public void CreateValidator_LimitsTheReason()
    {
        var validator = new CreateNameCommandValidator(TestAgencyClocks.Central(DateTime.UtcNow));
        CreateNameCommand Command(string? reason) => new(
            NameTypes.Person, "Carter", "Marcus", null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null, NotDuplicateReason: reason);

        Assert.True(validator.Validate(Command("Twin brother")).IsValid);
        Assert.False(validator.Validate(Command(new string('x', CreateNameCommand.MaxNotDuplicateReasonLength + 1))).IsValid);
    }

    [Fact]
    public void AnOrganization_IsNeverBlocked_TheSameNameOrEmployerNumberAtItsPremisesAsksToConfirm()
    {
        var store = Guid.NewGuid();
        NameMatchProfile Org(string name, string? fein = null) => new()
        {
            NameType = NameTypes.Business,
            LastOrBusinessName = name,
            LocationIds = [store],
            OrganizationIdentifiers = fein is null ? [] : [new NameMatchOrganizationIdentifier(OrganizationIdentifierTypes.Fein, fein, null)]
        };

        Assert.Equal(NameCreateMatchAction.Confirm, Action(Org("Walgreen Co."), Org("Walgreens #4412")));
        Assert.Equal(NameCreateMatchAction.Confirm, Action(Org("Duane Reade", "361924025"), Org("Walgreens", "36-1924025")));
        Assert.Equal(NameCreateMatchAction.ConfirmWithReason,
            Action(Org("Walgreens", "361924025"), Org("Walgreens", "361924025"), strongNeedsReason: true));
    }
}

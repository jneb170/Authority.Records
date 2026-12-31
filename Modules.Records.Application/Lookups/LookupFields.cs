using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentValidation;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>
/// What a lookup asks by (roadmap 1G.1, D1): the fields of the six kinds, of which one lookup fills in its own kind's (<see cref="LookupFieldRules"/>). Every one is left out
/// of every audit row, and not even tokenised there (D34): the lookup log's own tokens are what the agency's coordinator searches. It prints nothing of itself.
/// </summary>
public sealed record LookupFields
{
    [AuditRedact(AuditMask.Omit)] public string? LastName { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? FirstName { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? MiddleName { get; init; }
    [AuditRedact(AuditMask.Omit)] public DateOnly? DateOfBirth { get; init; }

    /// <summary>NCIC's code (SEX).</summary>
    [AuditRedact(AuditMask.Omit)] public string? Sex { get; init; }

    /// <summary>NCIC's code (RAC).</summary>
    [AuditRedact(AuditMask.Omit)] public string? Race { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? SocialSecurityNumber { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? FbiNumber { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? StateIdNumber { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? DriversLicenseNumber { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? DriversLicenseState { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? PlateNumber { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? PlateState { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? Vin { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? SerialNumber { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? OwnerAppliedNumber { get; init; }

    /// <summary>NCIC's code for a gun's make (MAK).</summary>
    [AuditRedact(AuditMask.Omit)] public string? GunMake { get; init; }

    /// <summary>NCIC's code for an article's type (TYP).</summary>
    [AuditRedact(AuditMask.Omit)] public string? ArticleType { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? BoatRegistrationNumber { get; init; }
    [AuditRedact(AuditMask.Omit)] public string? HullNumber { get; init; }

    public override string ToString() => "(what was asked)";

    /// <summary>As the ask carries it and the log keeps it: names in capitals with single spaces, numbers as their letters and digits, empty ones left out.</summary>
    public LookupFields Normalized() => new()
    {
        LastName = Name(LastName),
        FirstName = Name(FirstName),
        MiddleName = Name(MiddleName),
        DateOfBirth = DateOfBirth,
        Sex = Name(Sex),
        Race = Name(Race),
        SocialSecurityNumber = PropertyNumbers.Normalize(SocialSecurityNumber),
        FbiNumber = PropertyNumbers.Normalize(FbiNumber),
        StateIdNumber = PropertyNumbers.Normalize(StateIdNumber),
        DriversLicenseNumber = PropertyNumbers.Normalize(DriversLicenseNumber),
        DriversLicenseState = Name(DriversLicenseState),
        PlateNumber = VehicleNumbers.NormalizePlate(PlateNumber),
        PlateState = Name(PlateState),
        Vin = VehicleNumbers.NormalizeVin(Vin),
        SerialNumber = PropertyNumbers.Normalize(SerialNumber),
        OwnerAppliedNumber = PropertyNumbers.Normalize(OwnerAppliedNumber),
        GunMake = Name(GunMake),
        ArticleType = Name(ArticleType),
        BoatRegistrationNumber = PropertyNumbers.Normalize(BoatRegistrationNumber),
        HullNumber = PropertyNumbers.Normalize(HullNumber),
    };

    private static string? Name(string? value)
    {
        var parts = value?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: > 0 } ? string.Join(' ', parts).ToUpperInvariant() : null;
    }

    /// <summary>
    /// Each identifier in it, with the kind it is tokenized as (D11). A number goes by itself, as the audit trail tokenizes one, and its state beside it is in what is
    /// encrypted. Called on the normal form.
    /// </summary>
    public IReadOnlyList<(AuditIdentifier Kind, string Value)> Identifiers()
    {
        var found = new List<(AuditIdentifier, string)>();
        if (LastName is not null && DateOfBirth is { } born)
            found.Add((AuditIdentifier.SurnameAndBirthDate, SurnameAndBirthDate(LastName, born)));
        Add(AuditIdentifier.SocialSecurityNumber, SocialSecurityNumber);
        Add(AuditIdentifier.FbiNumber, FbiNumber);
        Add(AuditIdentifier.StateIdNumber, StateIdNumber);
        Add(AuditIdentifier.DriversLicenseNumber, DriversLicenseNumber);
        Add(AuditIdentifier.PlateNumber, PlateNumber);
        Add(AuditIdentifier.SerialNumber, Vin);
        Add(AuditIdentifier.SerialNumber, SerialNumber);
        Add(AuditIdentifier.SerialNumber, OwnerAppliedNumber);
        Add(AuditIdentifier.BoatNumber, BoatRegistrationNumber);
        Add(AuditIdentifier.BoatNumber, HullNumber);
        return found;

        void Add(AuditIdentifier kind, string? value)
        {
            if (value is not null)
                found.Add((kind, value));
        }
    }

    /// <summary>The two as one value to tokenize, so neither can be tested by itself.</summary>
    public static string SurnameAndBirthDate(string surname, DateOnly born) => $"{surname}{born:yyyyMMdd}";
}

/// <summary>What a lookup's row keeps encrypted (D11): the fields, the typed reason and whom it was run for where they have no account. It prints nothing of itself.</summary>
public sealed record LookupAskedText(LookupFields Fields, string? Reason, string? RunForName)
{
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    public static LookupAskedText From(ReadOnlySpan<byte> bytes) =>
        JsonSerializer.Deserialize<LookupAskedText>(bytes, Json) ?? throw new InvalidOperationException("What was asked could not be read.");

    public override string ToString() => "(what was asked)";
}

/// <summary>
/// The rules of each kind's fields (D1; the specification, "Asking, step by step"): what identifies the person or thing, once, and nothing of another kind. A VIN that is not
/// a modern one is asked as typed: old vehicles have short ones, and the screen warns.
/// </summary>
public sealed partial class LookupFieldRules : AbstractValidator<LookupFields>
{
    private const int NameMaxLength = 50;
    private static readonly DateOnly EarliestBirth = new(1875, 1, 1);

    /// <param name="agencyHas">Whether the agency's own picklist of the type holds the code in use: the product's tables lag the state's manual, which is the authority.</param>
    public LookupFieldRules(LookupKind kind, TimeProvider clock, Func<string, string, CancellationToken, Task<bool>> agencyHas)
    {
        // Of another kind: refused and named, so that nothing typed is left out of the search without a word.
        foreach (var (name, read) in All.Where(f => !FieldsOf(kind).Contains(f.Name)))
            RuleFor(f => f).Must(f => read(f) is null).OverridePropertyName(name)
                .WithMessage("This kind of lookup does not ask by this. Take it out.");

        switch (kind)
        {
            case LookupKind.Person:
                OneWay(f => HasName(f) || f.DateOfBirth is not null, f => Count(f.SocialSecurityNumber, f.FbiNumber, f.StateIdNumber, f.DriversLicenseNumber),
                    nameof(LookupFields.LastName), "Enter a name with a date of birth, or one number.");
                NameWithBirthDate();
                With(f => f.DriversLicenseNumber, f => f.DriversLicenseState, nameof(LookupFields.DriversLicenseState), "Choose the state that issued the license.");
                break;
            case LookupKind.Driver:
                OneWay(f => HasName(f) || f.DateOfBirth is not null || Filled(f.Sex), f => Count(f.DriversLicenseNumber), nameof(LookupFields.DriversLicenseNumber),
                    "Enter a license number with its state, or a name with a date of birth and sex.");
                NameWithBirthDate();
                RuleFor(f => f.Sex).NotEmpty().When(HasName).WithMessage("Choose the sex.");
                With(f => f.DriversLicenseNumber, f => f.DriversLicenseState, nameof(LookupFields.DriversLicenseState), "Choose the state that issued the license.");
                break;
            case LookupKind.Vehicle:
                OneWay(f => Filled(f.PlateNumber), f => Count(f.Vin), nameof(LookupFields.PlateNumber), "Enter a plate with its state, or a VIN.");
                With(f => f.PlateNumber, f => f.PlateState, nameof(LookupFields.PlateState), "Choose the plate's state.");
                break;
            case LookupKind.Gun:
                RuleFor(f => f.SerialNumber).NotEmpty().WithMessage("Enter the serial number.");
                RuleFor(f => f.GunMake).NotEmpty().WithMessage("Choose the make.");
                break;
            case LookupKind.Article:
                OneWay(f => Filled(f.SerialNumber), f => Count(f.OwnerAppliedNumber), nameof(LookupFields.SerialNumber), "Enter a serial number or an owner-applied number.");
                RuleFor(f => f.ArticleType).NotEmpty().WithMessage("Choose the type.");
                break;
            case LookupKind.Boat:
                OneWay(f => Filled(f.BoatRegistrationNumber), f => Count(f.HullNumber), nameof(LookupFields.BoatRegistrationNumber), "Enter a registration number or a hull number.");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }

        RuleFor(f => f.LastName).Must(IsName).WithMessage(NameWords);
        RuleFor(f => f.FirstName).Must(IsName).WithMessage(NameWords);
        RuleFor(f => f.MiddleName).Must(IsName).WithMessage(NameWords);
        RuleFor(f => f.DateOfBirth).Must(d => d is null || (d >= EarliestBirth && d <= DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime.AddDays(1))))
            .WithMessage("The date of birth is not a possible one.");
        Code(f => f.Sex, PicklistTypes.Sex, "Choose a sex from the list.", agencyHas);
        Code(f => f.Race, PicklistTypes.Race, "Choose a race from the list.", agencyHas);
        Code(f => f.GunMake, PicklistTypes.GunMake, "Choose a gun make from the list.", agencyHas);
        Code(f => f.ArticleType, PicklistTypes.ArticleType, "Choose an article type from the list.", agencyHas);
        State(f => f.DriversLicenseState, agencyHas);
        State(f => f.PlateState, agencyHas);
        RuleFor(f => f.SocialSecurityNumber).Must(v => !Filled(v) || (PropertyNumbers.Normalize(v) is { Length: 9 } n && n.All(char.IsAsciiDigit)))
            .WithMessage("A Social Security number has nine digits.");
        Number(f => f.FbiNumber, 9, "An FBI number has 1 to 9 letters and digits.");
        Number(f => f.StateIdNumber, 10, "A state ID number has 1 to 10 letters and digits.");
        Number(f => f.DriversLicenseNumber, 20, "A license number has 1 to 20 letters and digits.");
        Number(f => f.PlateNumber, VehicleNumbers.PlateMaxLength, $"A plate has 1 to {VehicleNumbers.PlateMaxLength} letters and digits.");
        Number(f => f.Vin, 20, "A VIN has 1 to 20 letters and digits.");
        Number(f => f.SerialNumber, 20, "A serial number has 1 to 20 letters and digits.");
        Number(f => f.OwnerAppliedNumber, 20, "An owner-applied number has 1 to 20 letters and digits.");
        Number(f => f.BoatRegistrationNumber, 20, "A registration number has 1 to 20 letters and digits.");
        Number(f => f.HullNumber, 20, "A hull number has 1 to 20 letters and digits.");
    }

    private const string NameWords = "A name is up to 50 letters, with spaces, hyphens, apostrophes and periods.";

    /// <summary>One of two ways to say who or what, and one number at most: two together would leave the reader of the answers guessing which was asked by.</summary>
    private void OneWay(Func<LookupFields, bool> first, Func<LookupFields, int> others, string field, string message) =>
        RuleFor(f => f).Must(f => (first(f) ? 1 : 0) + others(f) == 1).OverridePropertyName(field).WithMessage(message);

    private void NameWithBirthDate() =>
        When(f => HasName(f) || f.DateOfBirth is not null, () =>
        {
            RuleFor(f => f.LastName).NotEmpty().WithMessage("Enter the last name.");
            RuleFor(f => f.FirstName).NotEmpty().WithMessage("Enter the first name.");
            RuleFor(f => f.DateOfBirth).NotNull().WithMessage("Enter the date of birth.");
        });

    /// <summary>A number and its state: both or neither.</summary>
    private void With(Func<LookupFields, string?> number, Func<LookupFields, string?> state, string field, string message)
    {
        RuleFor(f => f).Must(f => !Filled(number(f)) || Filled(state(f))).OverridePropertyName(field).WithMessage(message);
        RuleFor(f => f).Must(f => Filled(number(f)) || !Filled(state(f))).OverridePropertyName(field).WithMessage("A state goes with its number.");
    }

    private void Code(Expression<Func<LookupFields, string?>> field, string picklist, string message, Func<string, string, CancellationToken, Task<bool>> agencyHas) =>
        RuleFor(field).MustAsync(async (v, cancellationToken) => !Filled(v)
                || NcicCodeTables.For(picklist)!.Codes.Any(c => c.Value.Equals(v!.Trim(), StringComparison.OrdinalIgnoreCase))
                || await agencyHas(picklist, v!.Trim().ToUpperInvariant(), cancellationToken))
            .WithMessage(message);

    /// <summary>A US state, or a code in the agency's own State list: a plate or licence from Canada or Mexico needs that list, as a vehicle's plate does.</summary>
    private void State(Expression<Func<LookupFields, string?>> field, Func<string, string, CancellationToken, Task<bool>> agencyHas) =>
        RuleFor(field).MustAsync(async (v, cancellationToken) => !Filled(v)
                || UsStates.All.Any(s => s.Code.Equals(v!.Trim(), StringComparison.OrdinalIgnoreCase))
                || await agencyHas(PicklistTypes.State, v!.Trim().ToUpperInvariant(), cancellationToken))
            .WithMessage("Choose a state from the list.");

    private void Number(Expression<Func<LookupFields, string?>> field, int longest, string message) =>
        RuleFor(field).Must(v => !Filled(v) || PropertyNumbers.Normalize(v) is { } n && n.Length <= longest).WithMessage(message);

    private static bool HasName(LookupFields f) => Filled(f.LastName) || Filled(f.FirstName) || Filled(f.MiddleName);

    private static bool Filled(string? value) => !string.IsNullOrWhiteSpace(value);

    private static int Count(params string?[] values) => values.Count(Filled);

    private static bool IsName(string? value) => !Filled(value) || (value!.Trim().Length <= NameMaxLength && NamePattern().IsMatch(value.Trim()));

    private static IReadOnlyCollection<string> FieldsOf(LookupKind kind) => kind switch
    {
        LookupKind.Person =>
        [
            nameof(LookupFields.LastName), nameof(LookupFields.FirstName), nameof(LookupFields.MiddleName), nameof(LookupFields.DateOfBirth), nameof(LookupFields.Sex),
            nameof(LookupFields.Race), nameof(LookupFields.SocialSecurityNumber), nameof(LookupFields.FbiNumber), nameof(LookupFields.StateIdNumber),
            nameof(LookupFields.DriversLicenseNumber), nameof(LookupFields.DriversLicenseState),
        ],
        LookupKind.Driver =>
        [
            nameof(LookupFields.LastName), nameof(LookupFields.FirstName), nameof(LookupFields.MiddleName), nameof(LookupFields.DateOfBirth), nameof(LookupFields.Sex),
            nameof(LookupFields.DriversLicenseNumber), nameof(LookupFields.DriversLicenseState),
        ],
        LookupKind.Vehicle => [nameof(LookupFields.PlateNumber), nameof(LookupFields.PlateState), nameof(LookupFields.Vin)],
        LookupKind.Gun => [nameof(LookupFields.SerialNumber), nameof(LookupFields.GunMake)],
        LookupKind.Article => [nameof(LookupFields.SerialNumber), nameof(LookupFields.OwnerAppliedNumber), nameof(LookupFields.ArticleType)],
        LookupKind.Boat => [nameof(LookupFields.BoatRegistrationNumber), nameof(LookupFields.HullNumber)],
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Every field, with null for one left empty.</summary>
    private static readonly IReadOnlyList<(string Name, Func<LookupFields, object?> Read)> All = typeof(LookupFields).GetProperties()
        .Select(p => (p.Name, (Func<LookupFields, object?>)(f => p.GetValue(f) is string text ? (Filled(text) ? text : null) : p.GetValue(f)))).ToList();

    [GeneratedRegex(@"^\p{L}[\p{L}\p{M} .'’\-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}

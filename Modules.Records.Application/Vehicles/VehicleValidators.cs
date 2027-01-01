using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles;

/// <summary>
/// The field rules of a vehicle, for the create and save requests (roadmap 1.9). The aggregate checks the same
/// and more; these give each field its own message, keyed by field, before anything is loaded. VIN warnings are
/// not here: they are not errors, and the handler returns them for the user to override (D2).
/// </summary>
public sealed class VehicleDetailsValidator : AbstractValidator<VehicleDetailsInput>
{
    /// <param name="isNew">
    /// Whether the vehicle is being created. A save of one already on file may hand back the model year another agency,
    /// further east, saved in its new year, so there the aggregate, which holds the stored year, sets the latest year.
    /// </param>
    public VehicleDetailsValidator(IAgencyWallClock agencyClock, bool isNew = true)
    {
        RuleFor(x => x.VinState)
            .Must(VehicleVinStates.IsSupported)
            .WithMessage($"The VIN state must be one of: {string.Join(", ", VehicleVinStates.All)}.");

        RuleFor(x => x.Vin)
            .Must(v => VehicleNumbers.NormalizeVin(v) is { Length: >= VehicleNumbers.VinMinLength and <= VehicleNumbers.VinMaxLength })
            .When(x => x.VinState == VehicleVinStates.Known)
            .WithMessage($"Enter the VIN ({VehicleNumbers.VinMinLength} to {VehicleNumbers.VinMaxLength} letters and digits), or say it is unknown.");
        RuleFor(x => x.Vin)
            .Empty()
            .When(x => x.VinState != VehicleVinStates.Known)
            .WithMessage("A VIN is recorded only when its state is Known.");
        RuleFor(x => x.Vin).MaximumLength(40);

        RuleFor(x => x.ModelYear)
            .Must(y => y >= Vehicle.EarliestModelYear && (!isNew || y <= agencyClock.Now.Year + 1))
            .When(x => x.ModelYear.HasValue)
            .WithMessage($"The model year must be from {Vehicle.EarliestModelYear} to next year.");

        RuleFor(x => x.MakeCode).MaximumLength(Vehicle.CodeMaxLength);
        RuleFor(x => x.StyleCode).MaximumLength(Vehicle.CodeMaxLength);
        RuleFor(x => x.PrimaryColorCode).MaximumLength(Vehicle.CodeMaxLength);
        RuleFor(x => x.SecondaryColorCode).MaximumLength(Vehicle.CodeMaxLength);
        RuleFor(x => x.SecondaryColorCode)
            .Empty()
            .When(x => string.IsNullOrWhiteSpace(x.PrimaryColorCode))
            .WithMessage("A second color needs a first color.");
        RuleFor(x => x.ModelCode)
            .MaximumLength(Vehicle.ModelCodeMaxLength)
            .Must(c => string.IsNullOrWhiteSpace(c) || c.Trim().All(char.IsAsciiLetterOrDigit))
            .WithMessage("The NCIC model code is letters and digits only.");
        RuleFor(x => x.Model).MaximumLength(Vehicle.ModelMaxLength);
        RuleFor(x => x.VehicleTypeCode)
            .Must(t => string.IsNullOrWhiteSpace(t) || VehicleTypes.Find(t) is not null)
            .WithMessage($"The vehicle type must be one of: {string.Join(", ", VehicleTypes.All)}.");
        RuleFor(x => x.OwnerAppliedNumber)
            .MaximumLength(Vehicle.OwnerAppliedNumberAsMarkedMaxLength)
            .Must(s => string.IsNullOrWhiteSpace(s) || PropertyNumbers.Normalize(s) is not null)
            .WithMessage("An owner-applied number must have at least one letter or digit.")
            .Must(s => PropertyNumbers.Normalize(s) is not { Length: > Vehicle.OwnerAppliedNumberMaxLength })
            .WithMessage($"An owner-applied number cannot have more than {Vehicle.OwnerAppliedNumberMaxLength} letters and digits.");
        RuleFor(x => x.Features).MaximumLength(Vehicle.FeaturesMaxLength);
    }
}

/// <summary>The field rules of a plate as entered (D4).</summary>
public sealed class VehiclePlateInputValidator : AbstractValidator<VehiclePlateInput>
{
    public VehiclePlateInputValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.Number)
            .NotEmpty().WithMessage("Enter the plate number.")
            .MaximumLength(20)
            .Must(n => VehicleNumbers.NormalizePlate(n) is { Length: <= VehicleNumbers.PlateMaxLength })
            .When(x => !string.IsNullOrWhiteSpace(x.Number), ApplyConditionTo.CurrentValidator)
            .WithMessage($"A plate number has 1 to {VehicleNumbers.PlateMaxLength} letters and digits.");
        RuleFor(x => x.StateCode)
            .NotEmpty()
            .When(x => !x.StateUnknown)
            .WithMessage("Give the plate's state, or say it is unknown.");
        RuleFor(x => x.StateCode)
            .Empty()
            .When(x => x.StateUnknown)
            .WithMessage("A plate cannot have a state and an unknown state.");
        RuleFor(x => x.StateCode).MaximumLength(VehiclePlate.CodeMaxLength);
        RuleFor(x => x.PlateTypeCode).MaximumLength(VehiclePlate.CodeMaxLength);
        RuleFor(x => x.ExpiryYear)
            .Null()
            .When(x => x.IsNonExpiring)
            .WithMessage("A non-expiring plate has no expiry year.");
        RuleFor(x => x.ExpiryYear)
            .Must(y => y >= Vehicle.EarliestModelYear && y <= agencyClock.Now.Year + VehiclePlate.ExpiryYearsAhead)
            .When(x => x.ExpiryYear.HasValue)
            .WithMessage($"The expiry year must be from {Vehicle.EarliestModelYear} to {VehiclePlate.ExpiryYearsAhead} years ahead.");
        // Calendar days, as the aggregate compares them: a time of day sent with either date does not count.
        RuleFor(x => x.ToDate)
            .Must((plate, to) => to!.Value.Date >= plate.FromDate!.Value.Date)
            .When(x => x.FromDate.HasValue && x.ToDate.HasValue)
            .WithMessage("A plate cannot come off before it went on.");
        VehicleSourceRules.Apply(this, x => x.SourceOwnerType, x => x.SourceOwnerId);
    }
}

/// <summary>A source report is a type and an id together, of a report type a vehicle record may cite.</summary>
internal static class VehicleSourceRules
{
    public static void Apply<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, string?>> ownerType,
        System.Linq.Expressions.Expression<Func<T, Guid?>> ownerId)
    {
        var type = ownerType.Compile();
        var id = ownerId.Compile();
        validator.RuleFor(ownerType)
            .Must(t => t is not null && VehicleRules.SourceOwnerTypes.Contains(t))
            .When(x => !string.IsNullOrWhiteSpace(type(x)))
            .WithMessage($"The source report must be one of: {string.Join(", ", VehicleRules.SourceOwnerTypes)}.");
        validator.RuleFor(ownerId)
            .Must((x, sourceId) => string.IsNullOrWhiteSpace(type(x)) == (sourceId is null || sourceId == Guid.Empty))
            .WithMessage("A source report needs both its type and its id.");
    }
}

/// <summary>
/// A reason is kept in clear in the audit trail, which every agency of the jurisdiction may search, so it must not
/// repeat the VIN it explains (D21): the request's criteria hold the VIN only as a token.
/// </summary>
internal static class VehicleReasonRules
{
    public static void KeepVinOut<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, string?>> reason,
        Func<T, VehicleDetailsInput?> details)
    {
        validator.RuleFor(reason)
            .Must((request, text) => !RepeatsVin(text, details(request)))
            .WithMessage(Message);
    }

    public const string Message = "Leave the VIN out of the reason: the reason is kept in the audit trail as written.";

    internal static bool RepeatsVin(string? text, VehicleDetailsInput? details) =>
        RepeatsVin(text, details?.VinState == VehicleVinStates.Known ? VehicleNumbers.NormalizeVin(details.Vin) : null);

    /// <summary>Whether <paramref name="text"/>, normalised, contains <paramref name="normalizedVin"/>.</summary>
    internal static bool RepeatsVin(string? text, string? normalizedVin)
    {
        if (normalizedVin is null || normalizedVin.Length < VehicleNumbers.VinMinLength)
            return false;
        return PropertyNumbers.Normalize(text)?.Contains(normalizedVin, StringComparison.Ordinal) == true;
    }

    /// <summary>
    /// On a save, the reason may not name the VIN the vehicle had before either: the validator sees only the new one.
    /// </summary>
    internal static void EnsureOldVinLeftOut(string? reason, Vehicle vehicle)
    {
        if (vehicle.VinState == VehicleVinStates.Known && RepeatsVin(reason, vehicle.Vin))
            throw new Modules.Records.Domain.Common.Exceptions.DomainException("vehicle.reason.vin", Message);
    }

    public const string NumbersMessage =
        "Leave VINs, plates and owner-applied numbers out of the reason: the reason is kept in the audit trail as written.";

    /// <summary>
    /// The fewest letters and digits a plate or owner-applied number must have to be looked for in a reason. Shorter ones
    /// collide with ordinary words and figures ("CAR", "is a"), the more so once folded; the plate search needs as many.
    /// </summary>
    internal const int MinimumNumberLength = 4;

    /// <summary>
    /// The handler's check, once it knows the candidates (D21): the reason may not repeat any VIN, plate or owner-applied
    /// number of the vehicle (before and after the save) or of a vehicle it matched. The VIN the validator already checks
    /// is among them, and the user quoting the matched plate is the case this is for.
    /// <para>
    /// A number is looked for as whole words of the reason, a run of adjacent words read together ("ABC 1234",
    /// "ABC-1234"), never inside a word or across the end of one, so a short number of a candidate the user was never
    /// shown cannot refuse "a different car". Each run is also read with look-alike characters folded (the letter O for
    /// the digit 0). A VIN (11 characters or more, which no plate is) is also looked for anywhere in the reason, and so is
    /// its serial part, the last characters police quote and the VIN search takes, at the end of one word.
    /// </para>
    /// </summary>
    internal static void EnsureNumbersLeftOut(string? reason, IEnumerable<string?> numbers)
    {
        // Full-width and other compatibility forms read as the plain letters and digits they stand for.
        reason = reason?.Normalize(System.Text.NormalizationForm.FormKC);
        var runs = WordRuns(reason);
        if (runs.Count == 0)
            return;
        var foldedRuns = runs.Select(r => VehicleNumbers.LookAlikeKey(r)!).ToHashSet(StringComparer.Ordinal);
        var foldedWords = WordRuns(reason, maxWords: 1).Select(w => VehicleNumbers.LookAlikeKey(w)!).ToList();
        string? text = null, foldedText = null;

        foreach (var number in numbers.OfType<string>().Where(n => n.Length >= MinimumNumberLength).Distinct())
        {
            var folded = VehicleNumbers.LookAlikeKey(number)!;
            if (foldedRuns.Contains(folded))
                throw Refusal();
            if (number.Length < Modules.Records.Domain.Matching.VehicleMatcher.UncheckedVinMinLength)
                continue;

            text ??= PropertyNumbers.Normalize(reason)!;
            foldedText ??= VehicleNumbers.LookAlikeKey(text)!;
            // The serial at the end of one word, not of words joined: joined dates and figures ("2004, 352") would form one.
            var serial = VehicleNumbers.LookAlikeKey(number[^Queries.VehicleVinSearch.MinimumSuffixLength..])!;
            if (foldedText.Contains(folded, StringComparison.Ordinal)
                || foldedWords.Any(w => w.EndsWith(serial, StringComparison.Ordinal)))
                throw Refusal();
        }
    }

    private static Modules.Records.Domain.Common.Exceptions.DomainException Refusal() =>
        new("vehicle.reason.number", NumbersMessage);

    /// <summary>
    /// The reason's words (runs of letters and digits, upper-cased) and every run of adjacent words read together, as long
    /// as a VIN can be.
    /// </summary>
    internal static IReadOnlyList<string> WordRuns(string? reason, int maxWords = int.MaxValue)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return [];

        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var c in reason.ToUpperInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                current.Append(c);
                continue;
            }
            if (current.Length > 0)
                words.Add(current.ToString());
            current.Clear();
        }
        if (current.Length > 0)
            words.Add(current.ToString());

        var runs = new List<string>();
        for (var i = 0; i < words.Count; i++)
        {
            var run = string.Empty;
            for (var j = i; j < words.Count && j - i < maxWords; j++)
            {
                run += words[j];
                if (run.Length > VehicleNumbers.VinMaxLength)
                    break;
                runs.Add(run);
            }
        }
        return runs;
    }

    /// <summary>
    /// The vehicle's VIN, owner-applied number and plates, in their normal forms, as <paramref name="agencyId"/> sees them.
    /// Another agency's removed plate is not among them (<see cref="VehiclePlate.IsVisibleTo"/>): refusing a reason that
    /// repeats it would confirm the plate to a caller who cannot see it, so the reason is answered as one naming a number
    /// the vehicle never had. Removed as entered in error, the plate does not identify the vehicle the reason explains.
    /// </summary>
    internal static IEnumerable<string?> NumbersOf(Vehicle vehicle, Guid agencyId) =>
        new[] { vehicle.VinState == VehicleVinStates.Known ? vehicle.Vin : null, vehicle.OwnerAppliedNumber }
            .Concat(vehicle.Plates.Where(p => p.IsVisibleTo(agencyId)).Select(p => p.Number));

    /// <summary>The matched vehicles' VINs, owner-applied numbers and plates.</summary>
    internal static IEnumerable<string?> NumbersOf(IEnumerable<ScoredVehicleCandidate> candidates) =>
        candidates.SelectMany(c => new[]
            {
                c.Candidate.VinState == VehicleVinStates.Known ? c.Candidate.Vin : null,
                c.Candidate.OwnerAppliedNumber,
                c.Candidate.CurrentPlateNumber
            }
            .Concat(c.PlateNumbers));
}

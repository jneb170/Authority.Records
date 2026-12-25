using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.FieldContacts;

/// <summary>
/// The stop data of a motor vehicle stop (roadmap 1.17, amendment A2): one per stop, about the driver, in the terms of the
/// state's form (<see cref="StopDataCodes"/>). Null is a question not answered yet, which an explicit "no" is not; all of it is
/// answered before the contact is submitted (<see cref="Missing"/>).
/// </summary>
/// <remarks>
/// The race or ethnicity and the gender are what the driver stated or the officer determined at this stop. They are never read
/// from the driver's name record, a citation or an arrest, and never written to one.
/// </remarks>
public sealed record FieldContactStopData
{
    public const int CodeMaxLength = 40;
    public const int DescriptionMaxLength = 200;

    /// <summary>What a change names when the contact stops being a stop and its stop data goes with it, and the prefix of each answer's name.</summary>
    public const string Part = "StopData";

    /// <summary>The kind of road or place (<see cref="StopDataCodes.PlaceKinds"/>).</summary>
    public string? PlaceKind { get; init; }

    /// <summary>Whether the officer knew the driver's race or ethnicity before the stop.</summary>
    public bool? RaceOrEthnicityKnownBefore { get; init; }
    public string? RaceOrEthnicity { get; init; }
    public string? RaceOrEthnicitySource { get; init; }
    public string? Gender { get; init; }

    /// <summary>Why the vehicle was stopped.</summary>
    public string? Reason { get; init; }

    public bool? Searched { get; init; }
    public string? SearchReason { get; init; }
    public bool? SearchConsented { get; init; }

    /// <summary>Whether a search found contraband or other evidence; asked when one was made.</summary>
    public bool? ContrabandFound { get; init; }
    public string? ContrabandKind { get; init; }

    /// <summary>What was found, in a few words, if the officer adds any. Free text, so never put in an event.</summary>
    public string? ContrabandDescription { get; init; }
    public bool? ContrabandLedToArrest { get; init; }

    public string? Result { get; init; }

    /// <summary>What the arrest was based on; asked when the result includes one.</summary>
    public string? ArrestBasis { get; init; }

    /// <summary>The offense charged, from the charge catalog. A linked arrest's own charges answer it too.</summary>
    public Guid? OffenseChargeId { get; init; }

    /// <summary>The offense charged as typed, where the catalog has none. Free text, so never put in an event.</summary>
    public string? OffenseText { get; init; }

    /// <summary>Whether physical force that resulted in bodily injury was used.</summary>
    public bool? ForceUsed { get; init; }
    public string? InjuryTo { get; init; }

    /// <summary>A search, force or an arrest: what sends a stop to review by default (A7 c).</summary>
    public bool IsNotable() => Searched == true || ForceUsed == true || StopDataCodes.FindResult(Result)?.IncludesArrest == true;

    /// <summary>
    /// The answers as they are kept: trimmed, "consented" answered by a search on consent, every code one of
    /// <paramref name="codes"/>, and no answer that another one contradicts.
    /// </summary>
    internal FieldContactStopData Checked(StopDataCodes codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var searchReason = Known(codes.SearchReasons.Select(r => r.Code), SearchReason, "The reason for the search");
        var kept = this with
        {
            PlaceKind = Known(codes.PlaceKinds, PlaceKind, "The kind of place"),
            RaceOrEthnicity = Known(codes.RacesOrEthnicities, RaceOrEthnicity, "The race or ethnicity"),
            RaceOrEthnicitySource = Known(codes.RaceOrEthnicitySources, RaceOrEthnicitySource, "How the race or ethnicity is known"),
            Gender = Known(codes.Genders, Gender, "The gender"),
            Reason = Known(codes.Reasons, Reason, "The reason for the stop"),
            SearchReason = searchReason,
            SearchConsented = SearchConsented ?? (codes.SearchReason(searchReason)?.IsConsent == true ? true : null),
            ContrabandKind = Known(codes.ContrabandKinds, ContrabandKind, "The kind of contraband"),
            ContrabandDescription = FieldContact.Clean(ContrabandDescription, DescriptionMaxLength, "The description of what was found"),
            Result = Known(codes.Results.Select(r => r.Code), Result, "The result of the stop"),
            ArrestBasis = Known(codes.ArrestBases, ArrestBasis, "What the arrest was based on"),
            OffenseText = FieldContact.Clean(OffenseText, DescriptionMaxLength, "The offense charged"),
            InjuryTo = Known(codes.Injuries, InjuryTo, "Who was injured"),
        };
        kept.EnsureConsistent(codes);
        return kept;
    }

    private void EnsureConsistent(StopDataCodes codes)
    {
        var arrest = codes.Result(Result)?.IncludesArrest == true;
        if (Searched != true && (SearchReason is not null || SearchConsented is not null || ContrabandFound is not null))
            throw FieldContact.Invalid("Say that a search was made, or leave out its reason, the consent and what it found.");
        if (codes.SearchReason(SearchReason)?.IsConsent == true && SearchConsented == false)
            throw FieldContact.Invalid("A search whose reason is consent was consented to.");
        if (ContrabandFound != true && (ContrabandKind is not null || ContrabandDescription is not null || ContrabandLedToArrest is not null))
            throw FieldContact.Invalid("Say that contraband or other evidence was found, or leave out what it was.");
        if (Result is not null && !arrest && ContrabandLedToArrest == true)
            throw FieldContact.Invalid("What was found led to an arrest, so the result of the stop includes an arrest.");
        if (!arrest && (ArrestBasis is not null || OffenseChargeId is not null || OffenseText is not null))
            throw FieldContact.Invalid("Choose a result that includes an arrest, or leave out what the arrest was based on and the offense charged.");
        if (OffenseChargeId == Guid.Empty)
            throw FieldContact.Invalid("The offense charged is not in the charge catalog.");
        if (OffenseChargeId is not null && OffenseText is not null)
            throw FieldContact.Invalid("Give the offense charged from the charge catalog, or type it where the catalog has none, not both.");
        if (ForceUsed != true && InjuryTo is not null)
            throw FieldContact.Invalid("Say that force resulting in bodily injury was used, or leave out who was injured.");
    }

    /// <summary>The questions not answered yet, each as one sentence.</summary>
    /// <param name="arrestHasCharges">A linked arrest has charges, which are the offense charged.</param>
    internal IEnumerable<string> Missing(StopDataCodes codes, bool arrestHasCharges)
    {
        if (PlaceKind is null)
            yield return "Say what kind of road or place the stop was on.";
        if (RaceOrEthnicityKnownBefore is null)
            yield return "Say whether the driver's race or ethnicity was known before the stop.";
        if (RaceOrEthnicity is null)
            yield return "Give the driver's race or ethnicity.";
        if (RaceOrEthnicitySource is null)
            yield return "Say whether the driver stated their race or ethnicity or the officer determined it.";
        if (Gender is null)
            yield return "Give the driver's gender.";
        if (Reason is null)
            yield return "Give the reason for the stop.";

        if (Searched is null)
            yield return "Say whether a search was made.";
        if (Searched == true)
        {
            if (SearchReason is null)
                yield return "Give the reason for the search.";
            if (SearchConsented is null)
                yield return "Say whether the driver consented to the search.";
            if (ContrabandFound is null)
                yield return "Say whether contraband or other evidence was found.";
        }
        if (ContrabandFound == true)
        {
            if (ContrabandKind is null)
                yield return "Say what kind of contraband or evidence was found.";
            if (ContrabandLedToArrest is null)
                yield return "Say whether what was found led to an arrest.";
        }

        if (Result is null)
            yield return "Give the result of the stop.";
        if (codes.Result(Result)?.IncludesArrest == true)
        {
            if (ArrestBasis is null)
                yield return "Say what the arrest was based on.";
            if (OffenseChargeId is null && OffenseText is null && !arrestHasCharges)
                yield return "Give the offense charged, or link the arrest with its charges.";
        }

        if (ForceUsed is null)
            yield return "Say whether physical force that resulted in bodily injury was used.";
        if (ForceUsed == true && InjuryTo is null)
            yield return "Say who was injured.";
    }

    /// <summary>The names of the answers that differ from <paramref name="before"/>, for the change's audit row: never the answers.</summary>
    internal IReadOnlyList<string> ChangedFrom(FieldContactStopData? before)
    {
        var (was, now) = ((before ?? new()).Answers(), Answers());
        return now.Where((answer, i) => !Equals(answer.Value, was[i].Value)).Select(answer => $"{Part}.{answer.Name}").ToList();
    }

    private (string Name, object? Value)[] Answers() =>
    [
        (nameof(PlaceKind), PlaceKind), (nameof(RaceOrEthnicityKnownBefore), RaceOrEthnicityKnownBefore), (nameof(RaceOrEthnicity), RaceOrEthnicity),
        (nameof(RaceOrEthnicitySource), RaceOrEthnicitySource), (nameof(Gender), Gender), (nameof(Reason), Reason), (nameof(Searched), Searched),
        (nameof(SearchReason), SearchReason), (nameof(SearchConsented), SearchConsented), (nameof(ContrabandFound), ContrabandFound),
        (nameof(ContrabandKind), ContrabandKind), (nameof(ContrabandDescription), ContrabandDescription),
        (nameof(ContrabandLedToArrest), ContrabandLedToArrest), (nameof(Result), Result), (nameof(ArrestBasis), ArrestBasis),
        (nameof(OffenseChargeId), OffenseChargeId), (nameof(OffenseText), OffenseText), (nameof(ForceUsed), ForceUsed), (nameof(InjuryTo), InjuryTo),
    ];

    private static string? Known(IReadOnlyList<StopDataCode> list, string? code, string what) => Known(list.Select(c => c.Code), code, what);

    private static string? Known(IEnumerable<string> codes, string? code, string what) =>
        string.IsNullOrWhiteSpace(code) ? null
        : codes.Contains(code.Trim(), StringComparer.Ordinal) ? code.Trim()
        : throw FieldContact.Invalid($"{what} is not one of the choices.");

    /// <summary>The coded answers alone, as a disposal keeps them for the count of what stops led to (D20, amendment A10).</summary>
    internal FieldContactStopData WithoutText() => this with { ContrabandDescription = null, OffenseText = null };

    /// <summary>Without any answer: a log line that names one says nothing about the driver.</summary>
    public override string ToString() => nameof(FieldContactStopData);
}

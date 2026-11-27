using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Tests.Matching;

/// <summary>The vehicle matcher against the evidence table of roadmap 1.9's specification (D11).</summary>
public sealed class VehicleMatcherTests
{
    private const string ValidVin = "1HGCM82633A004352";
    private const string OtherValidVin = "1M8GDM9AXKP042788";

    private static VehicleMatchProfile Vehicle(
        string? vin = null,
        string? plate = null,
        string? state = "TX",
        bool current = true,
        string? plateType = null,
        string? oan = null,
        string? make = null,
        int? year = null,
        bool identified = true) => new()
    {
        IsIdentified = identified,
        Vin = vin,
        Plates = plate is null ? [] : [new VehicleMatchPlate(plate, state, current, plateType)],
        OwnerAppliedNumber = oan,
        MakeCode = make,
        ModelYear = year
    };

    private static VehicleMatchResult Compare(VehicleMatchProfile a, VehicleMatchProfile b) => VehicleMatcher.Compare(a, b);

    [Fact]
    public void SameConformingVin_IsDefinitive()
    {
        var result = Compare(Vehicle(ValidVin), Vehicle(ValidVin));

        Assert.Equal(MatchStrength.Definitive, result.Strength);
        Assert.Equal([VehicleMatchEvidence.SameVin], result.Evidence);
        Assert.True(result.IsCandidate);
    }

    [Fact]
    public void SameNonConformingVin_OfElevenOrMore_IsVeryStrong()
    {
        var result = Compare(Vehicle("F10GCN123456"), Vehicle("F10GCN123456"));

        Assert.Equal(MatchStrength.VeryStrong, result.Strength);
        Assert.Contains(VehicleMatchEvidence.SameVinUnchecked, result.Evidence);
    }

    [Fact]
    public void SameShortVin_IsOnlyModerate()
    {
        var result = Compare(Vehicle("70123"), Vehicle("70123"));

        Assert.Equal(MatchStrength.Moderate, result.Strength);
        Assert.Contains(VehicleMatchEvidence.SameVinShort, result.Evidence);
    }

    [Fact]
    public void VinsThatDifferOnlyByLookAlikes_AreModerate()
    {
        var result = Compare(Vehicle("1HGCM82633A0043S2"), Vehicle(ValidVin));

        Assert.Equal(MatchStrength.Moderate, result.Strength);
        Assert.Contains(VehicleMatchEvidence.VinLookAlike, result.Evidence);
        Assert.DoesNotContain(VehicleMatchEvidence.DifferentVin, result.Evidence);
    }

    [Fact]
    public void ShortVinsThatDifferOnlyByLookAlikes_DoNotMatch()
    {
        Assert.False(Compare(Vehicle("7O123"), Vehicle("70123")).IsCandidate);
    }

    [Fact]
    public void TwoDifferentConformingVins_AreACrossReference_NeverADuplicate()
    {
        var result = Compare(Vehicle(ValidVin, plate: "ABC1234"), Vehicle(OtherValidVin, plate: "ABC1234"));

        Assert.Contains(VehicleMatchEvidence.DifferentVin, result.Evidence);
        Assert.Contains(VehicleMatchEvidence.SamePlateCurrent, result.Evidence);
        // The plate moved to another car, or one entry is wrong: shown so the user can end it there, but at most
        // supporting, so it never stops a save as a possible duplicate.
        Assert.True(result.IsCandidate);
        Assert.Equal(0, result.Score);
        Assert.Equal(MatchStrength.Supporting, result.Strength);

        var oan = Compare(Vehicle(ValidVin, oan: "TX12345"), Vehicle(OtherValidVin, oan: "TX12345"));
        Assert.True(oan.IsCandidate);
        Assert.Equal(MatchStrength.Supporting, oan.Strength);

        // Different VINs and nothing else in common are no candidate at all.
        Assert.False(Compare(Vehicle(ValidVin), Vehicle(OtherValidVin)).IsCandidate);
    }

    [Fact]
    public void WeakEvidenceCancelledByAMakeOrYear_IsStillACrossReference_NeverADuplicate()
    {
        var result = Compare(Vehicle(plate: "ABC1234", make: "HOND", year: 2003),
            Vehicle(plate: "ABC1234", current: false, make: "FORD", year: 2019));

        Assert.True(result.IsCandidate);
        Assert.Equal(0, result.Score);
        Assert.Equal(MatchStrength.Supporting, result.Strength);
        Assert.Contains(VehicleMatchEvidence.DifferentMake, result.Evidence);

        // A strong match that survives its conflicts keeps its strength, so it still asks for a review.
        Assert.Equal(MatchStrength.Strong, Compare(Vehicle(plate: "ABC1234", make: "HOND", year: 2003),
            Vehicle(plate: "ABC1234", make: "FORD", year: 2019)).Strength);
    }

    [Fact]
    public void CurrentPlateAndState_IsStrong_PastPlateModerate_NoStateSupporting_OtherStateNothing()
    {
        Assert.Equal(MatchStrength.Strong, Compare(Vehicle(plate: "ABC1234"), Vehicle(plate: "ABC1234")).Strength);
        Assert.Equal(MatchStrength.Moderate, Compare(Vehicle(plate: "ABC1234"), Vehicle(plate: "ABC1234", current: false)).Strength);
        Assert.Equal(MatchStrength.Supporting, Compare(Vehicle(plate: "ABC1234", state: null), Vehicle(plate: "ABC1234")).Strength);
        Assert.Equal(MatchStrength.Supporting, Compare(Vehicle(plate: "ABC1234"), Vehicle(plate: "ABC1234", state: null)).Strength);
        Assert.False(Compare(Vehicle(plate: "ABC1234"), Vehicle(plate: "ABC1234", state: "OK")).IsCandidate);
    }

    [Fact]
    public void PlatesOfTwoKnownTypes_NeverMatch_AndAnUnknownTypeDoes()
    {
        Assert.False(Compare(Vehicle(plate: "ABC1234", plateType: "PC"), Vehicle(plate: "ABC1234", plateType: "TL")).IsCandidate);
        Assert.Equal(MatchStrength.Strong, Compare(Vehicle(plate: "ABC1234"), Vehicle(plate: "ABC1234", plateType: "PC")).Strength);
        Assert.Equal(MatchStrength.Strong, Compare(Vehicle(plate: "ABC1234", plateType: "PC"), Vehicle(plate: "ABC1234", plateType: "PC")).Strength);
    }

    [Fact]
    public void ADealerPlate_IsOnlySupporting()
    {
        var result = Compare(Vehicle(plate: "D12345", plateType: VehicleMatcher.DealerPlateType),
            Vehicle(plate: "D12345", plateType: VehicleMatcher.DealerPlateType));

        Assert.Equal(MatchStrength.Supporting, result.Strength);
        Assert.Equal([VehicleMatchEvidence.SameDealerPlate], result.Evidence);

        // A dealer plate of another state is another plate.
        Assert.False(Compare(Vehicle(plate: "D12345", plateType: VehicleMatcher.DealerPlateType),
            Vehicle(plate: "D12345", state: "OK", plateType: VehicleMatcher.DealerPlateType)).IsCandidate);
    }

    [Fact]
    public void TheStrongestPlateEvidence_IsCountedOnce()
    {
        var probe = Vehicle() with
        {
            Plates = [new VehicleMatchPlate("ABC1234", "TX", true), new VehicleMatchPlate("XYZ987", "TX", true)]
        };
        var candidate = Vehicle() with
        {
            Plates = [new VehicleMatchPlate("ABC1234", "TX", false), new VehicleMatchPlate("XYZ987", "TX", true)]
        };

        var result = Compare(probe, candidate);
        Assert.Equal([VehicleMatchEvidence.SamePlateCurrent], result.Evidence);
    }

    [Fact]
    public void SameOwnerAppliedNumber_IsStrong()
    {
        var result = Compare(Vehicle(oan: "TX12345DL"), Vehicle(oan: "TX12345DL"));

        Assert.Equal(MatchStrength.Strong, result.Strength);
        Assert.Contains(VehicleMatchEvidence.SameOwnerAppliedNumber, result.Evidence);
    }

    [Fact]
    public void NumbersShorterThanThree_NeverMatch()
    {
        Assert.False(Compare(Vehicle(plate: "AB"), Vehicle(plate: "AB")).IsCandidate);
        Assert.False(Compare(Vehicle(oan: "12"), Vehicle(oan: "12")).IsCandidate);
    }

    [Fact]
    public void DescriptionAlone_NeverMatches()
    {
        Assert.False(Compare(Vehicle(make: "HOND", year: 2003), Vehicle(make: "HOND", year: 2003)).IsCandidate);
    }

    [Fact]
    public void DifferentMakeOrYear_CountsAgainstAMatch_ButOnlyWithEvidenceFor()
    {
        var result = Compare(Vehicle(ValidVin, make: "HOND", year: 2003), Vehicle(ValidVin, make: "TOYT", year: 2010));

        Assert.Contains(VehicleMatchEvidence.DifferentMake, result.Evidence);
        Assert.Contains(VehicleMatchEvidence.DifferentYear, result.Evidence);
        Assert.Equal(MatchStrength.Definitive, result.Strength); // the strongest evidence for, shown with what argues against
        Assert.True(result.Score < Compare(Vehicle(ValidVin), Vehicle(ValidVin)).Score);

        Assert.DoesNotContain(VehicleMatchEvidence.DifferentYear,
            Compare(Vehicle(ValidVin, year: 2003), Vehicle(ValidVin, year: 2004)).Evidence);
    }

    [Fact]
    public void UnidentifiedVehicles_AreNeverCompared()
    {
        Assert.Same(VehicleMatchResult.None, Compare(Vehicle(ValidVin, identified: false), Vehicle(ValidVin)));
        Assert.Same(VehicleMatchResult.None, Compare(Vehicle(ValidVin), Vehicle(ValidVin, identified: false)));
    }

    [Fact]
    public void EvidenceText_HoldsNoDigits_AndCodesAreUnique()
    {
        Assert.All(VehicleMatchEvidence.All, e => Assert.DoesNotContain(e.Description, char.IsDigit));
        Assert.Equal(VehicleMatchEvidence.All.Count, VehicleMatchEvidence.All.Select(e => e.Code).Distinct().Count());
    }
}

using FluentValidation;
using FluentValidation.Results;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Validators;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Tests.Common;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Release;

/// <summary>
/// What is shown of the addresses on an arrest's or a citation's copy of its person, and what a save by who was shown them stores (roadmap 1.12, 1.27).
/// How a name is taken out of an address is <see cref="PlaceWordsTests"/>'; who is hidden from whom, <c>CopiedAddressFlowTests</c>'.
/// </summary>
public sealed class CopiedAddressWordsTests
{
    private static readonly Guid Person = Guid.NewGuid(), Home = Guid.NewGuid(), Farm = Guid.NewGuid(), Other = Guid.NewGuid(), Lodge = Guid.NewGuid(), Version = Guid.NewGuid();

    private static PlaceWords.Place Place(string name, string hers, string street) =>
        new([name], [new ScreenPseudonyms.NamesAtPlace([hers], IsAddress: true)], [], street, "Plano");

    /// <summary>Somebody who lives at the home of one protected person, and lived on the farm of another.</summary>
    private static readonly CopiedAddressWords Words = new(
        new PlaceWords(new Dictionary<Guid, PlaceWords.Place>
        {
            [Home] = Place("Quellinger residence", "QUELLINGER", "Harborview"),
            [Farm] = Place("Zephyrine farm", "ZEPHYRINE", "Mill"),
            [Lodge] = Place("Quellinger Place", "QUELLINGER", "Harborview"),
        }),
        // The copies that say no location, each at both, and one that says another than the home that it plainly is.
        new[]
            {
                "Quellinger residence", "Quellinger residence, 12 Harborview Ln, Plano", "Zephyrine farm, 9 Mill Rd, Plano", "The blue house, 12 Harborview Ln, Plano",
            }
            .SelectMany(text => new[] { Home, Farm }.Select(at => (Copy: new CopiedAddress(Person, null, text), At: at)))
            .Append((Copy: new CopiedAddress(Person, Other, "Quellinger residence, 12 Harborview Ln, Plano"), At: Home)).ToLookup(x => x.Copy, x => x.At));

    private static NameSnapshotDto Copy(string? primary, Guid? at = null, string? secondary = null) => new(Person, 10001, "Person", "Marblewick",
        PrimaryAddress: primary is null ? null : new(at, null, primary), SecondaryAddress: secondary is null ? null : new(at, null, secondary));

    private static NameSnapshotInput Sent(string? primary, Guid? at = null) =>
        new("Person", "Marblewick", PrimaryAddress: primary is null && at is null ? null : new(at, null, primary));

    [Theory]
    // The location it was copied from decides, and every place it can be: the page keeps the location beside an address typed over with another.
    [InlineData(nameof(Home), "Quellinger residence, 12 Harborview Ln, Plano", "12 Harborview Ln, Plano")]
    [InlineData(nameof(Home), "Zephyrine farm, 12 Harborview Ln, Plano", "Zephyrine farm, 12 Harborview Ln, Plano")]
    [InlineData(nameof(Other), "Quellinger residence, 12 Harborview Ln, Plano", "12 Harborview Ln, Plano")]
    [InlineData(null, "Quellinger residence, 12 Harborview Ln, Plano", "12 Harborview Ln, Plano")]
    [InlineData(null, "Zephyrine farm, 9 Mill Rd, Plano", "9 Mill Rd, Plano")]
    [InlineData(null, "The blue house, 12 Harborview Ln, Plano", "The blue house, 12 Harborview Ln, Plano")]
    public void A_copy_is_shown_without_the_names_of_the_place_it_is_of(string? says, string recorded, string shown)
    {
        var copy = Copy(recorded, says switch { nameof(Home) => Home, nameof(Other) => Other, _ => null });
        var (answer, addresses) = Words.Shown(copy);
        Assert.Equal(shown, answer!.PrimaryAddress!.Address);
        Assert.Equal(copy with { PrimaryAddress = answer.PrimaryAddress }, answer);
        // Only a copy that hides something has another version than the record's.
        Assert.Equal(shown != recorded, addresses is not null);
        Assert.Same(copy, CopiedAddressWords.AsRecorded.Shown(copy).Copy);
    }

    [Fact]
    public void Nothing_is_left_of_an_address_that_was_only_her_name()
    {
        Assert.Null(Words.Shown(Copy("Quellinger residence")).Copy!.PrimaryAddress);
        // It still says where it was copied from.
        Assert.Equal(new NameSnapshotAddressDto(Home, null, null), Words.Shown(Copy("Quellinger residence", Home)).Copy!.PrimaryAddress);
        Assert.Equal((null, null), Words.Shown(null));
        // And a save by who was shown nothing keeps it.
        Assert.Equal("Quellinger residence", Kept(Copy("Quellinger residence"), Sent(null)).PrimaryAddress!.Address);
        Assert.Equal("Quellinger residence", Kept(Copy("Quellinger residence", Home), Sent(null, Home)).PrimaryAddress!.Address);
    }

    /// <summary>One address can have two records: hers, by its name, and one that only a report of hers is at, which has no name to leave out.</summary>
    [Fact]
    public void A_second_record_of_her_home_marks_no_word_of_the_name_that_is_left_out()
    {
        for (var i = 0; i < 8; i++)
        {
            var (home, twin) = (Guid.NewGuid(), Guid.NewGuid());
            var copy = new CopiedAddress(null, i % 2 == 0 ? twin : null, "Quellinger residence\n12 Harborview Ln, Plano");
            var words = new CopiedAddressWords(
                new PlaceWords(new Dictionary<Guid, PlaceWords.Place>
                {
                    [twin] = Place("", "QUELLINGER", "Harborview") with { Names = [] }, [home] = Place("Quellinger residence", "QUELLINGER", "Harborview"),
                }),
                new[] { twin, home }.ToLookup(_ => copy));
            Assert.Equal("12 Harborview Ln, Plano", words.Address(copy));
        }
    }

    private static NameSnapshotInput Kept(NameSnapshotDto stored, NameSnapshotInput sent)
    {
        var save = Words.SaveOf(stored);
        var kept = save.Kept(sent);
        save.EnsureNoneRefused();
        return kept;
    }

    [Theory]
    [InlineData("12 Harborview Ln, Plano", "Quellinger residence, 12 Harborview Ln, Plano")]
    [InlineData("14 Harborview Ln, Plano", "Quellinger residence, 14 Harborview Ln, Plano")]
    [InlineData("12 Harbor View, Plano", "Quellinger residence, 12 Harbor View, Plano")]
    [InlineData("Quellinger residence, 14 Harborview Ln, Plano", "Quellinger residence, 14 Harborview Ln, Plano")]
    [InlineData("Harborview, Plano", "Quellinger residence, Harborview, Plano")]
    [InlineData("  ", "  ")]
    // What says neither the street nor the number is no correction of hers.
    [InlineData("9 Mill Rd, Plano", "9 Mill Rd, Plano")]
    [InlineData("General Delivery, Plano", "General Delivery, Plano")]
    [InlineData("Homeless", "Homeless")]
    [InlineData("12 Harborview Ln\nPlano", "Quellinger residence, 12 Harborview Ln\nPlano")]
    public void An_address_that_comes_back_keeps_the_name_it_was_shown_without(string sent, string kept)
    {
        var stored = Copy("Quellinger residence, 12 Harborview Ln, Plano", Home);
        Assert.Equal(new NameSnapshotAddressDto(Home, null, kept), Kept(stored, Sent(sent, Home)).PrimaryAddress);
        // Of another location it is another address, whatever it says.
        Assert.Equal(new NameSnapshotAddressDto(Other, null, sent), Kept(stored, Sent(sent, Other)).PrimaryAddress);
    }

    /// <summary>Two addresses can both have a unit, a crossing or a road known by its number: only the number or the name of the street makes them one.</summary>
    [Theory]
    [InlineData("12 Harborview Ln Apt 4, Plano", "900 Oak St Apt 7, Allen", false)]
    [InlineData("12 Harborview Ln Apt 4, Plano", "900 Oak St Apt 4, Allen", false)]
    [InlineData("12 Harborview Ln Apt 4, Plano", "12 Harborview Ln Apt 7, Plano", true)]
    [InlineData("12500 FM 1460, Georgetown", "900 FM 2478, McKinney", false)]
    [InlineData("12500 FM 1460, Georgetown", "12600 FM 1460, Georgetown", true)]
    [InlineData("4521 County Road 12, Anna", "77 County Road 341, Anna", false)]
    [InlineData("Harborview Ln & Oak St, Plano", "Elm St & Mill Rd, Plano", false)]
    [InlineData("Harborview Ln & Oak St, Plano", "Harborview Ln and Elm St, Plano", true)]
    [InlineData("4521 N Avenue K, Plano", "77 Avenue N, Plano", false)]
    // A road's number can stand against its class.
    [InlineData("Blue trailer, FM1460, Georgetown", "Blue trailer, CR201, Georgetown", false)]
    [InlineData("12500 FM1460, Georgetown", "FM1460, Georgetown", true)]
    [InlineData("12500 FM1460, Georgetown", "12600 FM 1460, Georgetown", true)]
    // A street that is called what a street type or a direction is.
    [InlineData("12 Bend Dr, Plano", "14 Bend Dr, Plano", true)]
    [InlineData("14 N Bend Dr, Plano", "22 N Cove Ct, Plano", false)]
    [InlineData("14 Bend Dr N, Plano", "30 Loop Dr N, Plano", false)]
    [InlineData("14 N Bend Dr, Plano", "22 Bend Dr, Plano", true)]
    [InlineData("14 N Loop, Plano", "22 N Cove, Plano", false)]
    [InlineData("14 North St, Plano", "22 N Street, Plano", true)]
    // With no house number, and its type or the space before its direction written in one of the two alone.
    [InlineData("N Loop, Plano", "N Loop Rd, Plano", true)]
    [InlineData("N Bend Dr, Plano", "N Bend, Plano", true)]
    [InlineData("N Loop, Plano", "S Loop Rd, Plano", false)]
    [InlineData("North St, Plano", "South St, Plano", false)]
    [InlineData("IH35E, Dallas", "IH 35 E, Dallas", true)]
    [InlineData("I-35 East, Dallas", "IH35E, Dallas", true)]
    [InlineData("IH35E Service Rd, Dallas", "IH 35 E Service Rd, Dallas", true)]
    [InlineData("IH 35 E Frontage Rd, Dallas", "IH35W Frontage Rd, Fort Worth", false)]
    [InlineData("IH35E, Dallas", "IH 35 W, Fort Worth", false)]
    [InlineData("IH 35, Dallas", "IH 35 E, Dallas", true)]
    [InlineData("IH 35, Dallas", "IH35E, Dallas", false)]
    // Called by a word that many places have, which is no street without its type.
    [InlineData("N Church, Plano", "N Church St, Plano", true)]
    [InlineData("N Church, Plano", "12 N Church St, Plano", true)]
    [InlineData("E Park, Plano", "E Park Blvd, Plano", true)]
    [InlineData("N Church, Plano", "N Park Blvd, Plano", false)]
    [InlineData("N Lake, Plano", "12 N Oak Dr, Plano", false)]
    public void Another_street_is_told_by_its_number_and_name(string shown, string sent, bool isCorrection) =>
        Assert.Equal(isCorrection ? $"Quellinger residence, {sent}" : sent,
            Kept(Copy($"Quellinger residence, {shown}", Home), Sent(sent, Home)).PrimaryAddress!.Address);

    /// <summary>Of an address with no street only the city is shown, or nothing: another address can be in the same city, and is no correction of hers.</summary>
    [Theory]
    [InlineData("Quellinger residence, Plano", "Plano, TX 75074", "Quellinger residence, Plano, TX 75074")]
    [InlineData("Quellinger residence, Plano", "Plano", "Quellinger residence, Plano")]
    [InlineData("Quellinger residence, Plano", "77 Oak St, Plano", "77 Oak St, Plano")]
    [InlineData("Quellinger residence, Plano", "General Delivery, Plano", "General Delivery, Plano")]
    [InlineData("Quellinger residence, Plano", "Homeless", "Homeless")]
    [InlineData("Quellinger residence, Harborview, Plano", "12 Harborview Ln, Plano", "Quellinger residence, 12 Harborview Ln, Plano")]
    [InlineData("Quellinger residence", "77 Oak St, Plano", "77 Oak St, Plano")]
    [InlineData("White trailer behind the Quellinger barn, Plano", "77 Oak St, Plano", "77 Oak St, Plano")]
    [InlineData("White trailer behind the Quellinger barn, Plano", "The Oaks Apartments, 77 Oak St, Plano", "The Oaks Apartments, 77 Oak St, Plano")]
    public void An_address_without_a_street_is_told_from_another_by_what_it_begins_with(string recorded, string sent, string kept) =>
        Assert.Equal(new NameSnapshotAddressDto(Home, null, kept), Kept(Copy(recorded, Home), Sent(sent, Home)).PrimaryAddress);

    [Fact]
    public void A_name_that_reads_as_a_street_is_no_street_the_caller_was_shown() => Assert.Equal(
        new NameSnapshotAddressDto(Lodge, null, "Quellinger Place, Plano, TX"), Kept(Copy("Quellinger Place, Plano", Lodge), Sent("Plano, TX", Lodge)).PrimaryAddress);

    [Fact]
    public void The_two_addresses_are_kept_each_by_itself()
    {
        var stored = Copy("Quellinger residence, 12 Harborview Ln, Plano", null, "Zephyrine farm, 9 Mill Rd, Plano");
        var kept = Kept(stored, new("Person", "Marblewick", PrimaryAddress: new(null, null, "12 Harborview Ln, Plano"), SecondaryAddress: new(null, null, "9 Mill Rd, Allen")));
        Assert.Equal(("Quellinger residence, 12 Harborview Ln, Plano", "Zephyrine farm, 9 Mill Rd, Allen"), (kept.PrimaryAddress!.Address, kept.SecondaryAddress!.Address));
    }

    [Fact]
    public void A_text_with_a_mark_in_it_is_kept_as_recorded_or_refused()
    {
        var stored = Copy("12 Harborview Ln, behind the Quellinger barn, Plano", Home);
        const string shown = "12 Harborview Ln, behind the [Withheld] barn, Plano";
        Assert.Equal(shown, Words.Shown(stored).Copy!.PrimaryAddress!.Address);
        Assert.Equal(stored.PrimaryAddress, Kept(stored, Sent(shown, Home)).PrimaryAddress);
        foreach (var sent in new[] { "14 Harborview Ln, behind the [Withheld] barn, Plano", "77 Oak St, [Withheld], Allen", "12 Harborview Ln, Plano" })
            Assert.Equal("AtTimeOfName.PrimaryAddress.Address",
                Assert.Single(Assert.Throws<ValidationException>(() => Kept(stored, Sent(sent, Home))).Errors).PropertyName);
        // With no street in it, by its other words, however common they are.
        // Its code tells the audit log to leave the row out for those who may not know that a name is hidden there.
        Assert.Equal(PseudonymScreens.TextWithheldCode, Assert.Single(Assert.Throws<ValidationException>(
            () => Kept(Copy("Quellinger's trailer, Plano", Home), Sent("Trailer, Plano", Home))).Errors).ErrorCode);
    }

    /// <summary>
    /// The marks do not count toward a text's length, so one that is too long only with them passes the validator and is refused by the save, with the field and the
    /// code that the audit log keeps of any other address that is too long.
    /// </summary>
    [Fact]
    public async Task An_address_too_long_with_its_marks_is_refused_as_any_other_that_is_too_long()
    {
        static NameSnapshotInput With(string text) => new("Person", "Marblewick", "Rhea", PrimaryAddress: new(null, null, text));
        var validator = new SaveArrestPageCommandValidator(TestAgencyClocks.Utc());
        var marked = With(string.Join(' ', Enumerable.Repeat(PseudonymText.Withheld, 60)));
        Assert.Empty(await RefusedAsync(marked));

        var error = Assert.Single(Assert.Throws<ValidationException>(() => Kept(Copy("12 Harborview Ln, Plano"), marked)).Errors);
        var ordinary = Assert.Single(await RefusedAsync(With(new string('x', LocationFieldRules.TextMaxLength + 1))));
        Assert.Equal((ordinary.PropertyName, ordinary.ErrorCode), (error.PropertyName, error.ErrorCode));

        async Task<IEnumerable<ValidationFailure>> RefusedAsync(NameSnapshotInput input) =>
            (await validator.ValidateAsync(new SaveArrestPageCommand(Guid.NewGuid(), Person, new DateTime(2026, 12, 1), null, "AR-1", AtTimeOfName: input)))
                .Errors.Where(e => e.PropertyName.EndsWith("Address.Address", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_the_version_of_a_copy_that_hid_the_name_is_the_records()
    {
        var stored = Copy("Quellinger residence, 12 Harborview Ln, Plano", Home);
        var save = Words.SaveOf(stored);
        var shown = PlaceWords.VersionShown(Version, Words.Shown(stored).AddressesShown!);
        Assert.Equal(Version, save.Version(Version, shown));
        Assert.NotEqual(Version, save.Version(Version, Version));
        Assert.Null(save.Version(Version, null));
        // Where nothing is hidden, the record's own.
        var open = Words.SaveOf(Copy("12 Harborview Ln, Plano", Home));
        Assert.Equal((Version, shown), (open.Version(Version, Version), open.Version(Version, shown)));
    }
}

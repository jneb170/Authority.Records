using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>An arrest's booking and state numbers (post-MVP item 5), read by the rules of the agency's state.</summary>
public sealed class ArrestTrackingTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private readonly Guid _arrestId = Guid.NewGuid();
    private readonly ArrestTrackingRules _texas = StateProfile.FromConfigValue("TX").ArrestTracking;

    private ArrestChargeLink Line(int counts = 1) => new(Jurisdiction, _arrestId, Guid.NewGuid(), User, 1, counts);

    private ArrestTracking New() => new(Jurisdiction, Guid.NewGuid(), _arrestId);

    // Worked by hand from DPS's rule: digits weighted 10 down to 2, plus the check digit (X is ten), divide by 11.
    [Theory]
    [InlineData("123456789X", "123456789X")]
    [InlineData("0123456789", "0123456789")]
    [InlineData("1100000100", "1100000100")]
    [InlineData(" 123-456-789 x ", "123456789X")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void A_texas_TRN_is_stored_without_spaces_or_hyphens(string? typed, string? stored) => Assert.Equal(stored, _texas.ReadNumber(typed));

    [Theory]
    [InlineData("1234567890", "doesn't match")]   // the check digit is X
    [InlineData("123456798X", "doesn't match")]   // two digits changed places
    [InlineData("0123456788", "doesn't match")]
    [InlineData("0000000000", "doesn't match")]   // a placeholder the check digit alone would let through
    [InlineData("12345678X", "ten characters")]
    [InlineData("12345678901", "ten characters")]
    [InlineData("X123456789", "ten characters")]
    [InlineData("12345678९X", "ten characters")]  // a digit, but not one of 0 to 9
    public void A_mistyped_texas_TRN_is_refused_and_says_why(string typed, string says)
    {
        var refused = Assert.Throws<DomainException>(() => _texas.ReadNumber(typed));
        Assert.Equal(ArrestTrackingRules.NumberCode, refused.Code);
        Assert.Contains(says, refused.Message);
    }

    [Theory]
    [InlineData("5123456", "05123456")]
    [InlineData("05123456", "05123456")]
    [InlineData("TX05123456", "05123456")]
    [InlineData("tx 5123456", "05123456")]
    [InlineData("", null)]
    public void A_texas_SID_keeps_its_leading_zeros(string typed, string? stored) => Assert.Equal(stored, _texas.ReadStateId(typed));

    [Theory]
    [InlineData("123456789")]
    [InlineData("00000000")]
    [InlineData("A1234567")]
    [InlineData("TX")]
    public void A_wrong_texas_SID_is_refused(string typed) =>
        Assert.Equal(ArrestTrackingRules.StateIdCode, Assert.Throws<DomainException>(() => _texas.ReadStateId(typed)).Code);

    [Theory]
    [InlineData("a001", "A001")]
    [InlineData("A 999", "A999")]
    public void A_texas_TRS_is_A_and_three_digits(string typed, string stored) => Assert.Equal(stored, _texas.ReadSuffix(typed));

    [Theory]
    [InlineData("A000", "from A001")]
    [InlineData("B001", "from A001")]
    [InlineData("A01", "from A001")]
    [InlineData("C001", "prosecutor")]
    [InlineData("D012", "prosecutor")]
    public void Another_TRS_is_refused_and_says_whose_it_is(string typed, string says) =>
        Assert.Contains(says, Assert.Throws<DomainException>(() => _texas.ReadSuffix(typed)).Message);

    [Fact]
    public void Another_state_has_plain_names_and_no_texas_format()
    {
        var rules = StateProfile.FromConfigValue("OK").ArrestTracking;

        Assert.Equal("OK-2026-1", rules.ReadNumber(" OK-2026-1 "));
        Assert.Equal("5123456", rules.ReadStateId("5123456"));
        Assert.Equal("C1", rules.ReadSuffix("C1"));
        Assert.Throws<DomainException>(() => rules.ReadNumber("a number"));
        Assert.Throws<DomainException>(() => rules.ReadNumber(new string('1', 21)));
        foreach (var name in new[] { rules.NumberLabel, rules.ShortNumberLabel, rules.SuffixLabel, rules.ShortSuffixLabel, rules.StateIdLabel })
            Assert.DoesNotMatch("TRN|TRS|Texas|DPS", name);
        // An agency whose settings could not be read is no Texas agency.
        Assert.Same(rules, StateProfile.Unknown.ArrestTracking);
    }

    [Fact]
    public void A_save_of_new_numbers_raises_which_changed_and_never_what_they_are()
    {
        var line = Line(counts: 2);
        var numbers = New();

        Assert.True(numbers.Set("B-26/118", "123456789X", "5123456", [line], [(line.Id, ["A002", "a001"])], _texas, User));

        Assert.Equal(("B-26/118", "123456789X", "05123456"), (numbers.BookingNumber, numbers.StateTrackingNumber, numbers.StateIdNumber));
        Assert.Equal(["A001", "A002"], numbers.Suffixes.Select(s => s.Suffix).Order());
        var raised = Assert.IsType<ArrestTrackingUpdatedDomainEvent>(Assert.Single(numbers.DomainEvents));
        Assert.Equal([ArrestTracking.BookingNumberField, ArrestTracking.NumberField, ArrestTracking.StateIdField, ArrestTracking.SuffixesField], raised.ChangedFields);
        Assert.DoesNotContain("05123456", raised.ToString());
    }

    [Fact]
    public void The_same_numbers_again_change_nothing()
    {
        var line = Line();
        var numbers = New();
        numbers.Set("118", "123456789X", null, [line], [(line.Id, ["A001"])], _texas, User);
        numbers.ClearDomainEvents();
        var version = numbers.NumbersVersion;

        Assert.False(numbers.Set(" 118 ", "123-456-789-X", " ", [line], [(line.Id, ["a001", ""])], _texas, User));

        Assert.Equal(version, numbers.NumbersVersion);
        Assert.Empty(numbers.DomainEvents);
    }

    [Fact]
    public void Suffixes_left_out_stay_and_an_empty_list_clears_them()
    {
        var line = Line();
        var numbers = New();
        numbers.Set("118", null, null, [line], [(line.Id, ["A001"])], _texas, User);

        numbers.Set("119", null, null, [], null, _texas, User);
        Assert.Equal("A001", Assert.Single(numbers.Suffixes).Suffix);

        numbers.Set("119", null, null, [line], [], _texas, User);
        Assert.Empty(numbers.Suffixes);
    }

    [Fact]
    public void A_line_has_at_most_one_suffix_for_each_count_and_none_is_on_the_arrest_twice()
    {
        var one = Line();
        var two = Line(counts: 2);

        Assert.Equal(ArrestTracking.TooManySuffixesCode, Refused([(one.Id, ["A001", "A002"])]));
        Assert.Equal(ArrestTracking.TooManySuffixesCode, Refused([(one.Id, ["A001"]), (one.Id, ["A002"])]));
        Assert.Equal(ArrestTracking.SuffixTwiceCode, Refused([(one.Id, ["A001"]), (two.Id, ["a001"])]));
        Assert.Equal(ArrestTracking.SuffixTwiceCode, Refused([(two.Id, ["A003", "A003"])]));
        Assert.Equal(ArrestTrackingRules.SuffixCode, Refused([(Guid.NewGuid(), ["A001"])]));

        string? Refused(IReadOnlyCollection<(Guid, IReadOnlyList<string>)> suffixes) =>
            Assert.Throws<DomainException>(() => New().Set(null, null, null, [one, two], suffixes, _texas, User)).Code;
    }

    [Fact]
    public void A_save_over_newer_numbers_is_refused()
    {
        var numbers = New();
        numbers.Set("118", null, null, [], null, _texas, User);

        ArrestTracking.EnsureVersion(null, null);
        ArrestTracking.EnsureVersion(numbers, numbers.NumbersVersion);
        Assert.Throws<RecordVersionConflictException>(() => ArrestTracking.EnsureVersion(numbers, null));
        Assert.Throws<RecordVersionConflictException>(() => ArrestTracking.EnsureVersion(numbers, Guid.NewGuid()));
        Assert.Throws<RecordVersionConflictException>(() => ArrestTracking.EnsureVersion(null, Guid.NewGuid()));
    }

    [Fact]
    public void A_charge_line_changes_only_when_what_it_says_does()
    {
        var line = Line();
        line.ClearDomainEvents();

        Assert.False(line.Change(1, null, null, User));
        Assert.True(line.PlaceAt(2));
        Assert.False(line.PlaceAt(2));
        Assert.Empty(line.DomainEvents);

        Assert.True(line.Change(3, new DateOnly(2026, 11, 2), true, User));
        var changed = Assert.IsType<ArrestChargeChangedDomainEvent>(Assert.Single(line.DomainEvents));
        Assert.Equal((3, new DateOnly(2026, 11, 2), true, User), (changed.Counts, changed.OffenseDate, changed.FamilyViolence, changed.UserId));

        Assert.Equal(ArrestChargeLink.CountsCode, Assert.Throws<DomainException>(() => line.Change(0, null, null, User)).Code);
        Assert.Equal(ArrestChargeLink.CountsCode, Assert.Throws<DomainException>(() => Line(100)).Code);
    }
}

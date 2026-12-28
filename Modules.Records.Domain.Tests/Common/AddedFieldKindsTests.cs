using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>What each kind of answer takes, the one form it is stored in, and what it says of what it refuses (roadmap 4.11, D3).</summary>
public sealed class AddedFieldKindsTests
{
    [Theory]
    [InlineData("203.0.113.5", "203.0.113.5")]
    [InlineData("  203.0.113.5  ", "203.0.113.5")]
    [InlineData("0.0.0.0", "0.0.0.0")]
    [InlineData("255.255.255.255", "255.255.255.255")]
    [InlineData("2001:0DB8:0000:0000:0000:0000:0000:0001", "2001:db8::1")]
    [InlineData("2001:DB8::1", "2001:db8::1")]
    [InlineData("::1", "::1")]
    // An IPv4 address written inside an IPv6 one is that IPv4 address, both ways of writing it.
    [InlineData("::ffff:203.0.113.5", "203.0.113.5")]
    [InlineData("::FFFF:cb00:7105", "203.0.113.5")]
    public void An_address_is_stored_one_way_however_it_was_typed(string typed, string stored) =>
        Assert.Equal(stored, Read(AddedFieldKind.IpAddress, typed).Value?.ToString());

    [Theory]
    // Fewer than four parts, which the framework reads as another address than it looks.
    [InlineData("10.1", "all four numbers")]
    [InlineData("3405803781", "all four numbers")]
    [InlineData("198.51.100.", "all four numbers")]
    [InlineData("198.51.100.5.1", "all four numbers")]
    [InlineData("010.0.0.1", "zeros at the front")]
    [InlineData("203.0.113.256", "0 to 255")]
    [InlineData("203.0.113.5:8080", "port")]
    [InlineData("[2001:db8::1]:443", "port")]
    [InlineData("[2001:db8::1]", "brackets")]
    [InlineData("fe80::1%eth0", "%")]
    [InlineData("203.0.113.0/24", "range")]
    [InlineData("2001:db8::/32", "range")]
    [InlineData("203.0.113.5-203.0.113.9", "range")]
    [InlineData("reporter's house", "Enter an IP address")]
    [InlineData("2001:db8:::1", "Enter an IP address")]
    [InlineData("::ffff:010.0.0.1", "Enter an IP address")]
    [InlineData("::ffff:10.1", "Enter an IP address")]
    [InlineData("0x7f.0.0.1", "Enter an IP address")]
    [InlineData("%", "Enter an IP address")]
    [InlineData("/", "Enter an IP address")]
    [InlineData(":", "Enter an IP address")]
    [InlineData("[", "Enter an IP address")]
    public void What_is_not_one_address_written_in_full_is_refused_and_told_what_is_wrong(string typed, string says) =>
        Refuses(AddedFieldKind.IpAddress, typed, says);

    [Theory]
    [InlineData("12", "12")]
    [InlineData("12.50", "12.5")]
    [InlineData("-3.1416", "-3.1416")]
    [InlineData("007", "7")]
    [InlineData(".5", "0.5")]
    [InlineData("-0", "0")]
    [InlineData("99999999999.9999", "99999999999.9999")]
    [InlineData("999999999999999", "999999999999999")]
    public void A_number_is_stored_as_the_number_it_is(string typed, string stored) =>
        Assert.Equal(stored, Read(AddedFieldKind.Number, typed).Value?.ToString());

    [Theory]
    [InlineData("1.23456", "4 digits after the point")]
    [InlineData("1234567890123456", "15 digits")]
    [InlineData("123456789012.3456", "15 digits")]
    [InlineData("1,200", "without commas")]
    [InlineData("12 lb", "without commas")]
    [InlineData("1e5", "without commas")]
    [InlineData("--1", "without commas")]
    [InlineData("1.2.3", "without commas")]
    [InlineData("-", "without commas")]
    [InlineData(".", "without commas")]
    [InlineData("١٢", "without commas")]
    public void What_is_not_a_plain_number_is_refused(string typed, string says) => Refuses(AddedFieldKind.Number, typed, says);

    [Theory]
    [InlineData("24-1138", "24-1138")]
    [InlineData("a/7.B", "a/7.B")]
    [InlineData("7", "7")]
    public void A_reference_number_is_stored_as_typed(string typed, string stored) =>
        Assert.Equal(stored, Read(AddedFieldKind.ReferenceNumber, typed).Value?.ToString());

    [Fact]
    public void A_reference_number_of_the_longest_length_is_taken_and_one_longer_is_not()
    {
        Assert.NotNull(Read(AddedFieldKind.ReferenceNumber, new string('1', AddedFieldKinds.ReferenceNumberMaxLength)).Value);
        Refuses(AddedFieldKind.ReferenceNumber, new string('1', AddedFieldKinds.ReferenceNumberMaxLength + 1), "at most 50");
    }

    [Theory]
    [InlineData("SMITH", "at least one digit")]
    [InlineData("John Smith 1985", "spaces")]
    [InlineData("24_1138", "Use only")]
    [InlineData("n°7", "Use only")]
    public void A_reference_number_that_could_be_a_name_or_a_sentence_is_refused(string typed, string says) =>
        Refuses(AddedFieldKind.ReferenceNumber, typed, says);

    [Theory]
    [InlineData("2026-12-24", true)]
    [InlineData("1900-01-01", true)]
    [InlineData("0026-12-24", false)]
    [InlineData("2026-02-30", false)]
    [InlineData("12/24/2026", false)]
    [InlineData("2026-12-24T10:00", false)]
    public void A_date_is_a_calendar_date_with_no_time(string typed, bool taken)
    {
        var read = Read(AddedFieldKind.Date, typed);
        Assert.Equal(taken ? typed : null, read.Value?.ToString());
        Assert.Equal(taken, read.Problem is null);
    }

    [Theory]
    [InlineData("Yes", true)]
    [InlineData("no", false)]
    public void Yes_and_no_are_answers(string typed, bool answer) => Assert.Equal(answer, Read(AddedFieldKind.YesNo, typed).Value?.YesNo);

    [Fact]
    public void Another_word_is_no_answer_to_a_yes_or_no_question() => Refuses(AddedFieldKind.YesNo, "maybe", "yes or no");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nothing_typed_is_no_answer_and_no_problem_for_every_kind(string? typed) =>
        Assert.All(Enum.GetValues<AddedFieldKind>(), kind => Assert.Equal(default, Read(kind, typed)));

    [Fact]
    public void Every_kind_has_a_name_people_read() =>
        Assert.Equal(["Yes or no", "Number", "Date", "IP address", "Reference number"], Enum.GetValues<AddedFieldKind>().Select(AddedFieldKinds.Label));

    private static AddedFieldReading Read(AddedFieldKind kind, string? typed) => AddedFieldKinds.Read(kind, typed);

    private static void Refuses(AddedFieldKind kind, string typed, string says)
    {
        var (value, problem) = Read(kind, typed);
        Assert.Null(value);
        Assert.Contains(says, problem, StringComparison.OrdinalIgnoreCase);
        // What was typed may be somebody's own: the words never repeat it.
        if (typed.Length > 3)
            Assert.DoesNotContain(typed, problem, StringComparison.OrdinalIgnoreCase);
    }
}

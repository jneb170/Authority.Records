using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Tests.Matching;

public sealed class DateOfBirthComparerTests
{
    [Theory]
    [InlineData("1985-03-07", "1985-03-07", DateOfBirthComparison.Exact)]
    [InlineData("1985-03-07", "1985-07-03", DateOfBirthComparison.DayMonthSwapped)]
    [InlineData("1985-03-07", "1958-03-07", DateOfBirthComparison.Transposed)]
    [InlineData("1985-03-12", "1985-03-21", DateOfBirthComparison.Transposed)]
    [InlineData("1985-03-07", "1986-03-07", DateOfBirthComparison.OneDigitDifferent)]
    [InlineData("1985-03-07", "1985-03-08", DateOfBirthComparison.OneDigitDifferent)]
    [InlineData("1985-03-07", "1990-11-23", DateOfBirthComparison.Different)]
    [InlineData("1985-03-07", "1985-04-08", DateOfBirthComparison.Different)]
    public void Compare_RecognisesKeyingErrors(string a, string b, DateOfBirthComparison expected) =>
        Assert.Equal(expected, DateOfBirthComparer.Compare(DateTime.Parse(a), DateTime.Parse(b)));

    [Fact]
    public void Compare_IgnoresTheTimeOfDay() =>
        Assert.Equal(DateOfBirthComparison.Exact,
            DateOfBirthComparer.Compare(new DateTime(1990, 1, 2, 13, 0, 0), new DateTime(1990, 1, 2)));

    [Fact]
    public void Compare_IsUnknown_WhenEitherDateIsMissing()
    {
        Assert.Equal(DateOfBirthComparison.Unknown, DateOfBirthComparer.Compare(null, DateTime.Today));
        Assert.Equal(DateOfBirthComparison.Unknown, DateOfBirthComparer.Compare(DateTime.Today, null));
    }

    [Fact]
    public void Compare_SameDayAndMonth_IsExactNotSwapped() =>
        Assert.Equal(DateOfBirthComparison.Exact,
            DateOfBirthComparer.Compare(new DateTime(1990, 5, 5), new DateTime(1990, 5, 5)));
}

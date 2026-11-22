namespace Modules.Records.Domain.Matching;

/// <summary>How two dates of birth compare, including the keying errors the skill calls out.</summary>
public enum DateOfBirthComparison
{
    /// <summary>One or both dates are missing.</summary>
    Unknown,
    Exact,
    /// <summary>Day and month swapped: 03/07 entered as 07/03.</summary>
    DayMonthSwapped,
    /// <summary>Two adjacent digits of YYYYMMDD transposed: 1985 entered as 1958.</summary>
    Transposed,
    /// <summary>Exactly one digit of YYYYMMDD differs.</summary>
    OneDigitDifferent,
    Different
}

public static class DateOfBirthComparer
{
    public static DateOfBirthComparison Compare(DateTime? first, DateTime? second)
    {
        if (first is null || second is null)
            return DateOfBirthComparison.Unknown;

        var a = first.Value.Date;
        var b = second.Value.Date;
        if (a == b)
            return DateOfBirthComparison.Exact;

        if (a.Year == b.Year && a.Month == b.Day && a.Day == b.Month)
            return DateOfBirthComparison.DayMonthSwapped;

        var x = a.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var y = b.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);

        var differing = new List<int>(2);
        for (var i = 0; i < x.Length; i++)
        {
            if (x[i] != y[i])
            {
                differing.Add(i);
                if (differing.Count > 2)
                    return DateOfBirthComparison.Different;
            }
        }

        if (differing.Count == 1)
            return DateOfBirthComparison.OneDigitDifferent;

        if (differing.Count == 2
            && differing[1] == differing[0] + 1
            && x[differing[0]] == y[differing[1]]
            && x[differing[1]] == y[differing[0]])
            return DateOfBirthComparison.Transposed;

        return DateOfBirthComparison.Different;
    }
}

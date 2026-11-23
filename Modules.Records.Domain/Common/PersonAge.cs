namespace Modules.Records.Domain.Common;

/// <summary>Age in whole years on a date, as reports and NIBRS count it (the birthday itself counts).</summary>
public static class PersonAge
{
    /// <summary>The oldest age a report accepts, estimated or worked out.</summary>
    public const int Maximum = 120;

    /// <summary>The age on <paramref name="on"/>, or null when either date is unknown or the date is before the birth.</summary>
    public static int? On(DateTime? dateOfBirth, DateTime? on)
    {
        if (dateOfBirth is not { } dob || on is not { } date)
            return null;

        var birth = dob.Date;
        var day = date.Date;
        if (day < birth)
            return null;

        var age = day.Year - birth.Year;
        if (day < birth.AddYears(age))
            age--;
        return age;
    }
}

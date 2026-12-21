using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common;

/// <summary>
/// An estimated age range, for a person whose date of birth is not known ("unknown, 20 to 30"). The one rule for every
/// record that keeps one: a report's people (<see cref="NameInvolvement"/>) and a field contact's
/// (<see cref="FieldContactPerson"/>).
/// </summary>
public static class EstimatedAge
{
    /// <summary>
    /// The range as kept: an estimate given as one number is an exact estimate. Refused for a business, for a person
    /// whose copy on the record has a date of birth, and outside 0 to <see cref="PersonAge.Maximum"/>.
    /// </summary>
    public static (int? Low, int? High) Check(int? estimatedLow, int? estimatedHigh, ReportPersonSnapshot? snapshot)
    {
        var low = estimatedLow ?? estimatedHigh;
        var high = estimatedHigh ?? estimatedLow;
        if (low is null)
            return (null, null);

        if (snapshot?.IsBusiness == true)
            throw new DomainException("report.person.age", "A business has no age.");
        if (snapshot?.DateOfBirth is not null)
            throw new DomainException("report.person.age",
                "The report has the person's date of birth, so the age is worked out from it; an estimate is for someone whose date of birth is not known.");
        if (low < 0 || high > PersonAge.Maximum)
            throw new DomainException("report.person.age", $"An estimated age must be between 0 and {PersonAge.Maximum}.");
        if (low > high)
            throw new DomainException("report.person.age", "The lower estimated age cannot be above the higher one.");
        return (low, high);
    }
}

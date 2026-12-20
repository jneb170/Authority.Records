using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// Another name the person or business is known by: an alias (AKA), a maiden or prior name,
/// a moniker, or a misspelling seen on a document. The type is an
/// <see cref="PicklistTypes.AliasType"/> item. For an organization, an alias is its legal name, a trade name
/// (doing business as) or a name it had before (roadmap 1.13, D6).
/// <para>
/// <see cref="FromDate"/> and <see cref="ToDate"/> are the calendar dates the name was used, either or both unknown
/// (null), the end never before the start and neither in the future: an organization's names change over time, and a
/// prior name ends on the day it was replaced.
/// </para>
/// </summary>
public sealed class NameAlias : NameProfileItem
{
    public Guid? AliasTypeId { get; private set; }
    public string LastOrBusinessName { get; private set; } = string.Empty;
    public string? FirstName { get; private set; }
    public string? MiddleName { get; private set; }
    public DateTime? FromDate { get; private set; }
    public DateTime? ToDate { get; private set; }

    public override string Kind => NameProfileItemKinds.Alias;

    private NameAlias() { } // EF Core materialization

    internal NameAlias(
        Guid nameId, Guid jurisdictionId, Guid recordedByUserId, SourceReport? source,
        Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName,
        DateTime? fromDate = null, DateTime? toDate = null)
        : base(nameId, jurisdictionId, recordedByUserId, source)
    {
        Set(aliasTypeId, lastOrBusinessName, firstName, middleName);
        SetDates(fromDate, toDate);
    }

    /// <param name="dates">The dates the name was used, both replaced (a null in it clears that one); null keeps the stored
    /// dates, so a caller that never sends them (the classic profile panel) clears nothing.</param>
    internal void Update(
        Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName, SourceReport? source,
        (DateTime? FromDate, DateTime? ToDate)? dates = null)
    {
        // The dates are checked before anything changes, so a refused correction leaves the row as it was.
        if (dates is { } checkedDates)
            EnsureDateRange(checkedDates.FromDate, checkedDates.ToDate);
        Set(aliasTypeId, lastOrBusinessName, firstName, middleName);
        if (dates is { } given)
            SetDates(given.FromDate, given.ToDate);
        TakeSource(source);
    }

    internal bool IsSameAs(string lastOrBusinessName, string? firstName, string? middleName) =>
        Same(LastOrBusinessName, lastOrBusinessName) && Same(FirstName, firstName) && Same(MiddleName, middleName);

    private void Set(Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName)
    {
        AliasTypeId = aliasTypeId;
        LastOrBusinessName = Required(lastOrBusinessName, "Alias last or business name");
        FirstName = Optional(firstName);
        MiddleName = Optional(middleName);
    }

    private void SetDates(DateTime? fromDate, DateTime? toDate)
    {
        EnsureDateRange(fromDate, toDate);
        FromDate = fromDate?.Date;
        ToDate = toDate?.Date;
    }

    private static bool Same(string? a, string? b) =>
        string.Equals(a?.Trim() ?? string.Empty, b?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
}

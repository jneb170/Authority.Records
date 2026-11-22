using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// Where the person works or worked, with an occupation and dates. The employer can link to a
/// business entry in the name index; the employer name is kept as text either way, as given.
/// </summary>
public sealed class NameEmployer : NameProfileItem
{
    public string EmployerName { get; private set; } = string.Empty;

    /// <summary>The employer's own entry in the name index, when it has one (a business name).</summary>
    public Guid? EmployerNameId { get; private set; }

    public string? Occupation { get; private set; }
    public DateTime? FromDate { get; private set; }
    public DateTime? ToDate { get; private set; }

    public override string Kind => NameProfileItemKinds.Employer;

    private NameEmployer() { } // EF Core materialization

    internal NameEmployer(
        Guid nameId, Guid jurisdictionId, Guid recordedByUserId, SourceReport? source,
        string employerName, Guid? employerNameId, string? occupation, DateTime? fromDate, DateTime? toDate)
        : base(nameId, jurisdictionId, recordedByUserId, source)
    {
        Set(employerName, employerNameId, occupation, fromDate, toDate);
    }

    internal void Update(string employerName, Guid? employerNameId, string? occupation, DateTime? fromDate, DateTime? toDate, SourceReport? source)
    {
        Set(employerName, employerNameId, occupation, fromDate, toDate);
        TakeSource(source);
    }

    /// <summary>The business this row names was merged into, or back out of, another index entry.</summary>
    internal void PointEmployerAt(Guid employerNameId) => EmployerNameId = employerNameId;

    private void Set(string employerName, Guid? employerNameId, string? occupation, DateTime? fromDate, DateTime? toDate)
    {
        if (employerNameId == NameId)
            throw new Common.Exceptions.DomainException("name.profile.employer.self", "A name cannot be its own employer.");

        EnsureDateRange(fromDate, toDate);
        EmployerName = Required(employerName, "Employer name");
        EmployerNameId = employerNameId;
        Occupation = Optional(occupation);
        FromDate = fromDate?.Date;
        ToDate = toDate?.Date;
    }
}

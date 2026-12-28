using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A wording of a field an agency added (roadmap 4.11, D6): what people read for it, and from when. An answer will name the wording
/// it was given under. While no report can hold an answer a field has one wording, changed in place.
/// </summary>
public sealed class AddedFieldVersion : Entity, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid AddedFieldId { get; private set; }
    public string Label { get; private set; } = string.Empty;

    /// <summary>The line of help under the field, or null for none.</summary>
    public string? Help { get; private set; }

    public DateTime FromUtc { get; private set; }

    private AddedFieldVersion() { } // EF

    internal AddedFieldVersion(AddedField field, string label, string? help, DateTime fromUtc)
    {
        Id = Guid.NewGuid();
        JurisdictionId = field.JurisdictionId;
        AgencyId = field.AgencyId;
        AddedFieldId = field.Id;
        Label = label;
        Help = help;
        FromUtc = fromUtc;
    }

    internal void Reword(string label, string? help) => (Label, Help) = (label, help);
}

using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Violations;

namespace Modules.Records.Application.Citations.Queries.GetViolationFlags;

/// <summary>
/// The violation boxes an officer may tick on a citation (<see cref="ViolationFlagCatalog"/>), in the order the entry
/// form and the printed form show them, so a client draws the same boxes without a list of its own. The catalog is
/// the same for every agency: the boxes are the citation's facts, not a state's form.
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.Reference)]
public sealed record GetViolationFlagsQuery : IRequest<IReadOnlyList<ViolationFlagDto>>;

/// <summary>One violation box.</summary>
/// <param name="Key">The key a citation's <c>violationFlags</c> carries, by name.</param>
/// <param name="Label">The box's label.</param>
/// <param name="Section">The section it is in, by name: <c>Offense</c>, <c>Contributor</c>, <c>Dodge</c> or <c>Collision</c>.</param>
/// <param name="SectionTitle">The section's heading.</param>
public sealed record ViolationFlagDto(ViolationFlagKey Key, string Label, string Section, string SectionTitle);

public sealed class GetViolationFlagsHandler : IRequestHandler<GetViolationFlagsQuery, IReadOnlyList<ViolationFlagDto>>
{
    private static readonly IReadOnlyList<ViolationFlagDto> Flags = ViolationFlagCatalog.Definitions
        .Select(d => new ViolationFlagDto(d.Key, d.Label, d.Section.ToString(), ViolationFlagCatalog.SectionTitle(d.Section)))
        .ToList();

    public Task<IReadOnlyList<ViolationFlagDto>> Handle(GetViolationFlagsQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(Flags);
}

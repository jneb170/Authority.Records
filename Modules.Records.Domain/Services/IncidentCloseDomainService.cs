using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainInvariants.IncidentClose;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Services;

public sealed class IncidentCloseDomainService
{
    private readonly IArrestRepository _arrestRepository;
    private readonly ICitationRepository _citationRepository;
    private readonly IncidentCanBeClosedInvariant _invariant;

    public IncidentCloseDomainService(
        IArrestRepository arrestRepository,
        ICitationRepository citationRepository,
        IJurisdictionRulesService jurisdictionRules)
    {
        _arrestRepository = arrestRepository
            ?? throw new ArgumentNullException(nameof(arrestRepository));
        _citationRepository = citationRepository
            ?? throw new ArgumentNullException(nameof(citationRepository));

        _invariant = new IncidentCanBeClosedInvariant(
            jurisdictionRules ?? throw new ArgumentNullException(nameof(jurisdictionRules)));
    }

    /// <summary>
    /// Refuses the close while a linked arrest or citation is unfinished. Every linked record counts, whatever
    /// <paramref name="reader"/> can read; while the closer cannot read a linked type, the refusal names no type and no
    /// count, the readable type's included.
    /// </summary>
    public async Task ValidateCanCloseAsync(
        Incident incident,
        bool isForced,
        IncidentCloseReader reader,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (isForced)
            return;

        var arrests = await _arrestRepository
            .GetByIncidentIdAsync(incident.Id, cancellationToken);

        var citations = await _citationRepository
            .GetByIncidentIdAsync(incident.Id, cancellationToken);

        var context = new IncidentCloseContext(incident, arrests, citations, reader);
        var result = _invariant.Check(context);

        if (!result.IsValid)
        {
            // Several withheld checks give the same reason once (arrests not finalized and not closed, say).
            var violations = result.Violations.Distinct().ToList();
            var reasons = string.Join(" ", violations.Select(v => v.Reason));
            var code = violations[0].ErrorCode;
            throw new DomainException(code, reasons);
        }
    }
}

using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Citations.Queries.GetCitationPrintNotices;

/// <summary>
/// The legal notices the active agency's printed citation carries, from its state
/// (<see cref="StateProfile"/>): in Texas, the notice about alternatives to paying the full fine and costs
/// (CCP art. 14.06(b)(4), worded by the agency's <see cref="ConfigurationKeys.CitationFineAlternativesNotice"/>
/// or the state default) and the firearm admonishment (art. 14.06(b)(5), fixed by law). Both are null
/// outside Texas, so another state's citation never carries a Texas notice. It also says whether the RACE box prints
/// the state's combined race-or-ethnicity category (<see cref="StateProfile.HasCitationRaceOrEthnicityList"/>), and
/// carries the agency's compliment and complaint contacts that are set (Texas: art. 2B.0053(b)(4),
/// <see cref="ConfigurationKeys.CitationComplaintPhone"/> and the two beside it), none outside a state with the duty.
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.Reference)]
public sealed record GetCitationPrintNoticesQuery : IRequest<CitationPrintNoticesDto>;

/// <summary>Notices printed on a citation; a null notice is not printed.</summary>
/// <param name="RaceOrEthnicityCategory">The RACE box prints the category of the state's combined list
/// (<see cref="CitationRaceOrEthnicity"/>), not the race picklist's label.</param>
/// <param name="ComplaintPhone">The telephone number to make a compliment or complaint, or null when not printed.</param>
/// <param name="ComplaintMailingAddress">The mailing address to make a compliment or complaint, or null when not printed.</param>
/// <param name="ComplaintEmail">The e-mail address to make a compliment or complaint, or null when not printed.</param>
public sealed record CitationPrintNoticesDto(
    string? FineAlternatives,
    string? FirearmAdmonishment,
    bool RaceOrEthnicityCategory = false,
    string? ComplaintPhone = null,
    string? ComplaintMailingAddress = null,
    string? ComplaintEmail = null)
{
    public static CitationPrintNoticesDto None { get; } = new(null, null);
}

public sealed class GetCitationPrintNoticesHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<GetCitationPrintNoticesQuery, CitationPrintNoticesDto>
{
    public async Task<CitationPrintNoticesDto> Handle(GetCitationPrintNoticesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenantProvider.GetAgencyId();
        if (agencyId == Guid.Empty)
            return CitationPrintNoticesDto.None;

        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var state = settings.State;

        // Each resolves to null outside a state that has the notice or the duty (SettingsCatalog), whatever is stored.
        return new CitationPrintNoticesDto(
            settings.Effective(ConfigurationKeys.CitationFineAlternativesNotice),
            state.CitationFirearmAdmonishment,
            state.HasCitationRaceOrEthnicityList,
            settings.Effective(ConfigurationKeys.CitationComplaintPhone),
            settings.Effective(ConfigurationKeys.CitationComplaintMailingAddress),
            settings.Effective(ConfigurationKeys.CitationComplaintEmail));
    }
}

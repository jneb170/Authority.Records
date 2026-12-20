using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;

namespace Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;

public sealed class SaveOrganizationDetailsCommandValidator : AbstractValidator<SaveOrganizationDetailsCommand>
{
    public SaveOrganizationDetailsCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();
        RuleFor(x => x.OrganizationType).OrganizationType();
        RuleFor(x => x.ClosedOn).NotAfterAgencyToday(agencyClock);
    }
}

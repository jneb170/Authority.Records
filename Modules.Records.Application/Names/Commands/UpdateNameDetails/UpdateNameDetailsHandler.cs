using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Commands.UpdateNameDetails;

public sealed class UpdateNameDetailsHandler : IRequestHandler<UpdateNameDetailsCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public UpdateNameDetailsHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task Handle(UpdateNameDetailsCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var query = _dbContext.Names.Where(n => n.Id == request.NameId && n.JurisdictionId == jurisdictionId);

        // Descriptor history is loaded so a changed description is kept as history, and the
        // other dates of birth so the primary one cannot repeat one of them.
        var currentType = await query.Select(n => n.NameType).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");
        query = query.Include(n => n.DescriptorHistory).Include(n => n.AdditionalDatesOfBirth);

        // A person becoming a business must hold no detail only a person can have.
        if (currentType == NameTypes.Person && request.NameType != NameTypes.Person)
            query = query.Include(n => n.ScarsMarksTattoos).Include(n => n.Employers);

        var name = await query.FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");

        name.SetLocations(request.PrimaryLocationId, request.SecondaryLocationId, _modificationContext);
        name.UpdateDetails(
            request.NameType,
            request.LastOrBusinessName,
            request.FirstName,
            request.MiddleName,
            request.SexId,
            request.RaceId,
            request.DateOfBirth,
            request.DriversLicenseNumber,
            request.DriversLicenseStateId,
            request.HeightInches,
            request.WeightLbs,
            request.HairColorId,
            request.EyeColorId,
            request.SuffixId,
            request.PlaceOfBirth,
            request.FbiNumber,
            request.LocalNumber,
            request.SocialSecurityNumber,
            request.IsCitizen,
            request.DeceasedDate,
            _modificationContext,
            request.PrimaryPhone,
            request.PrimaryPhoneExtension,
            request.WorkPhone,
            request.WorkPhoneExtension,
            request.OtherPhone,
            request.OtherPhoneExtension,
            request.EthnicityId,
            request.SkinToneId,
            request.IsUnidentified,
            request.FingerprintClassification,
            request.ModusOperandi);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

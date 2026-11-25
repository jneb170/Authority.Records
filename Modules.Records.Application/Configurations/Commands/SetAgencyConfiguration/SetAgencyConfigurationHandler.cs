using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using FluentValidation;
using FluentValidation.Results;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;

public sealed class SetAgencyConfigurationHandler : IRequestHandler<SetAgencyConfigurationCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public SetAgencyConfigurationHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<Guid> Handle(SetAgencyConfigurationCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var value = Canonical(request.Key, request.Value);
        await EnsureNotBelowStateFloorAsync(request.Key, value, agencyId, cancellationToken);

        var existing = await _dbContext.AgencyConfigurations
            .FirstOrDefaultAsync(c => c.AgencyId == agencyId && c.Key == request.Key, cancellationToken);

        if (existing is not null)
        {
            existing.Update(value);
            await _dbContext.SaveChangesAsync(cancellationToken);
            return existing.Id;
        }

        var config = new AgencyConfiguration(jurisdictionId, agencyId, request.Key, value);
        _dbContext.AgencyConfigurations.Add(config);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return config.Id;
    }

    /// <summary>
    /// Settings whose lowest legal value depends on the agency's state, which the (synchronous)
    /// validator can't read: refused here with a validation error, like the validator's.
    /// </summary>
    private async Task EnsureNotBelowStateFloorAsync(string key, string value, Guid agencyId, CancellationToken cancellationToken)
    {
        if (key != ConfigurationKeys.CitationMinimumDaysToAppearance || !int.TryParse(value.Trim(), out var days))
            return;

        var state = (await AgencyStateSettings.GetAsync(_dbContext, agencyId, cancellationToken)).State;
        var floor = state.MinimumCitationDaysToAppearance;
        if (days < floor)
            throw new ValidationException([new ValidationFailure(nameof(SetAgencyConfigurationCommand.Value),
                $"CitationMinimumDaysToAppearance must be at least {floor} days for an agency in {state.Name}. " +
                (state.IsTexas
                    ? $"Texas sets {floor} days as the minimum for a traffic notice to appear (Transportation Code sec. 543.006(a))."
                    : $"{state.Name} law sets that minimum."))]);
    }

    /// <summary>
    /// Stores coded values in their canonical form, so " tx " is saved and shown as "TX", and a Windows time
    /// zone id ("Central Standard Time") is saved as its IANA id ("America/Chicago"). The validator measures
    /// this form against the column's length.
    /// </summary>
    internal static string Canonical(string key, string value) => key switch
    {
        ConfigurationKeys.AgencyState => UsStates.Normalize(value) ?? value,
        ConfigurationKeys.TimeZoneId => AgencyTimeZone.TryGetIanaId(value, out var ianaId) ? ianaId : value,
        ConfigurationKeys.AdultCriminalAge or ConfigurationKeys.CaseFilingDisclosureLaw or ConfigurationKeys.CitationFineAlternativesNotice
            or ConfigurationKeys.AmbiguousLocalTime or ConfigurationKeys.NonexistentLocalTime
            or ConfigurationKeys.TimeDisplayFormat => value.Trim(),
        _ => value,
    };
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Citations;

/// <summary>
/// Loads what <see cref="CitationIssueRequirements"/> checks for one citation: the rows stored beside
/// the aggregate and the agency's settings. Shared by the issue command and the readiness query, so
/// the checklist the officer sees is the rule that blocks issuing.
/// </summary>
internal static class CitationIssueReadiness
{
    public static async Task<CitationIssueFacts> LoadFactsAsync(IApplicationDbContext db, Citation citation, CancellationToken cancellationToken)
    {
        var snapshot = await db.CitationNameSnapshots.AsNoTracking()
            .Where(s => s.CitationId == citation.Id)
            .Select(s => new { s.NameType, s.LastOrBusinessName, s.PrimaryLocationAddress, s.DateOfBirth, s.DriversLicenseNumber, s.DriversLicenseStateId })
            .FirstOrDefaultAsync(cancellationToken);

        var offense = await db.CitationOffenseDetails.AsNoTracking()
            .Where(o => o.CitationId == citation.Id)
            .Select(o => new
            {
                o.ViolationSourceTypeId, o.ViolationSection, o.PrimaryViolationDescription, o.NarrativeOtherViolations,
                o.SpeedMph, o.OccurredAtText, o.CourtAppearanceDateTime, o.CourtAppearanceLocationId, o.DefendantSignatureText,
            })
            .FirstOrDefaultAsync(cancellationToken);

        var officer = await db.CitationOfficerProfiles.AsNoTracking()
            .Where(o => o.CitationId == citation.Id)
            .Select(o => new { o.OfficerName, o.BadgeOrIdentifier, o.UnitNumber })
            .FirstOrDefaultAsync(cancellationToken);

        var plate = await db.CitationVehicles.AsNoTracking()
            .Where(v => v.CitationId == citation.Id)
            .Select(v => v.PlateNumber)
            .FirstOrDefaultAsync(cancellationToken);

        var hasFlags = await db.CitationViolationFlags.AsNoTracking()
            .AnyAsync(f => f.CitationId == citation.Id, cancellationToken);

        return new CitationIssueFacts(
            HasDefendantName: Has(snapshot?.LastOrBusinessName),
            HasDefendantAddress: Has(snapshot?.PrimaryLocationAddress),
            HasOffense: hasFlags
                        || offense?.SpeedMph is not null
                        || Has(offense?.PrimaryViolationDescription)
                        || Has(offense?.NarrativeOtherViolations)
                        || Has(citation.Description),
            HasOffenseLocation: citation.LocationId is not null || Has(offense?.OccurredAtText),
            HasOfficerName: Has(officer?.OfficerName),
            HasCourtAddress: offense?.CourtAppearanceLocationId is not null,
            CourtAppearanceDateTime: offense?.CourtAppearanceDateTime,
            HasViolationStatute: offense?.ViolationSourceTypeId is not null && Has(offense.ViolationSection),
            HasOfficerIdentifier: Has(officer?.BadgeOrIdentifier),
            HasOfficerUnit: Has(officer?.UnitNumber),
            HasDefendantDateOfBirth: snapshot?.DateOfBirth is not null,
            HasDriversLicense: Has(snapshot?.DriversLicenseNumber) && snapshot?.DriversLicenseStateId is not null,
            HasVehiclePlate: Has(plate),
            HasDefendantSignature: Has(offense?.DefendantSignatureText),
            DefendantIsBusiness: snapshot?.NameType == NameTypes.Business);
    }

    /// <summary>The agency's citation-issue settings, falling back to the recommended defaults.</summary>
    public static async Task<CitationIssuePolicy> LoadPolicyAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        string[] keys = [ConfigurationKeys.CitationIssueRequiredFields, ConfigurationKeys.CitationMinimumDaysToAppearance, ConfigurationKeys.AgencyState];
        var values = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .Select(c => new { c.Key, c.Value })
            .ToListAsync(cancellationToken);
        string? Value(string key) => values.FirstOrDefault(v => v.Key == key)?.Value?.Trim();

        // An unparsable value (which the settings validator refuses) falls back to the recommended set.
        CitationIssueRequirements.TryParseOptional(Value(ConfigurationKeys.CitationIssueRequiredFields), out var required, out _);

        // Never below the state's legal floor, even for a value stored before the floor was enforced.
        var floor = StateProfile.FromConfigValue(Value(ConfigurationKeys.AgencyState)).MinimumCitationDaysToAppearance;
        var days = int.TryParse(Value(ConfigurationKeys.CitationMinimumDaysToAppearance), out var d) && d is >= 0 and <= 60
            ? Math.Max(d, floor)
            : Math.Max(ConfigurationKeys.DefaultCitationMinimumDaysToAppearance, floor);

        return new CitationIssuePolicy(required, days);
    }

    private static bool Has(string? value) => !string.IsNullOrWhiteSpace(value);
}

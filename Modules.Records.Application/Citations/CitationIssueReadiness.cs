using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Citations;

/// <summary>
/// Loads what <see cref="CitationIssueRequirements"/> checks for one citation: the rows stored beside
/// the aggregate and the agency's settings. Shared by the issue command and the readiness query, so
/// the checklist the officer sees is the rule that blocks issuing.
/// </summary>
/// <remarks>
/// The facts are read through one projection, <see cref="FactsRows"/>, that the database evaluates. The
/// issue command and the readiness query read one citation's row from it; the Citations list's "needs
/// correction" filter applies <see cref="FailsLegalMinimum"/> to every issued citation's row in the same
/// query, so the list is paged in the database. The rule itself is <see cref="CitationIssueRequirements.Evaluate"/>;
/// <see cref="FailsLegalMinimum"/> restates its <see cref="CitationIssuePolicy.LegalMinimum"/> part as an
/// expression the database can run, and the integration tests hold the two to the same answer for every
/// legal element.
/// </remarks>
internal static class CitationIssueReadiness
{
    /// <summary>
    /// One row per citation in scope (tenant and soft-delete filters apply) with what the rule checks.
    /// The statute element is met by the citation's own source and section or, when its own section is
    /// blank, by a linked charge's statute (<see cref="CitationChargeStatutes"/>), which is what the Texas
    /// citation then prints: it counts when the charge marks the State Statute box, or when the officer
    /// ticked a box on the citation.
    /// </summary>
    public static IQueryable<CitationIssueFactsRow> FactsRows(IApplicationDbContext db)
    {
        var withOwnSection = db.CitationOffenseDetails.Where(o => !string.IsNullOrWhiteSpace(o.ViolationSection)).Select(o => o.CitationId);
        var withOwnSource = db.CitationOffenseDetails.Where(o => o.ViolationSourceTypeId != null).Select(o => o.CitationId);
        var withChargeStatute = CitationChargeStatutes.CitationsWithChargeStatute(db);
        var withChargeStateStatute = CitationChargeStatutes.CitationsWithChargeStateStatute(db);

        return
        from c in db.Citations
        select new CitationIssueFactsRow
        {
            CitationId = c.Id,
            IsIssued = c.IsIssued,
            CourtId = c.CourtId,
            IssueDate = c.IssueDate,
            IssuedAtTimeUnknown = c.IssuedAtTimeUnknown,
            HasDefendantName = db.CitationNameSnapshots.Any(s => s.CitationId == c.Id && !string.IsNullOrWhiteSpace(s.LastOrBusinessName)),
            HasDefendantAddress = db.CitationNameSnapshots.Any(s => s.CitationId == c.Id && !string.IsNullOrWhiteSpace(s.PrimaryLocationAddress)),
            HasOffense = db.CitationViolationFlags.Any(f => f.CitationId == c.Id)
                         || db.CitationOffenseDetails.Any(o => o.CitationId == c.Id &&
                                (o.SpeedMph != null
                                 || !string.IsNullOrWhiteSpace(o.PrimaryViolationDescription)
                                 || !string.IsNullOrWhiteSpace(o.NarrativeOtherViolations)))
                         || !string.IsNullOrWhiteSpace(c.Description),
            HasOffenseLocation = c.LocationId != null
                                 || db.CitationOffenseDetails.Any(o => o.CitationId == c.Id && !string.IsNullOrWhiteSpace(o.OccurredAtText)),
            HasOfficerName = db.CitationOfficerProfiles.Any(o => o.CitationId == c.Id && !string.IsNullOrWhiteSpace(o.OfficerName)),
            HasCourtAddress = db.CitationOffenseDetails.Any(o => o.CitationId == c.Id && o.CourtAppearanceLocationId != null),
            CourtAppearanceDateTime = db.CitationOffenseDetails.Where(o => o.CitationId == c.Id).Select(o => o.CourtAppearanceDateTime).FirstOrDefault(),
            HasViolationStatute = db.CitationOffenseDetails.Any(o => o.CitationId == c.Id && o.ViolationSourceTypeId != null && !string.IsNullOrWhiteSpace(o.ViolationSection))
                                  || (!withOwnSection.Contains(c.Id)
                                      && (withChargeStateStatute.Contains(c.Id)
                                          || (withOwnSource.Contains(c.Id) && withChargeStatute.Contains(c.Id)))),
            HasOfficerIdentifier = db.CitationOfficerProfiles.Any(o => o.CitationId == c.Id && !string.IsNullOrWhiteSpace(o.BadgeOrIdentifier)),
            HasOfficerUnit = db.CitationOfficerProfiles.Any(o => o.CitationId == c.Id && !string.IsNullOrWhiteSpace(o.UnitNumber)),
            HasDefendantDateOfBirth = db.CitationNameSnapshots.Any(s => s.CitationId == c.Id && s.DateOfBirth != null),
            HasDriversLicense = db.CitationNameSnapshots.Any(s => s.CitationId == c.Id && !string.IsNullOrWhiteSpace(s.DriversLicenseNumber) && s.DriversLicenseStateId != null),
            HasVehiclePlate = db.CitationVehicles.Any(v => v.CitationId == c.Id && !string.IsNullOrWhiteSpace(v.PlateNumber)),
            HasDefendantSignature = db.CitationOffenseDetails.Any(o => o.CitationId == c.Id && !string.IsNullOrWhiteSpace(o.DefendantSignatureText)),
            DefendantIsBusiness = db.CitationNameSnapshots.Any(s => s.CitationId == c.Id && s.NameType == NameTypes.Business),
            DefendantDemandedEarlierHearing = db.CitationOffenseDetails.Any(o => o.CitationId == c.Id && o.DefendantDemandedEarlierHearing),
            // CitationRaceOrEthnicity.GivesCategory, for the database: a race that gives a category, or Hispanic or Latino ethnicity.
            HasDefendantRaceOrEthnicity = db.CitationNameSnapshots.Any(s => s.CitationId == c.Id
                && (db.PicklistItems.Any(p => p.Id == s.RaceId && CitationRaceOrEthnicity.CategoryRaces.Contains(p.Value))
                    || db.PicklistItems.Any(p => p.Id == s.EthnicityId && p.Value == CitationRaceOrEthnicity.HispanicOrLatinoEthnicity))),
            // CitationRaceOrEthnicity.IsStated, for the database: a race other than unknown, or Hispanic or Latino or not.
            HasDefendantRaceOrEthnicityStated = db.CitationNameSnapshots.Any(s => s.CitationId == c.Id
                && (db.PicklistItems.Any(p => p.Id == s.RaceId && p.Value != CitationRaceOrEthnicity.UnknownRace)
                    || db.PicklistItems.Any(p => p.Id == s.EthnicityId
                        && (p.Value == CitationRaceOrEthnicity.HispanicOrLatinoEthnicity || p.Value == CitationRaceOrEthnicity.NotHispanicOrLatinoEthnicity)))),
        };
    }

    /// <summary>
    /// True when the row fails <see cref="CitationIssueRequirements.Evaluate"/> under
    /// <see cref="CitationIssuePolicy.LegalMinimum"/>: a legal element is missing, or the appearance is not
    /// after the issue time. That is what an issued citation is re-checked against, and what makes it print
    /// "DRAFT - NOT VALID". Keep it in step with <see cref="CitationIssueRequirements.Evaluate"/>.
    /// </summary>
    public static readonly Expression<Func<CitationIssueFactsRow, bool>> FailsLegalMinimum = r =>
        !r.HasDefendantName
        || !r.HasDefendantAddress
        || !r.HasOffense
        || r.IssueDate == DateTime.MinValue
        || r.IssuedAtTimeUnknown
        || !r.HasOffenseLocation
        || !r.HasOfficerName
        || r.CourtId == null
        || r.CourtId == Guid.Empty
        || !r.HasCourtAddress
        || r.CourtAppearanceDateTime == null
        || r.CourtAppearanceDateTime <= r.IssueDate;

    /// <summary>
    /// The ids of issued citations in scope that fail the legal minimum: the ones that print as drafts and
    /// belong in the "needs correction" queue. The owner chose (#196) that they stay Issued.
    /// </summary>
    public static IQueryable<Guid> IssuedNeedingCorrection(IApplicationDbContext db) =>
        FactsRows(db).Where(r => r.IsIssued).Where(FailsLegalMinimum).Select(r => r.CitationId);

    public static async Task<CitationIssueFacts> LoadFactsAsync(IApplicationDbContext db, Citation citation, CancellationToken cancellationToken)
    {
        var row = await FactsRows(db).AsNoTracking()
            .Where(r => r.CitationId == citation.Id)
            .FirstOrDefaultAsync(cancellationToken);

        // A citation outside the filters has nothing the rule can count.
        if (row is null)
            return new CitationIssueFacts(false, false, false, false, false, false, null);
        // Beside the projection: a stop counts whatever the reader may see of it, and that read switches a query's filters off.
        return row.ToFacts() with
        {
            HasStopData = citation.FromMotorVehicleStop is { } fromStop
                && (!fromStop || await StopRecords.IsRecordedAsync(db, InvolvementOwnerTypes.Citation, citation.Id, cancellationToken)),
        };
    }

    /// <summary>The agency's citation-issue settings, falling back to the recommended defaults.</summary>
    public static async Task<CitationIssuePolicy> LoadPolicyAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);

        // An unparsable value (which the settings validator refuses) falls back to the recommended set.
        CitationIssueRequirements.TryParseOptional(settings.Effective(ConfigurationKeys.CitationIssueRequiredFields), out var required, out _);

        // The catalog keeps the days at or above the state's legal floor, even for a value stored before the floor was enforced.
        return new CitationIssuePolicy(
            required, settings.EffectiveInt(ConfigurationKeys.CitationMinimumDaysToAppearance), settings.State.CitationMinimumWaivedOnEarlierHearingDemand,
            settings.State.HasCitationRaceOrEthnicityList,
            RecordsStopData: required.Contains(CitationIssueRequirements.StopData)
                && await StopRecords.AreKeptAsync(db, agencyId, settings, cancellationToken));
    }
}

/// <summary>What <see cref="CitationIssueReadiness.FactsRows"/> projects for one citation.</summary>
internal sealed class CitationIssueFactsRow
{
    public Guid CitationId { get; init; }
    public bool IsIssued { get; init; }
    public Guid? CourtId { get; init; }
    public DateTime IssueDate { get; init; }
    public bool IssuedAtTimeUnknown { get; init; }
    public bool HasDefendantName { get; init; }
    public bool HasDefendantAddress { get; init; }
    public bool HasOffense { get; init; }
    public bool HasOffenseLocation { get; init; }
    public bool HasOfficerName { get; init; }
    public bool HasCourtAddress { get; init; }
    public DateTime? CourtAppearanceDateTime { get; init; }
    public bool HasViolationStatute { get; init; }
    public bool HasOfficerIdentifier { get; init; }
    public bool HasOfficerUnit { get; init; }
    public bool HasDefendantDateOfBirth { get; init; }
    public bool HasDriversLicense { get; init; }
    public bool HasVehiclePlate { get; init; }
    public bool HasDefendantSignature { get; init; }
    public bool DefendantIsBusiness { get; init; }
    public bool DefendantDemandedEarlierHearing { get; init; }
    public bool HasDefendantRaceOrEthnicity { get; init; }
    public bool HasDefendantRaceOrEthnicityStated { get; init; }

    public CitationIssueFacts ToFacts() => new(
        HasDefendantName, HasDefendantAddress, HasOffense, HasOffenseLocation, HasOfficerName, HasCourtAddress,
        CourtAppearanceDateTime, HasViolationStatute, HasOfficerIdentifier, HasOfficerUnit, HasDefendantDateOfBirth,
        HasDriversLicense, HasVehiclePlate, HasDefendantSignature, DefendantIsBusiness, DefendantDemandedEarlierHearing,
        HasDefendantRaceOrEthnicity, HasDefendantRaceOrEthnicityStated);
}

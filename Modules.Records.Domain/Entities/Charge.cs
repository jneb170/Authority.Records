using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A row of the charge catalog. Two kinds exist:
/// <list type="bullet">
/// <item><b>Agency-defined</b> rows (<see cref="DpsListVersion"/> is null): typed by an administrator or
/// seeded from <c>Documents/charges.json</c>; editable.</item>
/// <item><b>DPS list</b> rows: imported from the Texas DPS offense code list (Appendix K). They carry the
/// DPS literal, statute and level exactly as published and are never edited. A later list that changes or
/// drops a code closes the row (<see cref="EffectiveTo"/>) and adds a new one, so records linked to the old
/// row keep the code and literal that were valid on their offense date.</item>
/// </list>
/// </summary>
public sealed class Charge : AggregateRoot, IMultiTenant
{
    public const int DpsOffenseCodeLength = 8;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string OffenseName { get; private set; } = string.Empty;
    public string UcrCategory { get; private set; } = string.Empty;
    public string NibrsGroup { get; private set; } = string.Empty;
    public string CrimeAgainst { get; private set; } = string.Empty;

    /// <summary>The NIBRS offense code ("UCR code" in the UI). Empty for DPS rows until mapped.</summary>
    public string UcrCode { get; private set; } = string.Empty;

    /// <summary>"Felony" or "Misdemeanor". Derived from <see cref="OffenseLevel"/> when that is set.</summary>
    public string ChargeLevel { get; private set; } = string.Empty;

    /// <summary>"Class A", "Class B", "Class C" or null. Derived from <see cref="OffenseLevel"/> when that is set.</summary>
    public string? StateClass { get; private set; }

    /// <summary>Level and degree. Null only on legacy rows whose free-text level could not be read.</summary>
    public OffenseLevel? OffenseLevel { get; private set; }

    /// <summary>DPS statute abbreviation: PC (Penal Code), HSC, TRC, ABC and so on.</summary>
    public string? StatuteCode { get; private set; }

    /// <summary>Section and subsection, such as 30.02(c)(2).</summary>
    public string? StatuteCitation { get; private set; }

    /// <summary>Eight-digit DPS offense code: four digits of NCIC category and four Texas digits.</summary>
    public string? DpsOffenseCode { get; private set; }

    /// <summary>First offense date the row applies to. Null on agency-defined rows means "always".</summary>
    public DateOnly? EffectiveFrom { get; private set; }

    /// <summary>Last offense date the row applies to. Null while the row is current.</summary>
    public DateOnly? EffectiveTo { get; private set; }

    /// <summary>The DPS offense code list version the row was imported from; null on agency-defined rows.</summary>
    public int? DpsListVersion { get; private set; }

    public bool IsCitationEligible { get; private set; }
    public bool IsActive { get; private set; }

    public bool IsAgencyDefined => DpsListVersion is null;

    private Charge() { } // EF

    /// <summary>Creates an agency-defined catalog row.</summary>
    public Charge(
        Guid jurisdictionId,
        Guid agencyId,
        string offenseName,
        string ucrCategory,
        string nibrsGroup,
        string crimeAgainst,
        string ucrCode,
        OffenseLevel offenseLevel,
        bool isCitationEligible,
        string? statuteCode = null,
        string? statuteCitation = null,
        string? dpsOffenseCode = null)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        OffenseName = offenseName;
        UcrCategory = ucrCategory;
        NibrsGroup = nibrsGroup;
        CrimeAgainst = crimeAgainst;
        UcrCode = ucrCode;
        SetLevel(offenseLevel);
        SetStatute(statuteCode, statuteCitation, dpsOffenseCode);
        IsCitationEligible = isCitationEligible;
        IsActive = true;

        RaiseCreated();
    }

    /// <summary>Creates a read-only row from the Texas DPS offense code list.</summary>
    public static Charge FromDpsList(
        Guid jurisdictionId,
        Guid agencyId,
        string dpsOffenseCode,
        string literal,
        string statuteCode,
        string statuteCitation,
        OffenseLevel offenseLevel,
        int listVersion,
        DateOnly effectiveFrom)
    {
        if (string.IsNullOrWhiteSpace(literal))
            throw new DomainException("charge.dps.literal_required", "A DPS offense code row needs its literal.");
        if (listVersion <= 0)
            throw new DomainException("charge.dps.version_invalid", "The DPS list version must be a positive number.");

        var charge = new Charge
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            OffenseName = literal.Trim(),
            UcrCategory = string.Empty,
            NibrsGroup = string.Empty,
            CrimeAgainst = string.Empty,
            UcrCode = string.Empty,
            // Class C offenses are fine-only and normally cited; everything else defaults to arrest/incident
            // use until the agency sets a cite-and-release policy.
            IsCitationEligible = offenseLevel.IsFineOnly(),
            IsActive = true,
            DpsListVersion = listVersion,
            EffectiveFrom = effectiveFrom,
        };
        charge.SetLevel(offenseLevel);
        charge.SetStatute(statuteCode, statuteCitation, dpsOffenseCode);
        if (charge.DpsOffenseCode is null)
            throw new DomainException("charge.dps.code_required", "A DPS offense code row needs its offense code.");

        charge.RaiseCreated();
        return charge;
    }

    /// <summary>True when the DPS literal, statute and level match this row exactly.</summary>
    public bool HasSameDpsContent(string literal, string statuteCode, string statuteCitation, OffenseLevel offenseLevel) =>
        OffenseName == literal.Trim() &&
        StatuteCode == NullIfBlank(statuteCode)?.ToUpperInvariant() &&
        StatuteCitation == NullIfBlank(statuteCitation) &&
        OffenseLevel == offenseLevel;

    /// <summary>True when the row applies to an offense committed on <paramref name="offenseDate"/>.</summary>
    public bool IsEffectiveOn(DateOnly offenseDate) =>
        (EffectiveFrom is null || EffectiveFrom <= offenseDate) &&
        (EffectiveTo is null || EffectiveTo >= offenseDate);

    /// <summary>
    /// Closes a DPS row because a newer list, effective <paramref name="nextListEffectiveFrom"/>, changed or
    /// dropped the code. The row stays linked to existing records and stays searchable by offense date.
    /// </summary>
    public void EndEffectivePeriod(DateOnly nextListEffectiveFrom)
    {
        if (IsAgencyDefined)
            throw new DomainException("charge.agency_defined", "Only rows imported from the DPS offense code list are closed by a new list.");
        if (EffectiveTo is not null)
            throw new DomainException("charge.closed", $"DPS offense code {DpsOffenseCode} was already closed on {EffectiveTo:yyyy-MM-dd}.");
        if (EffectiveFrom is { } from && nextListEffectiveFrom <= from)
            throw new DomainException("charge.dps.effective_order",
                $"DPS offense code {DpsOffenseCode} took effect {from:yyyy-MM-dd}; a list effective {nextListEffectiveFrom:yyyy-MM-dd} cannot close it.");

        EffectiveTo = nextListEffectiveFrom.AddDays(-1);
        AddDomainEvent(new ChargeEffectivePeriodEndedDomainEvent(Id, DpsOffenseCode!, EffectiveTo.Value));
    }

    /// <summary>Edits an agency-defined row.</summary>
    public void Update(
        string offenseName,
        string ucrCategory,
        string nibrsGroup,
        string crimeAgainst,
        string ucrCode,
        OffenseLevel offenseLevel,
        bool isCitationEligible,
        string? statuteCode = null,
        string? statuteCitation = null,
        string? dpsOffenseCode = null)
    {
        EnsureAgencyDefined();

        OffenseName = offenseName;
        UcrCategory = ucrCategory;
        NibrsGroup = nibrsGroup;
        CrimeAgainst = crimeAgainst;
        UcrCode = ucrCode;
        SetLevel(offenseLevel);
        SetStatute(statuteCode, statuteCitation, dpsOffenseCode);
        IsCitationEligible = isCitationEligible;

        RaiseUpdated();
    }

    /// <summary>
    /// Fixes the NIBRS classification of a seeded agency-defined row without touching its level
    /// (see <c>ChargeCodeCorrections</c>). Legacy rows may have no <see cref="OffenseLevel"/>.
    /// </summary>
    public void CorrectUcrClassification(
        string offenseName,
        string ucrCategory,
        string nibrsGroup,
        string crimeAgainst,
        string ucrCode)
    {
        EnsureAgencyDefined();

        OffenseName = offenseName;
        UcrCategory = ucrCategory;
        NibrsGroup = nibrsGroup;
        CrimeAgainst = crimeAgainst;
        UcrCode = ucrCode;

        RaiseUpdated();
    }

    public void Activate()
    {
        IsActive = true;
        AddDomainEvent(new ChargeActivatedDomainEvent(Id));
    }

    public void Deactivate()
    {
        IsActive = false;
        AddDomainEvent(new ChargeDeactivatedDomainEvent(Id));
    }

    public void Delete(Guid deletedByUserId)
    {
        if (!IsAgencyDefined)
            throw new DomainException("charge.dps.read_only",
                "Charges imported from the DPS offense code list cannot be deleted. Deactivate the charge instead.");

        AddDomainEvent(new ChargeDeletedDomainEvent(Id, deletedByUserId));
    }

    private void EnsureAgencyDefined()
    {
        if (!IsAgencyDefined)
            throw new DomainException("charge.dps.read_only",
                $"Charge {DpsOffenseCode} comes from the DPS offense code list (version {DpsListVersion}) and cannot be edited. Import a newer list to change it.");
    }

    private void SetLevel(OffenseLevel offenseLevel)
    {
        OffenseLevel = offenseLevel;
        ChargeLevel = offenseLevel.ChargeLevelName();
        StateClass = offenseLevel.StateClassName();
    }

    private void SetStatute(string? statuteCode, string? statuteCitation, string? dpsOffenseCode)
    {
        var code = NullIfBlank(dpsOffenseCode);
        if (code is not null && (code.Length != DpsOffenseCodeLength || !code.All(char.IsAsciiDigit)))
            throw new DomainException("charge.dps.code_format", $"A DPS offense code is {DpsOffenseCodeLength} digits; '{code}' is not.");

        StatuteCode = NullIfBlank(statuteCode)?.ToUpperInvariant();
        StatuteCitation = NullIfBlank(statuteCitation);
        DpsOffenseCode = code;
    }

    private void RaiseCreated() =>
        AddDomainEvent(new ChargeCreatedDomainEvent(
            Id, JurisdictionId, AgencyId, OffenseName, UcrCode, ChargeLevel, IsCitationEligible,
            OffenseLevel?.ToString(), StatuteCode, StatuteCitation, DpsOffenseCode, EffectiveFrom, DpsListVersion));

    private void RaiseUpdated() =>
        AddDomainEvent(new ChargeUpdatedDomainEvent(
            Id, OffenseName, UcrCategory, NibrsGroup, CrimeAgainst, UcrCode, ChargeLevel, StateClass, IsCitationEligible,
            OffenseLevel?.ToString(), StatuteCode, StatuteCitation, DpsOffenseCode));

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

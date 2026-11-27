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
/// seeded from <c>Documents/charges.tx.json</c>; editable.</item>
/// <item><b>DPS list</b> rows: imported from the Texas DPS offense code list (Appendix K). They carry the
/// DPS literal, statute and level exactly as published and are never edited. A later list that changes or
/// drops a code closes the row (<see cref="EffectiveTo"/>) and adds a new one, so records linked to the old
/// row keep the code and literal that were valid on their offense date.</item>
/// </list>
/// Every row records the state whose law it follows (<see cref="State"/>). An agency is offered only the rows of
/// its own state (<see cref="IsOfferedIn"/>), so an agency that changes <c>AgencyState</c> keeps the old state's
/// rows for the records already linked to them without being offered them for new records.
/// </summary>
public sealed class Charge : AggregateRoot, IMultiTenant
{
    public const int DpsOffenseCodeLength = 8;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>
    /// USPS code of the state whose law the row follows: the agency's state when an administrator added the row,
    /// the seed file's state for a seeded row, and Texas for a DPS list row. It decides which offense levels the
    /// row may carry (<see cref="StateProfile.AllowsOffenseLevel"/>) and whether the agency is offered the row.
    /// </summary>
    public string State { get; private set; } = string.Empty;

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

    /// <summary>Statute abbreviation, letters only. Texas DPS rows use the DPS abbreviations: PC (Penal Code), HSC, TRC, ABC and so on.</summary>
    public string? StatuteCode { get; private set; }

    /// <summary>Section and subsection, such as 30.02(c)(2).</summary>
    public string? StatuteCitation { get; private set; }

    /// <summary>Eight-digit DPS offense code: four digits of NCIC category and four Texas digits.</summary>
    public string? DpsOffenseCode { get; private set; }

    /// <summary>
    /// First offense date the row applies to: the DPS list's effective date on an imported row, or the date the
    /// statute took effect on an agency-defined or seed row (<see cref="SetEffectivePeriod"/>). Null means always.
    /// </summary>
    public DateOnly? EffectiveFrom { get; private set; }

    /// <summary>Last offense date the row applies to. Null while the row is current.</summary>
    public DateOnly? EffectiveTo { get; private set; }

    /// <summary>The DPS offense code list version the row was imported from; null on agency-defined rows.</summary>
    public int? DpsListVersion { get; private set; }

    /// <summary>
    /// How the Texas UCR Offense Code Table maps this DPS code to NIBRS. Null on agency-defined rows and on DPS
    /// rows the table has not been applied to.
    /// </summary>
    public NibrsMappingKind? NibrsMappingKind { get; private set; }

    /// <summary>
    /// The NIBRS codes the table allows for this DPS code, comma-separated ("13A,13B"). With one code it is also
    /// <see cref="UcrCode"/>; with several, the incident facts decide.
    /// </summary>
    public string? NibrsCandidateCodes { get; private set; }

    /// <summary>The table's NIBRS cell exactly as DPS printed it, for rows whose mapping needs a note.</summary>
    public string? NibrsMappingText { get; private set; }

    public bool IsCitationEligible { get; private set; }
    public bool IsActive { get; private set; }

    public bool IsAgencyDefined => DpsListVersion is null;

    public IReadOnlyList<string> NibrsCandidates =>
        string.IsNullOrEmpty(NibrsCandidateCodes) ? [] : NibrsCandidateCodes.Split(',');

    private Charge() { } // EF

    /// <summary>Creates an agency-defined catalog row that follows the law of <paramref name="state"/> (a USPS code).</summary>
    public Charge(
        Guid jurisdictionId,
        Guid agencyId,
        string state,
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
        State = UsStates.Normalize(state)
            ?? throw new DomainException("charge.state_unknown", $"'{state}' is not a US state, district or territory code.");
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
            // The DPS offense code list describes Texas statutes.
            State = UsStates.Texas,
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

    /// <summary>
    /// True when an agency working under <paramref name="agencyState"/> is offered the row for new records: the row
    /// follows that state's law. An agency whose state could not be read (<see cref="StateProfile.Unknown"/>) is
    /// offered none.
    /// </summary>
    public bool IsOfferedIn(StateProfile agencyState) => State == agencyState.Code;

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

    /// <summary>
    /// Applies the Texas UCR Offense Code Table's NIBRS mapping to a DPS row. This classifies the row for crime
    /// reporting and does not touch the DPS literal, statute or level, so it is allowed on read-only rows.
    /// Returns false when the row already carries the same mapping.
    /// </summary>
    public bool ApplyNibrsMapping(NibrsMappingKind kind, IEnumerable<string> candidateCodes, string mappingText)
    {
        if (IsAgencyDefined)
            throw new DomainException("charge.agency_defined",
                "The Texas UCR Offense Code Table maps DPS offense codes. Set the NIBRS code of an agency-defined charge in the editor.");

        var codes = new List<string>();
        foreach (var raw in candidateCodes)
        {
            var offense = NibrsOffenses.Find(raw)
                ?? throw new DomainException("charge.nibrs.unknown_code", $"'{raw}' is not a current NIBRS offense code.");
            if (!codes.Contains(offense.Code))
                codes.Add(offense.Code);
        }

        if (kind == Common.NibrsMappingKind.Reportable && codes.Count == 0)
            throw new DomainException("charge.nibrs.codes_required", $"DPS offense code {DpsOffenseCode} is mapped as reportable but has no NIBRS code.");
        if (kind is Common.NibrsMappingKind.NotReportable or Common.NibrsMappingKind.LocalAgencyDecision && codes.Count > 0)
            throw new DomainException("charge.nibrs.codes_not_allowed", $"DPS offense code {DpsOffenseCode} is mapped as {kind} and cannot carry NIBRS codes.");

        var candidates = codes.Count == 0 ? null : string.Join(',', codes);
        var text = NullIfBlank(mappingText);
        if (NibrsMappingKind == kind && NibrsCandidateCodes == candidates && NibrsMappingText == text)
            return false;

        var offenses = codes.Select(c => NibrsOffenses.Find(c)!).ToList();
        NibrsMappingKind = kind;
        NibrsCandidateCodes = candidates;
        NibrsMappingText = text;
        UcrCode = kind == Common.NibrsMappingKind.Reportable && codes.Count == 1 ? codes[0] : string.Empty;
        NibrsGroup = offenses.Select(o => o.GroupName).Distinct().Count() == 1 ? offenses[0].GroupName : string.Empty;
        CrimeAgainst = offenses.Select(o => o.CrimeAgainst).Distinct().Count() == 1 ? offenses[0].CrimeAgainst : string.Empty;

        AddDomainEvent(new ChargeNibrsMappingAppliedDomainEvent(Id, DpsOffenseCode!, kind.ToString(), candidates, UcrCode));
        return true;
    }

    /// <summary>
    /// Sets the offense dates an agency-defined or seed row applies to, such as the date the statute that created
    /// the offense took effect (roadmap 1.2, section 2A). A DPS row's period comes from the lists it was imported
    /// from (<see cref="EndEffectivePeriod"/>). Null leaves that end open.
    /// </summary>
    public void SetEffectivePeriod(DateOnly? effectiveFrom, DateOnly? effectiveTo)
    {
        EnsureAgencyDefined();
        if (effectiveFrom is { } from && effectiveTo is { } to && to < from)
            throw new DomainException("charge.effective_order",
                $"\"{OffenseName}\" can't stop applying ({to:yyyy-MM-dd}) before it starts ({from:yyyy-MM-dd}).");
        if (EffectiveFrom == effectiveFrom && EffectiveTo == effectiveTo)
            return;

        EffectiveFrom = effectiveFrom;
        EffectiveTo = effectiveTo;
        AddDomainEvent(new ChargeEffectivePeriodSetDomainEvent(Id, effectiveFrom, effectiveTo));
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
        var state = new StateProfile(State);
        if (!state.AllowsOffenseLevel(offenseLevel))
            throw new DomainException("charge.level.state",
                $"\"{offenseLevel.Label()}\" is a Texas offense level. A {state.Name} charge records only felony or misdemeanor.");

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
            OffenseLevel?.ToString(), StatuteCode, StatuteCitation, DpsOffenseCode, EffectiveFrom, DpsListVersion, State));

    private void RaiseUpdated() =>
        AddDomainEvent(new ChargeUpdatedDomainEvent(
            Id, OffenseName, UcrCategory, NibrsGroup, CrimeAgainst, UcrCode, ChargeLevel, StateClass, IsCitationEligible,
            OffenseLevel?.ToString(), StatuteCode, StatuteCitation, DpsOffenseCode));

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

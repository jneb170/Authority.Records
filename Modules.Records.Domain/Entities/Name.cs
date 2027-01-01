using System.Globalization;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// Master Name Index (MNI) record. Represents either an individual person or a business entity.
/// </summary>
public sealed class Name : LockableAggregateRoot<Name>, IMultiTenant, IHasIndexHistory
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>"Person" or "Business". See <see cref="NameTypes"/>.</summary>
    public string NameType { get; private set; } = string.Empty;

    /// <summary>Last name for persons; business name for businesses. Primary sort/search field.</summary>
    public string LastOrBusinessName { get; private set; } = string.Empty;

    // --- Person-only fields ---
    public string? FirstName { get; private set; }
    public string? MiddleName { get; private set; }

    /// <summary>Optional picklist FK (PicklistTypes.Sex) — Person only.</summary>
    public Guid? SexId { get; private set; }

    /// <summary>Optional picklist FK (PicklistTypes.Race) — Person only.</summary>
    public Guid? RaceId { get; private set; }

    public DateTime? DateOfBirth { get; private set; }
    public string? DriversLicenseNumber { get; private set; }

    /// <summary>Optional picklist FK (PicklistTypes.State) — Person only.</summary>
    public Guid? DriversLicenseStateId { get; private set; }

    /// <summary>Height in total inches — Person only. Display as ft/in in UI.</summary>
    public int? HeightInches { get; private set; }

    /// <summary>Weight in pounds — Person only.</summary>
    public int? WeightLbs { get; private set; }

    /// <summary>Optional picklist FK (PicklistTypes.HairColor) — Person only.</summary>
    public Guid? HairColorId { get; private set; }

    /// <summary>Optional picklist FK (PicklistTypes.EyeColor) — Person only.</summary>
    public Guid? EyeColorId { get; private set; }

    // --- Extended person-only fields ---
    /// <summary>Optional picklist FK (PicklistTypes.Suffix) — Person only. e.g. JR, SR, MD.</summary>
    public Guid? SuffixId { get; private set; }

    /// <summary>City/state/country of birth — Person only.</summary>
    public string? PlaceOfBirth { get; private set; }

    /// <summary>FBI identification number — Person only.</summary>
    public string? FbiNumber { get; private set; }

    /// <summary>Local agency-assigned identifier — Person only.</summary>
    public string? LocalNumber { get; private set; }

    public string? PrimaryPhone { get; private set; }
    public string? PrimaryPhoneExtension { get; private set; }
    public string? WorkPhone { get; private set; }
    public string? WorkPhoneExtension { get; private set; }
    public string? OtherPhone { get; private set; }
    public string? OtherPhoneExtension { get; private set; }

    /// <summary>Social Security Number stored as formatted string (XXX-XX-XXXX) — Person only.</summary>
    public string? SocialSecurityNumber { get; private set; }

    /// <summary>What a merge, or an edit that takes proposed details, says of the past values the save is about to keep (roadmap 1.29, D4). Not stored.</summary>
    public IndexFactOriginsSaid HistoryOrigins { get; } = new();

    /// <summary>US Citizen flag — Person only. Defaults to false.</summary>
    public bool IsCitizen { get; private set; }

    /// <summary>Date of death when known — Person only.</summary>
    public DateTime? DeceasedDate { get; private set; }

    /// <summary>DB-generated auto-increment. Use in URLs and display; the GUID is for internal identity.</summary>
    public long RecordNumber { get; private set; }

    /// <summary>User ID who soft-deleted this record, if applicable.</summary>
    public Guid? DeletedBy { get; private set; }
    
    /// <summary>UTC timestamp when this record was soft-deleted, if applicable.</summary>
    public DateTime? DeletedAtUtc { get; private set; }

    /// <summary>Optional reference to a Master Location Index record for the primary address.</summary>
    public Guid? PrimaryLocationId { get; private set; }

    /// <summary>Optional reference to a Master Location Index record for the secondary address.</summary>
    public Guid? SecondaryLocationId { get; private set; }

    // --- Master name index detail (LEITSC section 2) ---
    /// <summary>Optional picklist FK (PicklistTypes.Ethnicity, NCIC ETN) — Person only. Separate from race.</summary>
    public Guid? EthnicityId { get; private set; }

    /// <summary>Optional picklist FK (PicklistTypes.SkinTone, NCIC SKN) — Person only. A dated descriptor.</summary>
    public Guid? SkinToneId { get; private set; }

    /// <summary>
    /// An unidentified person entered deliberately ("John Doe"), so that such entries are not
    /// treated as the same person because they share a placeholder name — Person only.
    /// </summary>
    public bool IsUnidentified { get; private set; }

    /// <summary>NCIC fingerprint classification (FPC), upper case — Person only. Legacy; rarely populated.</summary>
    public string? FingerprintClassification { get; private set; }

    /// <summary>How the person is known to operate, written for investigators.</summary>
    public string? ModusOperandi { get; private set; }

    /// <summary>
    /// Set when this record was merged into another (LEITSC section 2). A retired name is kept,
    /// read only, so its record number still opens and leads to the survivor; it is left out of
    /// searches and matching.
    /// </summary>
    public Guid? MergedIntoNameId { get; private set; }
    public DateTime? MergedAtUtc { get; private set; }
    public bool IsRetired => MergedIntoNameId.HasValue;

    /// <summary>
    /// What kind of organization this is (roadmap 1.13, D2), one of <see cref="OrganizationTypes"/>; null is "type not
    /// recorded". An organization only. Set on create and by <see cref="SetOrganizationDetails"/>, never by
    /// <see cref="UpdateDetails"/>, so a caller that does not send it clears nothing.
    /// </summary>
    public string? OrganizationTypeCode { get; private set; }

    /// <summary>
    /// The date the organization closed or stopped operating (D5). An organization only. A closed organization stays
    /// searchable and linkable: a closed store is still the victim on last year's report.
    /// </summary>
    public DateOnly? ClosedOn { get; private set; }

    public const int FingerprintClassificationMaxLength = 20;
    public const int ModusOperandiMaxLength = 2000;

    private readonly List<NameAlias> _aliases = new();
    private readonly List<NameAdditionalDateOfBirth> _additionalDatesOfBirth = new();
    private readonly List<NameIdentifier> _identifiers = new();
    private readonly List<NameScarMarkTattoo> _scarsMarksTattoos = new();
    private readonly List<NameAddress> _addresses = new();
    private readonly List<NameEmail> _emails = new();
    private readonly List<NameEmployer> _employers = new();
    private readonly List<NameOrganizationContact> _organizationContacts = new();
    private readonly List<NameDescriptorEntry> _descriptorHistory = new();

    // Every row, removed ones included. Load them (Include) before calling a method that
    // changes them; the methods below only see what was loaded.
    public IReadOnlyList<NameAlias> Aliases => _aliases;
    public IReadOnlyList<NameAdditionalDateOfBirth> AdditionalDatesOfBirth => _additionalDatesOfBirth;
    public IReadOnlyList<NameIdentifier> Identifiers => _identifiers;
    public IReadOnlyList<NameScarMarkTattoo> ScarsMarksTattoos => _scarsMarksTattoos;
    public IReadOnlyList<NameAddress> Addresses => _addresses;
    public IReadOnlyList<NameEmail> Emails => _emails;
    public IReadOnlyList<NameEmployer> Employers => _employers;

    /// <summary>
    /// An organization's contacts (roadmap 1.13, D11), removed ones included. Read through the people view only (A3), which
    /// filters and audits each contact's name.
    /// </summary>
    public IReadOnlyList<NameOrganizationContact> OrganizationContacts => _organizationContacts;

    /// <summary>Dated descriptions, in the order recorded. Use <see cref="DescriptorTimeline"/> for date order.</summary>
    public IReadOnlyList<NameDescriptorEntry> DescriptorHistory => _descriptorHistory;

    public DatedHistory<NameDescriptorEntry> DescriptorTimeline => new(_descriptorHistory);

    // Not stored: whoever loads the descriptions to add to them says it (SetSealedSources).
    private IReadOnlySet<Guid> _sealedSources = new HashSet<Guid>();

    /// <summary>The descriptor fields as they stand on the record now.</summary>
    public NameDescriptors CurrentDescriptors => new(HeightInches, WeightLbs, HairColorId, EyeColorId, SkinToneId);

    // --- Policy wiring ---
    private static readonly NameAuthorizationPolicy _authorizationPolicy = new();
    protected override IAuthorizationPolicy<Name> AuthorizationPolicy => _authorizationPolicy;

    private static readonly TimeoutLockExpirationStrategy<Name> _lockExpirationStrategy = new();
    protected override ILockExpirationStrategy<Name> LockExpirationStrategy => _lockExpirationStrategy;

    private static readonly SystemClock _clock = new();
    protected override IClock Clock => _clock;

    private Name() { } // EF Core materialization

    public Name(
        Guid jurisdictionId,
        Guid agencyId,
        string nameType,
        string lastOrBusinessName,
        string? firstName,
        string? middleName,
        Guid? sexId,
        Guid? raceId,
        DateTime? dateOfBirth,
        string? driversLicenseNumber,
        Guid? driversLicenseStateId,
        int? heightInches,
        int? weightLbs,
        Guid? hairColorId,
        Guid? eyeColorId,
        Guid? suffixId,
        string? placeOfBirth,
        string? fbiNumber,
        string? localNumber,
        string? socialSecurityNumber,
        bool isCitizen,
        DateTime? deceasedDate,
        string? primaryPhone = null,
        string? primaryPhoneExtension = null,
        string? workPhone = null,
        string? workPhoneExtension = null,
        string? otherPhone = null,
        string? otherPhoneExtension = null,
        Guid? ethnicityId = null,
        Guid? skinToneId = null,
        bool isUnidentified = false,
        string? fingerprintClassification = null,
        string? modusOperandi = null,
        string? organizationTypeCode = null)
    {
        EnsureUnidentifiedIsPerson(nameType, isUnidentified);
        var organizationType = OrganizationTypeFor(nameType, organizationTypeCode);

        Id               = Guid.NewGuid();
        JurisdictionId   = jurisdictionId;
        AgencyId         = agencyId;
        NameType         = nameType;
        LastOrBusinessName      = lastOrBusinessName;
        FirstName        = firstName;
        MiddleName       = middleName;
        SexId            = sexId;
        RaceId           = raceId;
        DateOfBirth      = dateOfBirth;
        DriversLicenseNumber    = driversLicenseNumber;
        DriversLicenseStateId   = driversLicenseStateId;
        HeightInches     = heightInches;
        WeightLbs        = weightLbs;
        HairColorId      = hairColorId;
        EyeColorId       = eyeColorId;
        SuffixId         = suffixId;
        PlaceOfBirth     = placeOfBirth;
        FbiNumber        = fbiNumber;
        LocalNumber      = localNumber;
        PrimaryPhone     = primaryPhone;
        PrimaryPhoneExtension = primaryPhoneExtension;
        WorkPhone        = workPhone;
        WorkPhoneExtension = workPhoneExtension;
        OtherPhone       = otherPhone;
        OtherPhoneExtension = otherPhoneExtension;
        SocialSecurityNumber = socialSecurityNumber;
        IsCitizen        = isCitizen;
        DeceasedDate     = deceasedDate;
        EthnicityId      = ethnicityId;
        SkinToneId       = skinToneId;
        IsUnidentified   = isUnidentified;
        FingerprintClassification = NormalizeFingerprintClassification(fingerprintClassification);
        ModusOperandi    = NormalizeText(modusOperandi);
        OrganizationTypeCode = organizationType;

        AddDomainEvent(new NameCreatedDomainEvent(
            Id, JurisdictionId, NameType, LastOrBusinessName, FirstName, MiddleName));
    }

    public void UpdateDetails(
        string nameType,
        string lastOrBusinessName,
        string? firstName,
        string? middleName,
        Guid? sexId,
        Guid? raceId,
        DateTime? dateOfBirth,
        string? driversLicenseNumber,
        Guid? driversLicenseStateId,
        int? heightInches,
        int? weightLbs,
        Guid? hairColorId,
        Guid? eyeColorId,
        Guid? suffixId,
        string? placeOfBirth,
        string? fbiNumber,
        string? localNumber,
        string? socialSecurityNumber,
        bool isCitizen,
        DateTime? deceasedDate,
        AgencyCalendar calendar,
        IModificationContext context,
        string? primaryPhone = null,
        string? primaryPhoneExtension = null,
        string? workPhone = null,
        string? workPhoneExtension = null,
        string? otherPhone = null,
        string? otherPhoneExtension = null,
        Guid? ethnicityId = null,
        Guid? skinToneId = null,
        bool isUnidentified = false,
        string? fingerprintClassification = null,
        string? modusOperandi = null,
        DateTime? keepPriorNameUntil = null,
        Guid? priorNameTypeId = null,
        IReadOnlySet<Guid>? organizationIdentifierTypeIds = null)
    {
        EnsureCanModify(context);
        EnsureUnidentifiedIsPerson(nameType, isUnidentified);
        EnsureTypeChangeKeepsNoPersonDetail(nameType);
        EnsureTypeChangeKeepsNoOrganizationDetail(nameType, organizationIdentifierTypeIds);
        var priorName = PriorNameToKeep(nameType, lastOrBusinessName, keepPriorNameUntil, calendar);
        if (priorName is not null && priorNameTypeId is null)
            throw new DomainException("name.prior-name.type",
                "The earlier name cannot be kept: this agency has no \"Maiden or Prior Name\" alias type switched on.");
        if (dateOfBirth is { } dob && dob.Date != DateOfBirth?.Date &&
            _additionalDatesOfBirth.Any(d => !d.IsRemoved && d.DateOfBirth == dob.Date))
            throw new DomainException("name.dob.additional",
                "That date is already one of this person's other dates of birth. Remove it there first.");

        var ssnChanged = !string.Equals(SocialSecurityNumber, socialSecurityNumber, StringComparison.Ordinal);
        var newModusOperandi = NormalizeText(modusOperandi);
        var modusOperandiChanged = !string.Equals(ModusOperandi, newModusOperandi, StringComparison.Ordinal);

        // A changed description of a person is kept as dated history (the agency's today, no source report)
        // before the fields take the new values. A business has no description history.
        var descriptors = new NameDescriptors(heightInches, weightLbs, hairColorId, eyeColorId, skinToneId);
        NameDescriptorEntry? descriptorEntry = null;
        if (nameType == NameTypes.Person && descriptors != CurrentDescriptors)
            descriptorEntry = AppendDescriptorEntry(DayOfDescriptorChange(calendar), descriptors, source: null, calendar, context.UserId).Recorded;

        NameType              = nameType;
        LastOrBusinessName    = lastOrBusinessName;
        FirstName             = firstName;
        MiddleName            = middleName;
        SexId                 = sexId;
        RaceId                = raceId;
        DateOfBirth           = dateOfBirth;
        DriversLicenseNumber  = driversLicenseNumber;
        DriversLicenseStateId = driversLicenseStateId;
        HeightInches          = heightInches;
        WeightLbs             = weightLbs;
        HairColorId           = hairColorId;
        EyeColorId            = eyeColorId;
        SuffixId              = suffixId;
        PlaceOfBirth          = placeOfBirth;
        FbiNumber             = fbiNumber;
        LocalNumber           = localNumber;
        PrimaryPhone          = primaryPhone;
        PrimaryPhoneExtension = primaryPhoneExtension;
        WorkPhone             = workPhone;
        WorkPhoneExtension    = workPhoneExtension;
        OtherPhone            = otherPhone;
        OtherPhoneExtension   = otherPhoneExtension;
        SocialSecurityNumber  = socialSecurityNumber;
        IsCitizen             = isCitizen;
        DeceasedDate          = deceasedDate;
        EthnicityId           = ethnicityId;
        SkinToneId            = skinToneId;
        IsUnidentified        = isUnidentified;
        FingerprintClassification = NormalizeFingerprintClassification(fingerprintClassification);
        ModusOperandi         = newModusOperandi;

        // The organization's earlier name, kept in the same save as a prior name ending on the date given (roadmap 1.13, D6), so
        // the rename and its history cannot part. A current alias of that name already records it and is left as it is.
        if (priorName is { } prior && !_aliases.Any(a => !a.IsRemoved && a.IsSameAs(prior, null, null)))
            Added(_aliases, new NameAlias(Id, JurisdictionId, context.UserId, source: null, priorNameTypeId!.Value, prior, null, null,
                fromDate: null, toDate: keepPriorNameUntil), context);

        AddDomainEvent(new NameDetailsUpdatedDomainEvent(
            Id, NameType, LastOrBusinessName, FirstName, MiddleName,
            SexId, RaceId, DateOfBirth, DriversLicenseNumber, DriversLicenseStateId,
            HeightInches, WeightLbs, HairColorId, EyeColorId,
            SuffixId, PlaceOfBirth, FbiNumber, LocalNumber,
            PrimaryPhone, PrimaryPhoneExtension, WorkPhone, WorkPhoneExtension, OtherPhone, OtherPhoneExtension,
            ssnChanged, IsCitizen, DeceasedDate, PrimaryLocationId, SecondaryLocationId, context.UserId,
            EthnicityId, SkinToneId, IsUnidentified, FingerprintClassification, modusOperandiChanged));

        if (descriptorEntry is not null)
            AddDomainEvent(new NameDescriptorsRecordedDomainEvent(
                Id, descriptorEntry.Id, descriptorEntry.EffectiveDate, BecameCurrent: true,
                SourceOwnerType: null, SourceOwnerId: null, context.UserId));
    }

    /// <summary>Sets or clears the primary and/or secondary address from the Master Location Index.</summary>
    public void SetLocations(Guid? primaryLocationId, Guid? secondaryLocationId, IModificationContext context)
    {
        EnsureNotRetired();
        PrimaryLocationId   = primaryLocationId;
        SecondaryLocationId = secondaryLocationId;
    }

    /// <summary>
    /// Sets an organization's type and closed date (roadmap 1.13, D2, D5), both replaced: null clears. Refused on a person,
    /// for a code that is not one of <see cref="OrganizationTypes"/>, for a closed date after <paramref name="agencyToday"/>
    /// (today in the agency's time zone), and for a type that does not allow a contact role the organization holds (D12; load
    /// its contacts). Returns false, raising nothing, when neither changed.
    /// </summary>
    public bool SetOrganizationDetails(string? organizationTypeCode, DateOnly? closedOn, DateOnly agencyToday, IModificationContext context)
    {
        EnsureCanModify(context);
        if (NameType != NameTypes.Business)
            throw new DomainException("name.organization.person-only", "Only an organization has a type and a closed date.");
        var type = OrganizationTypeFor(NameType, organizationTypeCode);
        if (closedOn is { } closed && closed > agencyToday)
            throw new DomainException("name.organization.closed-future", "An organization cannot have closed on a date that has not come yet.");
        // D12: a type that holds building contacts only is refused while a contact in another role is held. The caller loads
        // the contacts.
        if (type != OrganizationTypeCode)
            EnsureContactRolesFit(type, _organizationContacts, ContactRoleNotAllowedCode);

        if (type == OrganizationTypeCode && closedOn == ClosedOn)
            return false;

        var previousType = OrganizationTypeCode;
        var previousClosedOn = ClosedOn;
        OrganizationTypeCode = type;
        ClosedOn = closedOn;
        AddDomainEvent(new NameOrganizationDetailsChangedDomainEvent(
            Id, OrganizationTypeCode, ClosedOn, previousType, previousClosedOn, context.UserId));
        return true;
    }

    // ── Dated descriptors ───────────────────────────────────────────────────

    /// <summary>
    /// Records a description of the person as of <paramref name="effectiveDate"/>, usually from
    /// a report. Values not given are taken from the description in effect on that date, so a
    /// report that only gives a weight does not clear the hair colour. A backdated description
    /// takes its place in the history without replacing a newer one; the name's descriptor
    /// fields change only when it becomes the newest. Returns null when nothing changed.
    /// </summary>
    public NameDescriptorEntry? RecordDescriptors(
        DateTime effectiveDate,
        NameDescriptors reported,
        SourceReport? source,
        AgencyCalendar calendar,
        IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(reported);
        EnsureCanModify(context);
        EnsurePerson("a physical description");

        if (reported.IsEmpty)
            throw new DomainException("name.descriptors.empty", "Enter at least one descriptor to record.");
        if (effectiveDate.Date > calendar.Today)
            throw new DomainException("name.descriptors.future", "A description cannot take effect in the future.");

        EnsureDescriptorBaseline(calendar);
        var inEffect = TimelineFor(source).AsOf(effectiveDate)?.Descriptors;
        var change = AppendDescriptorEntry(effectiveDate, reported.Over(inEffect), source, calendar, context.UserId);
        if (change.Recorded is not { } entry)
            return null;

        AddDomainEvent(new NameDescriptorsRecordedDomainEvent(
            Id, entry.Id, entry.EffectiveDate, change.BecameCurrent,
            source?.OwnerType, source?.OwnerId, context.UserId));
        return entry;
    }

    /// <summary>
    /// The day an edit or a merge changes the description: the agency's today, or the day of the newest description when that is later. Agencies in two
    /// zones share the name index, and a change dated before what it replaces would leave the history saying the old description is the current one.
    /// </summary>
    private DateTime DayOfDescriptorChange(AgencyCalendar calendar) =>
        TimelineFor(source: null).Current is { } newest && newest.EffectiveDate > calendar.Today ? newest.EffectiveDate : calendar.Today;

    private DatedHistoryChange<NameDescriptorEntry> AppendDescriptorEntry(
        DateTime effectiveDate, NameDescriptors descriptors, SourceReport? source, AgencyCalendar calendar, Guid userId)
    {
        EnsureDescriptorBaseline(calendar);

        var entry = new NameDescriptorEntry(JurisdictionId, Id, effectiveDate, userId, source, descriptors, calendar.UtcNow);
        var change = TimelineFor(source).Record(entry);
        if (!change.WasRecorded)
            return change;

        _descriptorHistory.Add(entry);
        if (IsSealed(source?.OwnerId))
            change = change with { BecameCurrent = false };
        if (change.BecameCurrent)
        {
            HeightInches = descriptors.HeightInches;
            WeightLbs    = descriptors.WeightLbs;
            HairColorId  = descriptors.HairColorId;
            EyeColorId   = descriptors.EyeColorId;
            SkinToneId   = descriptors.SkinToneId;
        }

        return change;
    }

    /// <summary>
    /// Says which records a court sealed, among those this name's descriptions came from, or come from now (roadmap 1.20; 3.3 D18). What such a record
    /// gave stays in the history, closed with it, and the name shows nothing of it: a new description takes no value from it and is not compared with it,
    /// and one that comes from such a record does not become what the name shows. One answer for everybody, a custodian of records too.
    /// </summary>
    public void SetSealedSources(IReadOnlySet<Guid> recordIds)
    {
        ArgumentNullException.ThrowIfNull(recordIds);
        _sealedSources = recordIds;
    }

    private bool IsSealed(Guid? recordId) => recordId is { } id && _sealedSources.Contains(id);

    /// <summary>What a description from <paramref name="source"/> takes its place in: without what sealed records gave, unless it comes from one itself.</summary>
    private DatedHistory<NameDescriptorEntry> TimelineFor(SourceReport? source) =>
        IsSealed(source?.OwnerId) ? DescriptorTimeline : new(_descriptorHistory.Where(e => !IsSealed(e.SourceOwnerId)));

    /// <summary>
    /// Names entered before descriptor history existed hold their description in the fields
    /// only. The first time it changes, that description is written into the history as of the
    /// day the record was created, attributed to its creator, so the history shows what it
    /// changed from.
    /// </summary>
    private void EnsureDescriptorBaseline(AgencyCalendar calendar)
    {
        if (_descriptorHistory.Count > 0 || CurrentDescriptors.IsEmpty)
            return;

        var recordedAt = CreatedAt == default ? calendar.UtcNow : CreatedAt;
        _descriptorHistory.Add(new NameDescriptorEntry(
            JurisdictionId, Id, calendar.DateOf(recordedAt), CreatedBy, source: null, CurrentDescriptors, recordedAt));
    }

    // ── Repeating detail: aliases, dates of birth, identifiers, SMT, addresses, emails, employers ──

    /// <summary>
    /// Adds an alias, with the dates it was used when known (roadmap 1.13, D6). The same name already on record (ignoring
    /// case) is returned instead when no dates are given or they are its own; given other dates (none, sent as such,
    /// included), it is refused as already on the name (a name has one row: <see cref="UpdateAlias"/> corrects its dates),
    /// never returned with the dates sent dropped.
    /// </summary>
    /// <param name="dates">The dates the name was used, when the caller sent them; null when it sent none.</param>
    public NameAlias AddAlias(
        Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName,
        SourceReport? source, AgencyCalendar calendar, IModificationContext context,
        (DateTime? FromDate, DateTime? ToDate)? dates = null)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Alias, context);
        var (fromDate, toDate) = dates ?? (null, null);
        var same = _aliases.FirstOrDefault(a => !a.IsRemoved && a.IsSameAs(lastOrBusinessName, firstName, middleName));
        NameProfileItem.EnsureNotFuture(calendar, fromDate, toDate, same?.FromDate, same?.ToDate);
        NameProfileItem.EnsureDateRange(fromDate, toDate);

        if (same is { } existing)
        {
            if (dates is not null && (existing.FromDate != fromDate?.Date || existing.ToDate != toDate?.Date))
                throw Duplicate(NameProfileItemKinds.Alias);
            return existing;
        }

        var alias = new NameAlias(Id, JurisdictionId, context.UserId, source, aliasTypeId, lastOrBusinessName, firstName, middleName,
            fromDate, toDate);
        return Added(_aliases, alias, context);
    }

    /// <param name="dates">The dates the name was used, both replaced; null keeps the stored ones (roadmap 1.13, D6), so a
    /// caller that never sends them clears nothing.</param>
    public void UpdateAlias(
        Guid aliasId, Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName,
        SourceReport? source, AgencyCalendar calendar, IModificationContext context,
        (DateTime? FromDate, DateTime? ToDate)? dates = null)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Alias, context);
        var alias = Current(_aliases, aliasId);
        if (dates is { } given)
            NameProfileItem.EnsureNotFuture(calendar, given.FromDate, given.ToDate, alias.FromDate, alias.ToDate);
        if (_aliases.Any(a => !a.IsRemoved && a.Id != aliasId && a.IsSameAs(lastOrBusinessName, firstName, middleName)))
            throw Duplicate(NameProfileItemKinds.Alias);
        alias.Update(aliasTypeId, lastOrBusinessName, firstName, middleName, source, dates);
        Changed(alias, context);
    }

    /// <summary>Adds a date of birth the person has given besides the primary one.</summary>
    public NameAdditionalDateOfBirth AddAdditionalDateOfBirth(
        DateTime dateOfBirth, SourceReport? source, AgencyCalendar calendar, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.AdditionalDateOfBirth, context);
        var existing = _additionalDatesOfBirth.FirstOrDefault(d => !d.IsRemoved && d.DateOfBirth == dateOfBirth.Date);
        EnsureAdditionalDateOfBirth(dateOfBirth, calendar, existing?.DateOfBirth);
        if (existing is not null)
            return existing;

        return Added(_additionalDatesOfBirth,
            new NameAdditionalDateOfBirth(Id, JurisdictionId, context.UserId, source, dateOfBirth), context);
    }

    public void UpdateAdditionalDateOfBirth(
        Guid itemId, DateTime dateOfBirth, SourceReport? source, AgencyCalendar calendar, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.AdditionalDateOfBirth, context);
        var item = Current(_additionalDatesOfBirth, itemId);
        EnsureAdditionalDateOfBirth(dateOfBirth, calendar, item.DateOfBirth);
        if (_additionalDatesOfBirth.Any(d => !d.IsRemoved && d.Id != itemId && d.DateOfBirth == dateOfBirth.Date))
            throw Duplicate(NameProfileItemKinds.AdditionalDateOfBirth);
        item.Update(dateOfBirth, source);
        Changed(item, context);
    }

    /// <summary>
    /// Adds an identifier. The same type and number (ignoring spaces, punctuation and case) from
    /// the same issuer is returned instead. The caller makes sure the type is not SSN.
    /// </summary>
    public NameIdentifier AddIdentifier(
        Guid identifierTypeId, string value, string? issuingAuthority, SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Identifier, context);

        var existing = _identifiers.FirstOrDefault(i => !i.IsRemoved && i.IsSameAs(identifierTypeId, value, issuingAuthority));
        if (existing is not null)
            return existing;

        return Added(_identifiers,
            new NameIdentifier(Id, JurisdictionId, context.UserId, source, identifierTypeId, value, issuingAuthority), context);
    }

    public void UpdateIdentifier(
        Guid itemId, Guid identifierTypeId, string value, string? issuingAuthority, SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Identifier, context);
        var item = Current(_identifiers, itemId);
        if (_identifiers.Any(i => !i.IsRemoved && i.Id != itemId && i.IsSameAs(identifierTypeId, value, issuingAuthority)))
            throw Duplicate(NameProfileItemKinds.Identifier);
        item.Update(identifierTypeId, value, issuingAuthority, source);
        Changed(item, context);
    }

    public NameScarMarkTattoo AddScarMarkTattoo(
        Guid? typeId, Guid? bodyLocationId, string description, SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.ScarMarkTattoo, context);
        return Added(_scarsMarksTattoos,
            new NameScarMarkTattoo(Id, JurisdictionId, context.UserId, source, typeId, bodyLocationId, description), context);
    }

    public void UpdateScarMarkTattoo(
        Guid itemId, Guid? typeId, Guid? bodyLocationId, string description, SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.ScarMarkTattoo, context);
        var item = Current(_scarsMarksTattoos, itemId);
        item.Update(typeId, bodyLocationId, description, source);
        Changed(item, context);
    }

    /// <summary>
    /// Adds an address from the Master Location Index. The same location with the same type
    /// that has not ended is returned instead.
    /// </summary>
    public NameAddress AddAddress(
        Guid locationId, Guid? addressTypeId, DateTime? fromDate, DateTime? toDate,
        SourceReport? source, AgencyCalendar calendar, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Address, context);
        var held = toDate is null
            ? _addresses.FirstOrDefault(a => !a.IsRemoved && a.IsSameAs(locationId, addressTypeId))
            : null;
        NameProfileItem.EnsureNotFuture(calendar, fromDate, toDate, held?.FromDate);
        NameProfileItem.EnsureDateRange(fromDate, toDate);

        if (toDate is null)
        {
            var existing = _addresses.FirstOrDefault(a => !a.IsRemoved && a.IsSameAs(locationId, addressTypeId));
            if (existing is not null)
                return existing;
        }

        return Added(_addresses,
            new NameAddress(Id, JurisdictionId, context.UserId, source, locationId, addressTypeId, fromDate, toDate), context);
    }

    public void UpdateAddress(
        Guid itemId, Guid locationId, Guid? addressTypeId, DateTime? fromDate, DateTime? toDate,
        SourceReport? source, AgencyCalendar calendar, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Address, context);
        var item = Current(_addresses, itemId);
        NameProfileItem.EnsureNotFuture(calendar, fromDate, toDate, item.FromDate, item.ToDate);
        NameProfileItem.EnsureDateRange(fromDate, toDate);
        if (toDate is null && _addresses.Any(a => !a.IsRemoved && a.Id != itemId && a.IsSameAs(locationId, addressTypeId)))
            throw Duplicate(NameProfileItemKinds.Address);
        item.Update(locationId, addressTypeId, fromDate, toDate, source);
        Changed(item, context);
    }

    /// <summary>Adds an email address. The same address (ignoring case) is returned instead.</summary>
    public NameEmail AddEmail(string address, SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Email, context);

        var existing = _emails.FirstOrDefault(e => !e.IsRemoved && e.IsSameAs(address));
        if (existing is not null)
            return existing;

        return Added(_emails, new NameEmail(Id, JurisdictionId, context.UserId, source, address), context);
    }

    public void UpdateEmail(Guid itemId, string address, SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Email, context);
        var item = Current(_emails, itemId);
        if (_emails.Any(e => !e.IsRemoved && e.Id != itemId && e.IsSameAs(address)))
            throw Duplicate(NameProfileItemKinds.Email);
        item.Update(address, source);
        Changed(item, context);
    }

    public NameEmployer AddEmployer(
        string employerName, Guid? employerNameId, string? occupation, DateTime? fromDate, DateTime? toDate,
        SourceReport? source, AgencyCalendar calendar, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Employer, context);
        NameProfileItem.EnsureNotFuture(calendar, fromDate, toDate);
        return Added(_employers,
            new NameEmployer(Id, JurisdictionId, context.UserId, source, employerName, employerNameId, occupation, fromDate, toDate),
            context);
    }

    public void UpdateEmployer(
        Guid itemId, string employerName, Guid? employerNameId, string? occupation, DateTime? fromDate, DateTime? toDate,
        SourceReport? source, AgencyCalendar calendar, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Employer, context);
        var item = Current(_employers, itemId);
        NameProfileItem.EnsureNotFuture(calendar, fromDate, toDate, item.FromDate, item.ToDate);
        item.Update(employerName, employerNameId, occupation, fromDate, toDate, source);
        Changed(item, context);
    }

    /// <summary>
    /// Adds a contact to an organization (roadmap 1.13, D11): a person or organization of the index, other than this one, in
    /// one of <see cref="OrganizationContactRoles"/> its type allows (D12). The same name in the same role is one row: sent
    /// again with the same dates and phone, that row is returned; with others, refused (correct that row instead).
    /// </summary>
    /// <param name="recordedByAgencyId">The recording user's agency, the only one shown who recorded the row (D15).</param>
    public NameOrganizationContact AddOrganizationContact(
        Guid contactNameId, string role, DateTime? fromDate, DateTime? toDate, string? phone, Guid recordedByAgencyId,
        SourceReport? source, AgencyCalendar calendar, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.OrganizationContact, context);
        var contact = new NameOrganizationContact(
            Id, JurisdictionId, context.UserId, recordedByAgencyId, source, contactNameId, role, fromDate, toDate, phone);
        EnsureContactRoleAllowed(OrganizationTypeCode, contact.RoleCode);
        var held = _organizationContacts.FirstOrDefault(c => !c.IsRemoved && c.IsSameAs(contact.ContactNameId, contact.RoleCode));
        NameProfileItem.EnsureNotFuture(calendar, fromDate, toDate, held?.FromDate, held?.ToDate);
        if (held is { } existing)
        {
            if (existing.FromDate == contact.FromDate && existing.ToDate == contact.ToDate
                && string.Equals(existing.Phone, contact.Phone, StringComparison.Ordinal))
                return existing;
            throw DuplicateContact(contact.RoleCode);
        }

        return Added(_organizationContacts, contact, context);
    }

    /// <summary>Corrects a contact (D11), under the same rules as <see cref="AddOrganizationContact"/>.</summary>
    public void UpdateOrganizationContact(
        Guid itemId, Guid contactNameId, string role, DateTime? fromDate, DateTime? toDate, string? phone,
        SourceReport? source, AgencyCalendar calendar, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.OrganizationContact, context);
        var item = Current(_organizationContacts, itemId);
        NameProfileItem.EnsureNotFuture(calendar, fromDate, toDate, item.FromDate, item.ToDate);
        var roleCode = OrganizationContactRoles.Find(role)
            ?? throw new DomainException(NameOrganizationContact.UnknownRoleCode, $"'{role}' is not a contact role.");
        EnsureContactRoleAllowed(OrganizationTypeCode, roleCode);
        if (_organizationContacts.Any(c => !c.IsRemoved && c.Id != itemId && c.IsSameAs(contactNameId, roleCode)))
            throw DuplicateContact(roleCode);
        item.Update(contactNameId, roleCode, fromDate, toDate, phone, source, DateOnly.FromDateTime(calendar.Today));
        Changed(item, context);
    }

    /// <summary>
    /// Records that someone confirmed a contact on <paramref name="today"/>, the agency's today (D13). False, raising
    /// nothing, when it was already reviewed that day.
    /// </summary>
    public bool ReviewOrganizationContact(Guid itemId, DateOnly today, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.OrganizationContact, context);
        var item = Current(_organizationContacts, itemId);
        if (!item.MarkReviewed(today))
            return false;
        Changed(item, context);
        return true;
    }

    /// <summary>
    /// True when this organization holds <paramref name="contactNameId"/> in <paramref name="roleCode"/> on a row other than
    /// <paramref name="exceptItemId"/>: a link move that would list them twice leaves its row where it is (D14).
    /// </summary>
    public bool HoldsContact(Guid contactNameId, string roleCode, Guid exceptItemId) =>
        _organizationContacts.Any(c => !c.IsRemoved && c.Id != exceptItemId && c.IsSameAs(contactNameId, roleCode));

    /// <summary>
    /// Removes a row of repeating detail. The row is kept with who removed it and when, and no
    /// longer shows as current detail. Removing a row that is already removed does nothing.
    /// </summary>
    public void RemoveProfileItem(string kind, Guid itemId, IModificationContext context)
    {
        EnsureCanModify(context);

        var item = ProfileItems(kind).FirstOrDefault(i => i.Id == itemId)
            ?? throw new DomainException("name.profile.notfound", $"That {NameProfileItemKinds.Describe(kind)} is not on this name.");
        if (item.IsRemoved)
            return;

        item.MarkRemoved(context.UserId);
        AddDomainEvent(new NameProfileItemRemovedDomainEvent(Id, kind, item.Id, context.UserId));
    }

    /// <summary>Every row of one kind, removed ones included.</summary>
    public IEnumerable<NameProfileItem> ProfileItems(string kind) => kind switch
    {
        NameProfileItemKinds.Alias => _aliases,
        NameProfileItemKinds.AdditionalDateOfBirth => _additionalDatesOfBirth,
        NameProfileItemKinds.Identifier => _identifiers,
        NameProfileItemKinds.ScarMarkTattoo => _scarsMarksTattoos,
        NameProfileItemKinds.Address => _addresses,
        NameProfileItemKinds.Email => _emails,
        NameProfileItemKinds.Employer => _employers,
        NameProfileItemKinds.OrganizationContact => _organizationContacts,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of name detail.")
    };

    private T Added<T>(List<T> items, T item, IModificationContext context) where T : NameProfileItem
    {
        items.Add(item);
        AddDomainEvent(new NameProfileItemAddedDomainEvent(
            Id, item.Kind, item.Id, item.SourceOwnerType, item.SourceOwnerId, context.UserId));
        return item;
    }

    private void Changed(NameProfileItem item, IModificationContext context) =>
        AddDomainEvent(new NameProfileItemChangedDomainEvent(Id, item.Kind, item.Id, context.UserId));

    private static T Current<T>(IEnumerable<T> items, Guid itemId) where T : NameProfileItem =>
        items.FirstOrDefault(i => i.Id == itemId && !i.IsRemoved)
        ?? throw new DomainException("name.profile.notfound", "That detail is not on this name, or it was removed.");

    private void EnsureCanEditProfile(string kind, IModificationContext context)
    {
        EnsureCanModify(context);
        if (NameProfileItemKinds.IsPersonOnly(kind))
            EnsurePerson($"{NameProfileItemKinds.Describe(kind)} entries");
        if (NameProfileItemKinds.IsOrganizationOnly(kind) && NameType != NameTypes.Business)
            throw new DomainException("name.profile.organization-only", $"Only an organization has {NameProfileItemKinds.Describe(kind)}s.");
    }

    private static DomainException Duplicate(string kind) =>
        new("name.profile.duplicate", $"That {NameProfileItemKinds.Describe(kind)} is already on this name.");

    private static DomainException DuplicateContact(string roleCode) =>
        new("name.profile.duplicate",
            $"That name is already a contact of this organization as {OrganizationContactRoles.Label(roleCode).ToLowerInvariant()}. "
            + "Correct that entry instead.");

    /// <summary>
    /// An organization of <paramref name="organizationType"/> may hold a contact in <paramref name="roleCode"/> (D12): a
    /// religious organization, a club or association, a school, an "other" one or one whose type is not recorded holds
    /// building contacts only.
    /// </summary>
    private static void EnsureContactRoleAllowed(string? organizationType, string roleCode)
    {
        if (!OrganizationContactRoles.Allows(organizationType, roleCode))
            throw new DomainException(ContactRoleNotAllowedCode,
                $"{(organizationType is null ? "An organization whose type is not recorded" : "A " + OrganizationTypes.Label(organizationType).ToLowerInvariant())} "
                + "holds building contacts only: a key holder, an emergency contact, a security or alarm contact or its registered agent.");
    }

    /// <summary>
    /// The current contacts' roles all fit <paramref name="organizationType"/> (D12): a type that holds building contacts only
    /// is refused while the organization holds an owner, officer, manager or employee.
    /// </summary>
    private void EnsureContactRolesFit(string? organizationType, IEnumerable<NameOrganizationContact> contacts, string code)
    {
        if (contacts.FirstOrDefault(c => !c.IsRemoved && !OrganizationContactRoles.Allows(organizationType, c.RoleCode)) is { } held)
            throw new DomainException(code,
                $"This organization lists a contact as {OrganizationContactRoles.Label(held.RoleCode).ToLowerInvariant()}, which "
                + $"{(organizationType is null ? "an organization whose type is not recorded" : "a " + OrganizationTypes.Label(organizationType).ToLowerInvariant())} "
                + "does not hold: it holds building contacts only. Remove that contact first.");
    }

    /// <summary>The refusal of a contact role the organization's type does not allow (D12).</summary>
    public const string ContactRoleNotAllowedCode = "name.organization.contact-role";

    /// <summary>
    /// A person cannot become a business while it still holds detail only a person can have,
    /// which a business record would hide. The caller loads those rows when the type changes.
    /// </summary>
    private void EnsureTypeChangeKeepsNoPersonDetail(string nameType)
    {
        if (NameType != NameTypes.Person || nameType == NameTypes.Person)
            return;

        if (_additionalDatesOfBirth.Any(i => !i.IsRemoved) ||
            _scarsMarksTattoos.Any(i => !i.IsRemoved) ||
            _employers.Any(i => !i.IsRemoved))
            throw new DomainException("name.type.person-detail",
                "Remove this person's other dates of birth, scars, marks and tattoos, and employers before making the name a business.");
    }

    /// <summary>
    /// An organization cannot become a person while it holds a type, a closed date, an organization identifier or a contact,
    /// which a person record would hide or refuse (roadmap 1.13, D2, D8, D11). The caller loads the identifiers and contacts
    /// when the type changes. Its links as a NIBRS victim are refused by the name's save, which reads the incidents (PR 6).
    /// </summary>
    /// <param name="organizationIdentifierTypeIds">The jurisdiction's identifier type items that are an organization's
    /// (<see cref="OrganizationIdentifierTypes"/>), with this name's identifiers loaded; null when the caller checks none.</param>
    private void EnsureTypeChangeKeepsNoOrganizationDetail(string nameType, IReadOnlySet<Guid>? organizationIdentifierTypeIds)
    {
        if (NameType != NameTypes.Business || nameType == NameTypes.Business)
            return;

        if (OrganizationTypeCode is not null || ClosedOn is not null)
            throw new DomainException("name.type.organization-detail",
                "Clear this organization's type and closed date before making the name a person.");
        if (organizationIdentifierTypeIds is not null &&
            _identifiers.Any(i => !i.IsRemoved && organizationIdentifierTypeIds.Contains(i.IdentifierTypeId)))
            throw new DomainException("name.type.organization-detail",
                "Remove this organization's employer identification, taxpayer, sales tax permit and license numbers before making the name a person.");
        if (_organizationContacts.Any(c => !c.IsRemoved))
            throw new DomainException("name.type.organization-detail",
                "Remove this organization's contacts before making the name a person.");
    }

    /// <summary>
    /// The organization's present name, to keep as a prior name, when <paramref name="keepPriorNameUntil"/> is given and the
    /// save renames it (roadmap 1.13, D6): null when none is asked for or the name does not change (letter case and the spaces
    /// around it aside). Refused for a person, and for an end date in the future.
    /// </summary>
    private string? PriorNameToKeep(
        string nameType, string lastOrBusinessName, DateTime? keepPriorNameUntil, AgencyCalendar calendar)
    {
        if (keepPriorNameUntil is not { } until)
            return null;
        if (NameType != NameTypes.Business || nameType != NameTypes.Business)
            throw new DomainException("name.prior-name.organization-only",
                "Only an organization keeps its earlier name as a prior name when it is renamed.");
        NameProfileItem.EnsureNotFuture(calendar, null, until);
        return SameText(LastOrBusinessName, lastOrBusinessName) ? null : LastOrBusinessName;
    }

    /// <summary>The stored code for <paramref name="organizationTypeCode"/>: null when none, refused on a person or when unknown.</summary>
    private static string? OrganizationTypeFor(string nameType, string? organizationTypeCode)
    {
        if (string.IsNullOrWhiteSpace(organizationTypeCode))
            return null;
        if (nameType != NameTypes.Business)
            throw new DomainException("name.organization.person-only", "Only an organization has a type and a closed date.");
        return OrganizationTypes.Find(organizationTypeCode)
            ?? throw new DomainException("name.organization.type", $"'{organizationTypeCode}' is not an organization type.");
    }

    private void EnsurePerson(string what)
    {
        if (NameType != NameTypes.Person)
            throw new DomainException("name.profile.person-only", $"Only a person can have {what}.");
    }

    // ── Merge and unmerge (LEITSC section 2) ─────────────────────────────────

    /// <summary>
    /// Merges <paramref name="retired"/> into this name, which survives. Load every kind of detail
    /// row on both names, and this name's descriptor history, before calling.
    /// <list type="bullet">
    /// <item>Each field in <paramref name="fieldsFromRetired"/> takes the retired record's value;
    /// every other field keeps this name's. A changed description is recorded as dated history.</item>
    /// <item>A name or date of birth that is no longer primary on either record is kept as an alias
    /// or an additional date of birth.</item>
    /// <item>The retired record's current detail rows move here, except ones this name already has,
    /// which stay on the retired record.</item>
    /// <item>The retired record is kept, read only, with its own values and record number, which
    /// resolves to this name.</item>
    /// </list>
    /// The returned merge holds what changed. The caller moves the reports, photos and employer
    /// rows that point at the retired name, records each one on it, then calls
    /// <see cref="NameMerge.Complete"/> and adds it.
    /// </summary>
    public NameMerge Merge(
        Name retired,
        IReadOnlyCollection<string> fieldsFromRetired,
        string reason,
        string? evidenceCodes,
        Guid? duplicateCandidateId,
        AgencyCalendar calendar,
        IModificationContext context,
        TimeSpan lockTimeout)
    {
        ArgumentNullException.ThrowIfNull(retired);
        ArgumentNullException.ThrowIfNull(fieldsFromRetired);

        if (retired.Id == Id)
            throw new DomainException("name.merge.same", "A name cannot be merged with itself.");
        if (retired.JurisdictionId != JurisdictionId)
            throw new DomainException("name.merge.jurisdiction", "Only names in the same jurisdiction can be merged.");
        if (retired.NameType != NameType)
            throw new DomainException("name.merge.type", "A person and a business cannot be merged.");
        if (IsDeleted || retired.IsDeleted)
            throw new DomainException("name.merge.deleted", "A deleted name cannot be merged. Restore it first.");
        if (IsRetired || retired.IsRetired)
            throw new DomainException("name.merge.retired", "That name has already been merged into another record.");

        // Index upkeep by a reviewer: neither name needs the reviewer's lock, but one someone
        // else has open for editing is refused (an expired lock counts as free).
        EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Name {RecordNumber}");
        retired.EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Name {retired.RecordNumber}");

        var fields = fieldsFromRetired.Distinct(StringComparer.Ordinal)
            .Select(key => NameMergeFields.Find(key) ?? throw new DomainException("name.merge.field", $"Unknown field '{key}'."))
            .ToList();
        if (fields.FirstOrDefault(f => f.PersonOnly && NameType != NameTypes.Person) is { } businessField)
            throw new DomainException("name.merge.field", $"A business has no {businessField.Label.ToLowerInvariant()}.");
        if (fields.FirstOrDefault(f => f.OrganizationOnly && NameType != NameTypes.Business) is { } organizationField)
            throw new DomainException("name.merge.field", $"A person has no {organizationField.Label.ToLowerInvariant()}.");

        var nowUtc = DateTime.UtcNow;
        var merge = new NameMerge(JurisdictionId, Id, retired.Id, reason, evidenceCodes, duplicateCandidateId, context.UserId, nowUtc);

        var previousName = (LastOrBusinessName, FirstName, MiddleName);
        var previousDateOfBirth = DateOfBirth;

        var changes = new Dictionary<string, (string? Before, string? After)>();
        foreach (var field in fields)
        {
            var before = MergeValue(field.Key);
            var after = retired.MergeValue(field.Key);
            if (!string.Equals(before, after, StringComparison.Ordinal))
                changes[field.Key] = (before, after);
        }

        // D12, D14: the survivor's type, as merged, must allow every contact role it ends up with (its own and those it takes;
        // a contact naming the survivor itself is removed, not taken).
        if (NameType == NameTypes.Business)
        {
            var mergedType = changes.TryGetValue(NameMergeFields.OrganizationTypeCode, out var typeChange)
                ? OrganizationTypes.Find(typeChange.After)
                : OrganizationTypeCode;
            EnsureContactRolesFit(mergedType,
                _organizationContacts.Concat(retired._organizationContacts.Where(c => c.ContactNameId != Id)), "name.merge.contact-role");
        }

        foreach (var (key, change) in changes)
            merge.RecordField(key, change.Before, change.After);

        ApplyFieldValues(changes.ToDictionary(c => c.Key, c => c.Value.After), calendar, context.UserId);
        HistoryOrigins.OfProperties(changes.Keys, IndexFactOrigin.Merge(merge.Id));

        // The primary date of birth may now be one of this person's additional ones.
        if (DateOfBirth is { } dob && dob.Date != previousDateOfBirth?.Date)
        {
            foreach (var same in _additionalDatesOfBirth.Where(d => !d.IsRemoved && d.DateOfBirth == dob.Date).ToList())
            {
                same.MarkRemoved(context.UserId);
                merge.Record(NameMergeEntryKinds.RemovedDateOfBirth, same.Id);
                AddDomainEvent(new NameProfileItemRemovedDomainEvent(Id, same.Kind, same.Id, context.UserId));
            }
        }

        TakeItems(_aliases, retired._aliases, (mine, theirs) => mine.IsSameAs(theirs.LastOrBusinessName, theirs.FirstName, theirs.MiddleName), merge);
        TakeItems(_additionalDatesOfBirth, retired._additionalDatesOfBirth, (mine, theirs) => mine.DateOfBirth == theirs.DateOfBirth, merge,
            theirs => DateOfBirth?.Date == theirs.DateOfBirth);
        TakeItems(_identifiers, retired._identifiers, (mine, theirs) => mine.IsSameAs(theirs.IdentifierTypeId, theirs.Value, theirs.IssuingAuthority), merge);
        TakeItems(_scarsMarksTattoos, retired._scarsMarksTattoos, (_, _) => false, merge);
        TakeItems(_addresses, retired._addresses,
            (mine, theirs) => mine.ToDate is null && theirs.ToDate is null && mine.IsSameAs(theirs.LocationId, theirs.AddressTypeId), merge);
        TakeItems(_emails, retired._emails, (mine, theirs) => mine.IsSameAs(theirs.Address), merge);
        TakeItems(_employers, retired._employers, (_, _) => false, merge);
        TakeOrganizationContacts(retired, merge, context);

        // Losing values are kept: a name or date of birth that is no longer primary on either
        // record becomes an alias or an additional date of birth here.
        foreach (var (last, first, middle) in new[] { previousName, (retired.LastOrBusinessName, retired.FirstName, retired.MiddleName) })
            KeepAsAlias(last, first, middle, merge, context);

        if (NameType == NameTypes.Person)
        {
            foreach (var formerDateOfBirth in new[] { previousDateOfBirth, retired.DateOfBirth })
                KeepAsAdditionalDateOfBirth(formerDateOfBirth, merge, context);
        }

        retired.Retire(Id, nowUtc, context);

        RaiseDetailsUpdated(context,
            ssnChanged: changes.ContainsKey(NameMergeFields.SocialSecurityNumber),
            modusOperandiChanged: changes.ContainsKey(NameMergeFields.ModusOperandi));
        return merge;
    }

    /// <summary>
    /// Undoes <paramref name="merge"/> of <paramref name="retired"/> into this name. Load every
    /// kind of detail row on both names, and this name's descriptor history, before calling.
    /// Fields go back to what this name said before the merge unless someone has changed them since;
    /// detail rows that came from the retired record go back to it; aliases and dates of birth the
    /// merge added are removed. Detail and links added to this name after the merge stay here. The
    /// caller moves back the reports, photos and employer rows the merge recorded.
    /// </summary>
    /// <param name="shownAgain">
    /// What a field says again, by its key, where this name's history says something else than the merge noted down (roadmap 1.29, D13): the value from
    /// before may have been sealed or removed since. Every other field takes what the merge noted down.
    /// </param>
    public NameUnmergeResult Unmerge(
        Name retired, NameMerge merge, string reason, AgencyCalendar calendar, IModificationContext context, TimeSpan lockTimeout,
        IReadOnlyDictionary<string, string?>? shownAgain = null)
    {
        ArgumentNullException.ThrowIfNull(retired);
        ArgumentNullException.ThrowIfNull(merge);

        if (merge.SurvivorNameId != Id || merge.RetiredNameId != retired.Id)
            throw new DomainException("name.unmerge.mismatch", "That merge is not between these two names.");
        if (merge.IsUndone)
            throw new DomainException("name.merge.undone", "This merge has already been undone.");
        if (retired.MergedIntoNameId != Id)
            throw new DomainException("name.unmerge.mismatch", "The retired name no longer points at this record.");
        if (IsRetired)
            throw new DomainException("name.unmerge.chained",
                "This name was itself merged into another record later. Undo that merge first.");
        if (IsDeleted)
            throw new DomainException("name.unmerge.deleted", "Restore the surviving name before undoing the merge.");

        EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Name {RecordNumber}");

        int fieldsKept = 0, rowsKept = 0;

        var restore = new Dictionary<string, string?>();
        foreach (var entry in merge.EntriesOf(NameMergeEntryKinds.Field))
        {
            if (entry.FieldKey is not { } key)
                continue;
            if (string.Equals(MergeValue(key), entry.MergedValue, StringComparison.Ordinal))
                restore[key] = shownAgain is not null && shownAgain.TryGetValue(key, out var shown) ? shown : entry.PreviousValue;
            else
                fieldsKept++; // changed since the merge: the newer value stays
        }

        ApplyFieldValues(restore, calendar, context.UserId);
        HistoryOrigins.OfProperties(restore.Keys, IndexFactOrigin.Unmerge(merge.Id));

        foreach (var entry in merge.EntriesOf(NameMergeEntryKinds.ProfileItem))
        {
            if (entry.ItemId is not { } itemId || entry.Detail is not { } kind || !NameProfileItemKinds.IsSupported(kind))
                continue;
            if (!GiveBack(kind, itemId, retired))
                rowsKept++;
        }

        foreach (var entry in merge.EntriesOf(NameMergeEntryKinds.AddedAlias).Concat(merge.EntriesOf(NameMergeEntryKinds.AddedDateOfBirth)))
        {
            var item = AllProfileItems().FirstOrDefault(i => i.Id == entry.ItemId);
            if (item is null || item.IsRemoved)
                continue;
            item.MarkRemoved(context.UserId);
            AddDomainEvent(new NameProfileItemRemovedDomainEvent(Id, item.Kind, item.Id, context.UserId));
        }

        // D14: a contact the merge kept once gets back the start, end and review dates it had, unless they changed since; a
        // retired organization's contact naming this one, which the merge removed, is put back on it.
        foreach (var entry in merge.EntriesOf(NameMergeEntryKinds.KeptContact))
        {
            var item = _organizationContacts.FirstOrDefault(c => c.Id == entry.ItemId);
            if (item is null || item.IsRemoved || ContactDates(item) != entry.MergedValue)
                continue;
            var (fromDate, reviewedOn, toDate) = ParseContactDates(entry.PreviousValue);
            item.RestoreDates(fromDate, toDate, reviewedOn);
            HistoryOrigins.OfItem(item.Id, IndexFactOrigin.Unmerge(merge.Id));
            AddDomainEvent(new NameProfileItemChangedDomainEvent(Id, item.Kind, item.Id, context.UserId));
        }

        foreach (var entry in merge.EntriesOf(NameMergeEntryKinds.RemovedContact))
        {
            var item = retired._organizationContacts.FirstOrDefault(c => c.Id == entry.ItemId);
            if (item is null || !item.IsRemoved)
                continue;
            item.Unremove();
            retired.AddDomainEvent(new NameProfileItemAddedDomainEvent(
                retired.Id, item.Kind, item.Id, item.SourceOwnerType, item.SourceOwnerId, context.UserId));
        }

        foreach (var entry in merge.EntriesOf(NameMergeEntryKinds.RemovedDateOfBirth))
        {
            var item = _additionalDatesOfBirth.FirstOrDefault(d => d.Id == entry.ItemId);
            if (item is null || !item.IsRemoved || DateOfBirth?.Date == item.DateOfBirth)
                continue;
            item.Unremove();
            AddDomainEvent(new NameProfileItemAddedDomainEvent(Id, item.Kind, item.Id, item.SourceOwnerType, item.SourceOwnerId, context.UserId));
        }

        // D12: each organization, as the unmerge leaves it, must hold only roles its type allows. The survivor's type may go
        // back to one that holds building contacts only while it now lists an owner, and a row given back may have been
        // corrected to such a role since the merge. Nothing is saved when this refuses.
        if (NameType == NameTypes.Business)
            EnsureContactRolesFit(OrganizationTypeCode, _organizationContacts, "name.merge.contact-role");
        if (retired.NameType == NameTypes.Business)
            retired.EnsureContactRolesFit(retired.OrganizationTypeCode, retired._organizationContacts, "name.merge.contact-role");

        retired.MergedIntoNameId = null;
        retired.MergedAtUtc = null;
        merge.MarkUndone(reason, context.UserId, DateTime.UtcNow);

        RaiseDetailsUpdated(context,
            ssnChanged: restore.ContainsKey(NameMergeFields.SocialSecurityNumber),
            modusOperandiChanged: restore.ContainsKey(NameMergeFields.ModusOperandi));
        return new NameUnmergeResult(restore.Count, fieldsKept, rowsKept);
    }

    /// <summary>
    /// Points another name's employer row at the business that survived a merge, or back at the
    /// restored one on unmerge. Index upkeep: the row says the same employer, so the lock is not needed.
    /// </summary>
    public void MoveEmployerLink(Guid employerItemId, Guid fromNameId, Guid toNameId, Guid? mergeId, Guid userId)
    {
        EnsureNotRetired();
        var item = _employers.FirstOrDefault(e => e.Id == employerItemId)
            ?? throw new DomainException("name.profile.notfound", "That employer entry is not on this name.");
        NameLinkRules.EnsureMove(item.EmployerNameId, fromNameId, toNameId, "employer entry");
        if (toNameId == Id)
            throw new DomainException("name.profile.employer.self", "A name cannot be its own employer.");

        item.PointEmployerAt(toNameId);
        HistoryOrigins.OfItem(item.Id, IndexFactOrigin.LinkMoved(mergeId));
        AddDomainEvent(new NameLinkMovedDomainEvent(NameLinkRecordTypes.Employer, item.Id, fromNameId, toNameId, mergeId, null, userId));
    }

    /// <summary>
    /// Points this organization's contact row at the name that survived a merge, or back at the restored one on unmerge
    /// (roadmap 1.13, D14). Index upkeep: the row names the same contact, so the lock is not needed. The caller leaves a row
    /// where it is when the move would make the organization its own contact or list the name twice in the role
    /// (<see cref="HoldsContact"/>).
    /// </summary>
    public void MoveOrganizationContactLink(Guid contactItemId, Guid fromNameId, Guid toNameId, Guid? mergeId, Guid userId)
    {
        EnsureNotRetired();
        var item = _organizationContacts.FirstOrDefault(c => c.Id == contactItemId)
            ?? throw new DomainException("name.profile.notfound", "That contact entry is not on this name.");
        NameLinkRules.EnsureMove(item.ContactNameId, fromNameId, toNameId, "organization contact entry");
        if (toNameId == Id)
            throw new DomainException(NameOrganizationContact.SelfCode, "An organization cannot be its own contact.");
        if (!item.IsRemoved && HoldsContact(toNameId, item.RoleCode, item.Id))
            throw DuplicateContact(item.RoleCode);

        item.PointContactAt(toNameId);
        HistoryOrigins.OfItem(item.Id, IndexFactOrigin.LinkMoved(mergeId));
        AddDomainEvent(new NameLinkMovedDomainEvent(NameLinkRecordTypes.OrganizationContact, item.Id, fromNameId, toNameId, mergeId, null, userId));
    }

    /// <summary>A field's value as a merge records it: ids as "D" GUIDs, dates as yyyy-MM-dd, invariant numbers.</summary>
    public string? MergeValue(string key) => key switch
    {
        NameMergeFields.LastOrBusinessName => LastOrBusinessName,
        NameMergeFields.FirstName => FirstName,
        NameMergeFields.MiddleName => MiddleName,
        NameMergeFields.SuffixId => FormatId(SuffixId),
        NameMergeFields.SexId => FormatId(SexId),
        NameMergeFields.RaceId => FormatId(RaceId),
        NameMergeFields.EthnicityId => FormatId(EthnicityId),
        NameMergeFields.DateOfBirth => FormatDate(DateOfBirth),
        NameMergeFields.PlaceOfBirth => PlaceOfBirth,
        NameMergeFields.IsCitizen => FormatFlag(IsCitizen),
        NameMergeFields.DeceasedDate => FormatDate(DeceasedDate),
        NameMergeFields.IsUnidentified => FormatFlag(IsUnidentified),
        NameMergeFields.DriversLicenseNumber => DriversLicenseNumber,
        NameMergeFields.DriversLicenseStateId => FormatId(DriversLicenseStateId),
        NameMergeFields.SocialSecurityNumber => SocialSecurityNumber,
        NameMergeFields.FbiNumber => FbiNumber,
        NameMergeFields.LocalNumber => LocalNumber,
        NameMergeFields.FingerprintClassification => FingerprintClassification,
        NameMergeFields.HeightInches => FormatNumber(HeightInches),
        NameMergeFields.WeightLbs => FormatNumber(WeightLbs),
        NameMergeFields.HairColorId => FormatId(HairColorId),
        NameMergeFields.EyeColorId => FormatId(EyeColorId),
        NameMergeFields.SkinToneId => FormatId(SkinToneId),
        NameMergeFields.PrimaryPhone => PrimaryPhone,
        NameMergeFields.PrimaryPhoneExtension => PrimaryPhoneExtension,
        NameMergeFields.WorkPhone => WorkPhone,
        NameMergeFields.WorkPhoneExtension => WorkPhoneExtension,
        NameMergeFields.OtherPhone => OtherPhone,
        NameMergeFields.OtherPhoneExtension => OtherPhoneExtension,
        NameMergeFields.PrimaryLocationId => FormatId(PrimaryLocationId),
        NameMergeFields.SecondaryLocationId => FormatId(SecondaryLocationId),
        NameMergeFields.ModusOperandi => ModusOperandi,
        NameMergeFields.OrganizationTypeCode => OrganizationTypeCode,
        NameMergeFields.ClosedOn => ClosedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => throw new DomainException("name.merge.field", $"Unknown field '{key}'.")
    };

    private void ApplyFieldValues(IReadOnlyDictionary<string, string?> values, AgencyCalendar calendar, Guid userId)
    {
        if (values.Count == 0)
            return;

        // A changed description is recorded as dated history first, as an edit would be.
        var descriptors = new NameDescriptors(
            values.TryGetValue(NameMergeFields.HeightInches, out var h) ? ParseNumber(h) : HeightInches,
            values.TryGetValue(NameMergeFields.WeightLbs, out var w) ? ParseNumber(w) : WeightLbs,
            values.TryGetValue(NameMergeFields.HairColorId, out var hair) ? ParseId(hair) : HairColorId,
            values.TryGetValue(NameMergeFields.EyeColorId, out var eye) ? ParseId(eye) : EyeColorId,
            values.TryGetValue(NameMergeFields.SkinToneId, out var skin) ? ParseId(skin) : SkinToneId);
        if (NameType == NameTypes.Person && descriptors != CurrentDescriptors)
        {
            var entry = AppendDescriptorEntry(DayOfDescriptorChange(calendar), descriptors, source: null, calendar, userId).Recorded;
            if (entry is not null)
                AddDomainEvent(new NameDescriptorsRecordedDomainEvent(
                    Id, entry.Id, entry.EffectiveDate, BecameCurrent: true, SourceOwnerType: null, SourceOwnerId: null, userId));
        }

        foreach (var (key, value) in values)
        {
            switch (key)
            {
                case NameMergeFields.LastOrBusinessName:
                    LastOrBusinessName = string.IsNullOrWhiteSpace(value)
                        ? throw new DomainException("name.merge.field", "The surviving name needs a last or business name.")
                        : value;
                    break;
                case NameMergeFields.FirstName: FirstName = value; break;
                case NameMergeFields.MiddleName: MiddleName = value; break;
                case NameMergeFields.SuffixId: SuffixId = ParseId(value); break;
                case NameMergeFields.SexId: SexId = ParseId(value); break;
                case NameMergeFields.RaceId: RaceId = ParseId(value); break;
                case NameMergeFields.EthnicityId: EthnicityId = ParseId(value); break;
                case NameMergeFields.DateOfBirth: DateOfBirth = ParseDate(value); break;
                case NameMergeFields.PlaceOfBirth: PlaceOfBirth = value; break;
                case NameMergeFields.IsCitizen: IsCitizen = ParseFlag(value); break;
                case NameMergeFields.DeceasedDate: DeceasedDate = ParseDate(value); break;
                case NameMergeFields.IsUnidentified: IsUnidentified = ParseFlag(value); break;
                case NameMergeFields.DriversLicenseNumber: DriversLicenseNumber = value; break;
                case NameMergeFields.DriversLicenseStateId: DriversLicenseStateId = ParseId(value); break;
                case NameMergeFields.SocialSecurityNumber: SocialSecurityNumber = value; break;
                case NameMergeFields.FbiNumber: FbiNumber = value; break;
                case NameMergeFields.LocalNumber: LocalNumber = value; break;
                case NameMergeFields.FingerprintClassification: FingerprintClassification = value; break;
                case NameMergeFields.HeightInches: HeightInches = ParseNumber(value); break;
                case NameMergeFields.WeightLbs: WeightLbs = ParseNumber(value); break;
                case NameMergeFields.HairColorId: HairColorId = ParseId(value); break;
                case NameMergeFields.EyeColorId: EyeColorId = ParseId(value); break;
                case NameMergeFields.SkinToneId: SkinToneId = ParseId(value); break;
                case NameMergeFields.PrimaryPhone: PrimaryPhone = value; break;
                case NameMergeFields.PrimaryPhoneExtension: PrimaryPhoneExtension = value; break;
                case NameMergeFields.WorkPhone: WorkPhone = value; break;
                case NameMergeFields.WorkPhoneExtension: WorkPhoneExtension = value; break;
                case NameMergeFields.OtherPhone: OtherPhone = value; break;
                case NameMergeFields.OtherPhoneExtension: OtherPhoneExtension = value; break;
                case NameMergeFields.PrimaryLocationId: PrimaryLocationId = ParseId(value); break;
                case NameMergeFields.SecondaryLocationId: SecondaryLocationId = ParseId(value); break;
                case NameMergeFields.ModusOperandi: ModusOperandi = value; break;
                case NameMergeFields.OrganizationTypeCode: OrganizationTypeCode = OrganizationTypes.Find(value); break;
                case NameMergeFields.ClosedOn:
                    ClosedOn = string.IsNullOrEmpty(value) ? null : DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    break;
                default: throw new DomainException("name.merge.field", $"Unknown field '{key}'.");
            }
        }
    }

    /// <summary>Moves the retired record's current rows here, leaving ones this name already has.</summary>
    private void TakeItems<T>(
        List<T> mine,
        List<T> theirs,
        Func<T, T, bool> isSame,
        NameMerge merge,
        Func<T, bool>? alreadyCovered = null) where T : NameProfileItem
    {
        foreach (var item in theirs.Where(i => !i.IsRemoved).ToList())
        {
            if (alreadyCovered?.Invoke(item) == true || mine.Any(m => !m.IsRemoved && isSame(m, item)))
                continue;

            theirs.Remove(item);
            item.MoveTo(Id);
            mine.Add(item);
            merge.Record(NameMergeEntryKinds.ProfileItem, item.Id, item.Kind);
        }
    }

    /// <summary>
    /// The retired organization's current contacts move here as every detail row does (D14), except: one naming this
    /// organization itself is removed (it would be its own contact), and one this organization already holds for the same
    /// name in the same role stays on the retired record while this one's row takes the earlier start and the later review.
    /// The merge records each, for the unmerge.
    /// </summary>
    private void TakeOrganizationContacts(Name retired, NameMerge merge, IModificationContext context)
    {
        foreach (var item in retired._organizationContacts.Where(c => !c.IsRemoved).ToList())
        {
            if (item.ContactNameId == Id)
            {
                item.MarkRemoved(context.UserId);
                merge.Record(NameMergeEntryKinds.RemovedContact, item.Id, item.Kind);
                retired.AddDomainEvent(new NameProfileItemRemovedDomainEvent(retired.Id, item.Kind, item.Id, context.UserId));
                continue;
            }

            if (_organizationContacts.FirstOrDefault(c => !c.IsRemoved && c.IsSameAs(item.ContactNameId, item.RoleCode)) is { } mine)
            {
                var before = ContactDates(mine);
                if (mine.KeepOnceWith(item))
                {
                    merge.RecordRowValues(NameMergeEntryKinds.KeptContact, mine.Id, before, ContactDates(mine));
                    HistoryOrigins.OfItem(mine.Id, IndexFactOrigin.Merge(merge.Id, takenFromItemId: item.Id));
                    AddDomainEvent(new NameProfileItemChangedDomainEvent(Id, mine.Kind, mine.Id, context.UserId));
                }
                continue;
            }

            retired._organizationContacts.Remove(item);
            item.MoveTo(Id);
            _organizationContacts.Add(item);
            merge.Record(NameMergeEntryKinds.ProfileItem, item.Id, item.Kind);
        }
    }

    /// <summary>
    /// A contact row's start, review and end dates as a merge records them: "yyyy-MM-dd|yyyy-MM-dd|yyyy-MM-dd", an empty part
    /// for none.
    /// </summary>
    private static string ContactDates(NameOrganizationContact contact) =>
        $"{contact.FromDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
        + $"|{contact.ReviewedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
        + $"|{contact.ToDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    private static (DateTime? FromDate, DateOnly? ReviewedOn, DateTime? ToDate) ParseContactDates(string? value)
    {
        var parts = (value ?? string.Empty).Split('|');
        DateTime? fromDate = parts.Length > 0 && DateTime.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var from) ? from : null;
        DateOnly? reviewedOn = parts.Length > 1 && DateOnly.TryParseExact(parts[1], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var reviewed) ? reviewed : null;
        DateTime? toDate = parts.Length > 2 && DateTime.TryParseExact(parts[2], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var to) ? to : null;
        return (fromDate, reviewedOn, toDate);
    }

    /// <summary>On unmerge, a row that came from the retired record goes back to it. False when it is no longer here.</summary>
    private bool GiveBack(string kind, Guid itemId, Name retired)
    {
        return kind switch
        {
            NameProfileItemKinds.Alias => Give(_aliases, retired._aliases),
            NameProfileItemKinds.AdditionalDateOfBirth => Give(_additionalDatesOfBirth, retired._additionalDatesOfBirth),
            NameProfileItemKinds.Identifier => Give(_identifiers, retired._identifiers),
            NameProfileItemKinds.ScarMarkTattoo => Give(_scarsMarksTattoos, retired._scarsMarksTattoos),
            NameProfileItemKinds.Address => Give(_addresses, retired._addresses),
            NameProfileItemKinds.Email => Give(_emails, retired._emails),
            NameProfileItemKinds.Employer => Give(_employers, retired._employers),
            NameProfileItemKinds.OrganizationContact => Give(_organizationContacts, retired._organizationContacts),
            _ => false
        };

        bool Give<T>(List<T> mine, List<T> theirs) where T : NameProfileItem
        {
            var item = mine.FirstOrDefault(i => i.Id == itemId);
            if (item is null)
                return false;

            mine.Remove(item);
            item.MoveTo(retired.Id);
            theirs.Add(item);
            return true;
        }
    }

    private IEnumerable<NameProfileItem> AllProfileItems() =>
        NameProfileItemKinds.All.SelectMany(ProfileItems);

    private void KeepAsAlias(string last, string? first, string? middle, NameMerge merge, IModificationContext context)
    {
        if (string.IsNullOrWhiteSpace(last))
            return;
        if (NameType != NameTypes.Person)
        {
            first = null;
            middle = null;
        }

        if (SameText(last, LastOrBusinessName) && SameText(first, FirstName) && SameText(middle, MiddleName))
            return;
        if (_aliases.Any(a => !a.IsRemoved && a.IsSameAs(last, first, middle)))
            return;

        var alias = Added(_aliases, new NameAlias(Id, JurisdictionId, context.UserId, null, null, last, first, middle), context);
        merge.Record(NameMergeEntryKinds.AddedAlias, alias.Id);
    }

    private void KeepAsAdditionalDateOfBirth(DateTime? dateOfBirth, NameMerge merge, IModificationContext context)
    {
        if (dateOfBirth is not { } dob || dob.Date == DateOfBirth?.Date || dob.Date > DateTime.UtcNow.Date)
            return;
        if (_additionalDatesOfBirth.Any(d => !d.IsRemoved && d.DateOfBirth == dob.Date))
            return;

        var item = Added(_additionalDatesOfBirth, new NameAdditionalDateOfBirth(Id, JurisdictionId, context.UserId, null, dob), context);
        merge.Record(NameMergeEntryKinds.AddedDateOfBirth, item.Id);
    }

    private void Retire(Guid survivorNameId, DateTime nowUtc, IModificationContext context)
    {
        if (IsLocked)
        {
            LockedByUserId = null;
            LockedAtUtc = null;
            AddDomainEvent(new LockReleasedDomainEvent<Name>(Id, context.UserId));
        }

        MergedIntoNameId = survivorNameId;
        MergedAtUtc = nowUtc;
    }

    private void RaiseDetailsUpdated(IModificationContext context, bool ssnChanged, bool modusOperandiChanged) =>
        AddDomainEvent(new NameDetailsUpdatedDomainEvent(
            Id, NameType, LastOrBusinessName, FirstName, MiddleName,
            SexId, RaceId, DateOfBirth, DriversLicenseNumber, DriversLicenseStateId,
            HeightInches, WeightLbs, HairColorId, EyeColorId,
            SuffixId, PlaceOfBirth, FbiNumber, LocalNumber,
            PrimaryPhone, PrimaryPhoneExtension, WorkPhone, WorkPhoneExtension, OtherPhone, OtherPhoneExtension,
            ssnChanged, IsCitizen, DeceasedDate, PrimaryLocationId, SecondaryLocationId, context.UserId,
            EthnicityId, SkinToneId, IsUnidentified, FingerprintClassification, modusOperandiChanged));

    private void EnsureNotRetired()
    {
        if (IsRetired)
            throw new DomainException("name.merged",
                "This name was merged into another record and can no longer be changed. Undo the merge to change it.");
    }

    protected override void EnsureCanModify(IModificationContext context)
    {
        EnsureNotRetired();
        base.EnsureCanModify(context);
    }

    /// <summary>
    /// The name's edit rules for its photos (1.25 PR 12b), as for its details: not a retired name, and not while another
    /// user edits it. The name page offers upload, primary and remove only while the user edits the name.
    /// </summary>
    public void EnsureCanChangePhotos(IModificationContext context) => EnsureCanModify(context);

    public override void AcquireLock(IModificationContext context, TimeSpan lockTimeout)
    {
        EnsureNotRetired();
        base.AcquireLock(context, lockTimeout);
    }

    public override void EnsureCanTakeOverLock(IModificationContext context, TimeSpan lockTimeout)
    {
        EnsureNotRetired();
        base.EnsureCanTakeOverLock(context, lockTimeout);
    }

    private static bool SameText(string? a, string? b) =>
        string.Equals(a?.Trim() ?? string.Empty, b?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private static string? FormatId(Guid? value) => value?.ToString("D");
    private static Guid? ParseId(string? value) => string.IsNullOrEmpty(value) ? null : Guid.Parse(value);
    private static string? FormatDate(DateTime? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateTime? ParseDate(string? value) =>
        string.IsNullOrEmpty(value) ? null : DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string? FormatNumber(int? value) => value?.ToString(CultureInfo.InvariantCulture);
    private static int? ParseNumber(string? value) => string.IsNullOrEmpty(value) ? null : int.Parse(value, CultureInfo.InvariantCulture);
    private static string FormatFlag(bool value) => value ? "true" : "false";
    private static bool ParseFlag(string? value) => value == "true";

    private void EnsureAdditionalDateOfBirth(DateTime dateOfBirth, AgencyCalendar calendar, DateTime? stored)
    {
        // A date the row already holds is not refused: another agency, further east, saved it as its today.
        if (dateOfBirth.Date > calendar.Today && dateOfBirth.Date != stored?.Date)
            throw new DomainException("name.dob.future", "A date of birth cannot be in the future.");
        if (DateOfBirth?.Date == dateOfBirth.Date)
            throw new DomainException("name.dob.primary", "That is already the primary date of birth.");
    }

    private static void EnsureUnidentifiedIsPerson(string nameType, bool isUnidentified)
    {
        if (isUnidentified && nameType != NameTypes.Person)
            throw new DomainException("name.unidentified.person-only", "Only a person can be marked unidentified.");
    }

    private static string? NormalizeFingerprintClassification(string? value)
    {
        var trimmed = value?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string? NormalizeText(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    public override void SoftDelete(Guid userId)
    {
        EnsureNotRetired();
        base.SoftDelete(userId);
        DeletedBy = userId;
        DeletedAtUtc = DateTime.UtcNow;
        AddDomainEvent(new NameSoftDeletedDomainEvent(Id, userId));
    }

    public override void Restore(Guid userId)
    {
        base.Restore(userId);
        DeletedBy = null;
        DeletedAtUtc = null;
        AddDomainEvent(new NameRestoredDomainEvent(Id, userId));
    }
}

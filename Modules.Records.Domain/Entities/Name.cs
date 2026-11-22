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
public sealed class Name : LockableAggregateRoot<Name>, IMultiTenant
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

    public const int FingerprintClassificationMaxLength = 20;
    public const int ModusOperandiMaxLength = 2000;

    private readonly List<NameAlias> _aliases = new();
    private readonly List<NameAdditionalDateOfBirth> _additionalDatesOfBirth = new();
    private readonly List<NameIdentifier> _identifiers = new();
    private readonly List<NameScarMarkTattoo> _scarsMarksTattoos = new();
    private readonly List<NameAddress> _addresses = new();
    private readonly List<NameEmail> _emails = new();
    private readonly List<NameEmployer> _employers = new();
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

    /// <summary>Dated descriptions, in the order recorded. Use <see cref="DescriptorTimeline"/> for date order.</summary>
    public IReadOnlyList<NameDescriptorEntry> DescriptorHistory => _descriptorHistory;

    public DatedHistory<NameDescriptorEntry> DescriptorTimeline => new(_descriptorHistory);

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
        string? modusOperandi = null)
    {
        EnsureUnidentifiedIsPerson(nameType, isUnidentified);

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
        string? modusOperandi = null)
    {
        EnsureCanModify(context);
        EnsureUnidentifiedIsPerson(nameType, isUnidentified);
        EnsureTypeChangeKeepsNoPersonDetail(nameType);
        if (dateOfBirth is { } dob && dob.Date != DateOfBirth?.Date &&
            _additionalDatesOfBirth.Any(d => !d.IsRemoved && d.DateOfBirth == dob.Date))
            throw new DomainException("name.dob.additional",
                "That date is already one of this person's other dates of birth. Remove it there first.");

        var ssnChanged = !string.Equals(SocialSecurityNumber, socialSecurityNumber, StringComparison.Ordinal);
        var newModusOperandi = NormalizeText(modusOperandi);
        var modusOperandiChanged = !string.Equals(ModusOperandi, newModusOperandi, StringComparison.Ordinal);

        // A changed description of a person is kept as dated history (today, no source report)
        // before the fields take the new values. A business has no description history.
        var descriptors = new NameDescriptors(heightInches, weightLbs, hairColorId, eyeColorId, skinToneId);
        NameDescriptorEntry? descriptorEntry = null;
        if (nameType == NameTypes.Person && descriptors != CurrentDescriptors)
            descriptorEntry = AppendDescriptorEntry(DateTime.UtcNow.Date, descriptors, source: null, context.UserId).Recorded;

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
        PrimaryLocationId   = primaryLocationId;
        SecondaryLocationId = secondaryLocationId;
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
        IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(reported);
        EnsureCanModify(context);
        EnsurePerson("a physical description");

        if (reported.IsEmpty)
            throw new DomainException("name.descriptors.empty", "Enter at least one descriptor to record.");
        if (effectiveDate.Date > DateTime.UtcNow.Date)
            throw new DomainException("name.descriptors.future", "A description cannot take effect in the future.");

        EnsureDescriptorBaseline();
        var inEffect = DescriptorTimeline.AsOf(effectiveDate)?.Descriptors;
        var change = AppendDescriptorEntry(effectiveDate, reported.Over(inEffect), source, context.UserId);
        if (change.Recorded is not { } entry)
            return null;

        AddDomainEvent(new NameDescriptorsRecordedDomainEvent(
            Id, entry.Id, entry.EffectiveDate, change.BecameCurrent,
            source?.OwnerType, source?.OwnerId, context.UserId));
        return entry;
    }

    private DatedHistoryChange<NameDescriptorEntry> AppendDescriptorEntry(
        DateTime effectiveDate, NameDescriptors descriptors, SourceReport? source, Guid userId)
    {
        EnsureDescriptorBaseline();

        var entry = new NameDescriptorEntry(JurisdictionId, Id, effectiveDate, userId, source, descriptors);
        var change = DescriptorTimeline.Record(entry);
        if (!change.WasRecorded)
            return change;

        _descriptorHistory.Add(entry);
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
    /// Names entered before descriptor history existed hold their description in the fields
    /// only. The first time it changes, that description is written into the history as of the
    /// day the record was created, attributed to its creator, so the history shows what it
    /// changed from.
    /// </summary>
    private void EnsureDescriptorBaseline()
    {
        if (_descriptorHistory.Count > 0 || CurrentDescriptors.IsEmpty)
            return;

        var recordedAt = CreatedAt == default ? DateTime.UtcNow : CreatedAt;
        _descriptorHistory.Add(new NameDescriptorEntry(
            JurisdictionId, Id, recordedAt.Date, CreatedBy, source: null, CurrentDescriptors, recordedAt));
    }

    // ── Repeating detail: aliases, dates of birth, identifiers, SMT, addresses, emails, employers ──

    /// <summary>Adds an alias. The same name already on record (ignoring case) is returned instead.</summary>
    public NameAlias AddAlias(
        Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName,
        SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Alias, context);

        var existing = _aliases.FirstOrDefault(a => !a.IsRemoved && a.IsSameAs(lastOrBusinessName, firstName, middleName));
        if (existing is not null)
            return existing;

        var alias = new NameAlias(Id, JurisdictionId, context.UserId, source, aliasTypeId, lastOrBusinessName, firstName, middleName);
        return Added(_aliases, alias, context);
    }

    public void UpdateAlias(
        Guid aliasId, Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName,
        SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Alias, context);
        var alias = Current(_aliases, aliasId);
        if (_aliases.Any(a => !a.IsRemoved && a.Id != aliasId && a.IsSameAs(lastOrBusinessName, firstName, middleName)))
            throw Duplicate(NameProfileItemKinds.Alias);
        alias.Update(aliasTypeId, lastOrBusinessName, firstName, middleName, source);
        Changed(alias, context);
    }

    /// <summary>Adds a date of birth the person has given besides the primary one.</summary>
    public NameAdditionalDateOfBirth AddAdditionalDateOfBirth(DateTime dateOfBirth, SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.AdditionalDateOfBirth, context);
        EnsureAdditionalDateOfBirth(dateOfBirth);

        var existing = _additionalDatesOfBirth.FirstOrDefault(d => !d.IsRemoved && d.DateOfBirth == dateOfBirth.Date);
        if (existing is not null)
            return existing;

        return Added(_additionalDatesOfBirth,
            new NameAdditionalDateOfBirth(Id, JurisdictionId, context.UserId, source, dateOfBirth), context);
    }

    public void UpdateAdditionalDateOfBirth(Guid itemId, DateTime dateOfBirth, SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.AdditionalDateOfBirth, context);
        EnsureAdditionalDateOfBirth(dateOfBirth);
        var item = Current(_additionalDatesOfBirth, itemId);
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
        SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Address, context);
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
        SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Address, context);
        NameProfileItem.EnsureDateRange(fromDate, toDate);
        var item = Current(_addresses, itemId);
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
        SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Employer, context);
        return Added(_employers,
            new NameEmployer(Id, JurisdictionId, context.UserId, source, employerName, employerNameId, occupation, fromDate, toDate),
            context);
    }

    public void UpdateEmployer(
        Guid itemId, string employerName, Guid? employerNameId, string? occupation, DateTime? fromDate, DateTime? toDate,
        SourceReport? source, IModificationContext context)
    {
        EnsureCanEditProfile(NameProfileItemKinds.Employer, context);
        var item = Current(_employers, itemId);
        item.Update(employerName, employerNameId, occupation, fromDate, toDate, source);
        Changed(item, context);
    }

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
    }

    private static DomainException Duplicate(string kind) =>
        new("name.profile.duplicate", $"That {NameProfileItemKinds.Describe(kind)} is already on this name.");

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

    private void EnsurePerson(string what)
    {
        if (NameType != NameTypes.Person)
            throw new DomainException("name.profile.person-only", $"Only a person can have {what}.");
    }

    private void EnsureAdditionalDateOfBirth(DateTime dateOfBirth)
    {
        if (dateOfBirth.Date > DateTime.UtcNow.Date)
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

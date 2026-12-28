using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Commands.UpdateLocationDetails;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Organizations;
using Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.UpdatePropertyItemDetails;
using Modules.Records.Application.PropertyItems.Queries.SearchPropertyBySerial;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.UI.Api;

// Request and response shapes the MediatR types cannot serve as they are. Responses are otherwise the
// application DTOs (IncidentDto, NarrativeDto, NameDto, LocationDto, PicklistItemDto, ChargeDto), so the API and
// the UI read the same thing; a name's SSN is masked, as the pages show it (NameApiEndpoints). A request body is a record of its own where the MediatR type does not bind
// cleanly (IncidentDetails has required members; a date of birth is read as a calendar date), where the record's id
// comes from the route rather than the body (the saves), or where it would let a client widen a query.

/// <summary>Email and password, as on the sign-in page, and the user's acknowledgement of the notice shown before them.</summary>
/// <param name="NoticeAcknowledged">
/// Must be true: the user was shown <c>notice</c> from <c>GET /api/v1/auth/options</c> and went on (or ticked it, where
/// <c>noticeAcknowledgement</c> is <c>checkbox</c>). CJIS AC-8, roadmap 1.5 PR 4.
/// </param>
/// <param name="NoticeVersion">
/// Required: the <c>noticeVersion</c> the user was shown, which the sign-in's audit row keeps. Refused when the server's notice
/// is another by now.
/// </param>
public sealed record SignInRequest(string? Email, string? Password, bool NoticeAcknowledged = false, string? NoticeVersion = null);

/// <summary>A code from the authenticator app, or one of the recovery codes when <see cref="UseRecoveryCode"/> is set.</summary>
public sealed record SecondFactorRequest(string? Code, bool UseRecoveryCode = false);

/// <summary>
/// The outcome of a sign-in step. <see cref="Status"/> is <c>signed-in</c> (the session cookie is set) or
/// <c>second-factor-required</c> (send a code to <c>POST /api/v1/auth/sign-in/mfa</c>).
/// </summary>
public sealed record SignInResponse(string Status, CurrentUserResponse? User = null)
{
    public const string SignedIn = "signed-in";
    public const string SecondFactorRequired = "second-factor-required";
}

/// <summary>
/// The signed-in session's idle lock and end (roadmap 1.5 PR 3a, D5, D6), from <c>GET /api/v1/auth/session</c>. Times are
/// the server's: a client times its lock, warnings and end from their difference to <see cref="NowUtc"/>, never from its own
/// clock.
/// </summary>
/// <param name="State"><c>active</c>, or <c>locked</c> for inactivity.</param>
/// <param name="NowUtc">The server's time when it answered.</param>
/// <param name="LockAtUtc">When the session locks without further activity, or locked.</param>
/// <param name="EndsAtUtc">When the session ends, whatever the activity: its absolute limit.</param>
/// <param name="UnlockNeedsCode">An unlock now needs an authenticator or recovery code as well as the password (30 minutes inactive).</param>
/// <param name="Demo">A session the public demo issued: it unlocks with "Continue", sending neither password nor code.</param>
/// <param name="CanUnlock">
/// False when no unlock can succeed: the code is needed and the account has none, or a demo visitor's session once the demo
/// is off. The user signs out and signs in again.
/// </param>
public sealed record SessionStatusResponse(
    string State, DateTime NowUtc, DateTime LockAtUtc, DateTime EndsAtUtc, bool UnlockNeedsCode, bool Demo, bool CanUnlock)
{
    public const string Active = "active";
    public const string Locked = "locked";
}

/// <summary>
/// The password, and an authenticator or recovery code when <see cref="SessionStatusResponse.UnlockNeedsCode"/> says so, to
/// unlock a locked session or re-authenticate in an open one (roadmap 1.5 PR 3a, D5, D19). A demo visitor's session sends
/// neither.
/// </summary>
public sealed record ReauthenticateRequest(string? Password, string? Code);

/// <summary>The antiforgery request token for the <see cref="HeaderName"/> header of every unsafe request.</summary>
public sealed record AntiforgeryTokenResponse(string HeaderName, string RequestToken);

/// <summary>What the sign-in screen may offer, and what it must show first. Anonymous, so it carries nothing else.</summary>
/// <param name="DemoSignIn">Whether the public demo sign-in (a visitor account at the demo agency) is offered.</param>
/// <param name="Notice">
/// The notice to show before any field (CJIS AC-8, roadmap 1.5 PR 4): plain text, its paragraphs parted by a blank line.
/// </param>
/// <param name="NoticeVersion">Which text that is, sent back with the sign-in as <c>noticeVersion</c>.</param>
/// <param name="NoticeAcknowledgement">
/// <c>sign-in</c>: selecting the button acknowledges the notice, and a sentence beside the button says so. <c>checkbox</c>: the
/// user ticks it first.
/// </param>
/// <param name="BuiltBy">Who the demo's own pages name; null where the demo is not offered or nobody is configured.</param>
/// <param name="DemoRoles">The roles a demo visitor chooses from, the default first; empty where there is no choice.</param>
public sealed record SignInOptionsResponse(
    bool DemoSignIn, string Notice, string NoticeVersion, string NoticeAcknowledgement, DemoBuiltByResponse? BuiltBy, IReadOnlyList<DemoRoleResponse> DemoRoles)
{
    public const string BySigningIn = "sign-in";
    public const string ByCheckbox = "checkbox";
}

/// <summary>Who is signed in, in which agency, and what they may do there.</summary>
/// <param name="AgencyId">
/// The agency the session works in now (classic B0, D4): the one every request of the session reads and writes in, and the
/// one a page sends back in <c>X-Active-Agency</c>. Null when the session works in no agency: a Super user's, or an
/// account none of whose agencies is active and in its jurisdiction now.
/// </param>
/// <param name="Roles">
/// The keys of the roles the user holds in <paramref name="AgencyId"/> now, less any the agency retired; with no agency, those
/// their account holds.
/// </param>
/// <param name="RoleNames">What people read for each of <paramref name="Roles"/>, in the same order: the name the agency gave it, or its usual one.</param>
/// <param name="Permissions">What the user may do in <paramref name="AgencyId"/>, by that agency's version of their roles.</param>
/// <param name="SwitchedOffModules">
/// The agency's modules it does not use (roadmap 1.3), so a screen can say "Arrests is switched off for this agency"
/// rather than that the user's role lacks it. A module limited to units the user is not in is not listed: it is not
/// switched off, and the user simply cannot read it.
/// </param>
/// <param name="AgencyName">The name of <paramref name="AgencyId"/>; null when the session works in no agency.</param>
/// <param name="HomeAgencyId">The account's own agency; null for a Super user or a jurisdiction administrator.</param>
/// <param name="Agencies">
/// The agencies the session may switch to (<c>PUT /api/v1/auth/active-agency</c>), the active one included: those the
/// account belongs to that are active and in its jurisdiction. Empty for a Super user.
/// </param>
/// <param name="SignInSettingsBelowPolicy">
/// This server has a sign-in setting looser than the CJIS Security Policy, or runs the public demo (no news to the demo's own
/// administrator), and the user is an administrator who should know. False for everybody else, whatever the server's settings.
/// </param>
/// <param name="DemoRole">
/// The <c>key</c> of the role a visitor has in the public demo, one of <c>demoRoles</c> from <c>GET /api/v1/auth/options</c>. Null for
/// everybody else, and where the server offers visitors no choice.
/// </param>
public sealed record CurrentUserResponse(
    Guid UserId,
    string? Email,
    string? DisplayName,
    Guid? AgencyId,
    Guid? JurisdictionId,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> RoleNames,
    IReadOnlyList<string> Permissions,
    bool IsDemoUser,
    IReadOnlyList<SwitchedOffModuleResponse> SwitchedOffModules,
    string? AgencyName,
    Guid? HomeAgencyId,
    IReadOnlyList<AgencyChoiceResponse> Agencies,
    bool SignInSettingsBelowPolicy,
    string? DemoRole);

/// <summary>An agency the session may work in: its id, name and code, and whether it is the account's own.</summary>
public sealed record AgencyChoiceResponse(Guid Id, string Name, string Code, bool IsHome);

/// <summary>The agency to move the session to (classic B0, D6): one of <see cref="CurrentUserResponse.Agencies"/>.</summary>
public sealed record ActiveAgencyRequest(Guid AgencyId);

/// <summary>A module the agency does not use: its key and name, and the module it needs that is off, when that is why.</summary>
public sealed record SwitchedOffModuleResponse(string Key, string Name, string? DependsOn, string? DependsOnName);

/// <summary>
/// The incident's editable report fields. Every field is optional: a blank incident number is generated from the
/// agency's numbering format, as on the create page.
/// </summary>
/// <param name="ReportedOn">
/// When the incident was reported to the agency (post-MVP item 2), with its UTC offset (ISO 8601). Left out, the minute
/// the report is created. Not in the future (400 <c>validation</c>).
/// </param>
/// <param name="EntryTypeId">
/// The type the report begins from (roadmap 4.13, entry by type), one of <c>GET /entry-types/for-entry</c>. Left out, the report
/// starts blank. Another agency's is a 404; one switched off a 422 <c>incident.entry-type.off</c>. The report keeps it as an aid
/// to entry, shown as <c>entryType</c> while it is a draft.
/// </param>
public sealed record CreateIncidentRequest(
    string? IncidentNum,
    string? LocalNum,
    string? Description,
    string? CfsNum,
    DateTimeOffset? ReportedOn = null,
    Guid? EntryTypeId = null)
{
    public IncidentDetails ToDetails() => new()
    {
        IncidentNum = IncidentNum ?? string.Empty,
        LocalNum = LocalNum ?? string.Empty,
        Description = Description ?? string.Empty,
        CFSNum = CfsNum ?? string.Empty,
    };
}

/// <summary>
/// A save of the incident page, sent while holding the incident's lock. Like the page's Save, it replaces every
/// field below: a field left out is cleared (<see cref="LocationId"/>, <see cref="OccurredOn"/>). Charges are
/// changed by listing the ones to link and to unlink; the rest stay as they are.
/// </summary>
/// <param name="ExpectedVersion">The <c>version</c> the incident was read with. A save over a newer version is a 409
/// <c>concurrency</c>. Required: left out, the save is a 400 <c>validation</c> naming <c>ExpectedVersion</c>.</param>
/// <param name="IncidentNum">
/// The incident's number as it is stored: read only once the incident exists. A different number is refused (422
/// <c>incident.number.read-only</c>); POST <c>/incidents/{id}/correct-number</c> changes it, with a reason.
/// </param>
/// <param name="OccurredOn">When the incident occurred, with its UTC offset (ISO 8601).</param>
/// <param name="OccurredOnTimeZoneId">
/// The IANA zone the incident keeps for <see cref="OccurredOn"/>, such as <c>America/Chicago</c>. Left out, the
/// agency's zone.
/// </param>
/// <param name="When">
/// The end of the time the incident occurred over and when it was reported (post-MVP item 2). Left out (null), both stay
/// as they are, as for a client written before they existed; given, both are replaced, and either left out of it is
/// cleared. Both are read in <see cref="OccurredOnTimeZoneId"/>'s zone, as <see cref="OccurredOn"/> is. Refusals are 400
/// <c>validation</c> naming <c>When.OccurredTo</c> or <c>When.ReportedOn</c>: an end without <see cref="OccurredOn"/> or
/// before it, a report before it, or either in the future. A save that leaves <c>when</c> out but moves
/// <see cref="OccurredOn"/> past the stored end or report time is a 422 (<c>incident.occurred-to.before-start</c>,
/// <c>incident.reported-on.before-start</c>; <c>incident.occurred-to.needs-start</c> when it clears the start of a span).
/// </param>
/// <param name="Officers">
/// The report's officers of record (post-MVP item 1), all of them, in order: one <c>Reporting</c> officer and any
/// <c>Assisting</c> officers. Left out (null), they stay as they are. An agency user by <c>userId</c> alone (from GET
/// <c>/incidents/officer-choices</c>, or yourself); an officer of another agency, assisting only, by <c>name</c>,
/// <c>otherAgency</c> and <c>badgeNumber</c>. Once named, a reporting officer can be replaced but not removed. Refusals are
/// 422s: <c>officers.reporting.required</c>, <c>officers.reporting.cannot-act</c> (they may not work on this report),
/// <c>officers.user.unknown</c>, <c>officers.repeated</c> and the others under <c>officers.</c>.
/// </param>
public sealed record UpdateIncidentRequest(
    string? IncidentNum,
    string? LocalNum,
    string? Description,
    string? CfsNum,
    Guid? LocationId = null,
    DateTimeOffset? OccurredOn = null,
    string? OccurredOnTimeZoneId = null,
    IReadOnlyList<Guid>? ChargeIdsToAdd = null,
    IReadOnlyList<Guid>? ChargeIdsToRemove = null,
    Guid? ExpectedVersion = null,
    IReadOnlyList<OfficerOfRecordRequest>? Officers = null,
    IncidentWhenRequest? When = null)
{
    public IncidentDetails ToDetails() => new CreateIncidentRequest(IncidentNum, LocalNum, Description, CfsNum).ToDetails();

    /// <summary>The end of the occurrence and when it was reported, as the save command takes them; null leaves both as they are.</summary>
    public IncidentWhen? ToWhen() => When is null ? null : new IncidentWhen(When.OccurredTo?.UtcDateTime, When.ReportedOn?.UtcDateTime);

    /// <summary>The officers as the save command takes them; null when the request leaves them as they are.</summary>
    public IReadOnlyList<OfficerChoice>? ToOfficerChoices() =>
        Officers?.Select(o => new OfficerChoice(o.Role ?? string.Empty, o.UserId, o.Name, o.OtherAgency, o.BadgeNumber)).ToList();
}

/// <summary>
/// The times an incident keeps beside its <c>occurredOn</c> (post-MVP item 2), each with its UTC offset (ISO 8601):
/// <c>occurredTo</c>, the end of the time it occurred over (null when it happened at one time or the end is not known), and
/// <c>reportedOn</c>, when it was reported to the agency.
/// </summary>
public sealed record IncidentWhenRequest(DateTimeOffset? OccurredTo = null, DateTimeOffset? ReportedOn = null);

/// <summary>
/// One officer of record on a report (post-MVP item 1). <c>role</c> is <c>Reporting</c> or <c>Assisting</c> on an incident;
/// <c>Arresting</c>, <c>Transporting</c> or <c>Assisting</c> on an arrest. An agency user is named by <c>userId</c> alone; an
/// officer of another agency (assisting, or an arrest's transporting officer) by <c>name</c> and <c>otherAgency</c>, with
/// <c>badgeNumber</c> if known.
/// </summary>
public sealed record OfficerOfRecordRequest(string? Role, Guid? UserId = null, string? Name = null, string? OtherAgency = null, string? BadgeNumber = null);

/// <summary>A narrative to add to the incident. A supplement is the one still allowed once the report is closed.</summary>
/// <param name="KindId">What kind of narrative it is: the id of an active item of the agency's Narrative Kind list
/// (<c>GET /picklists/NarrativeKind</c>). Left out, it has none: the server never chooses one.</param>
public sealed record CreateNarrativeRequest(string? Title, string? Content, bool AsSupplement = false, Guid? KindId = null);

/// <summary>Who holds a record's lock, sent with a 409 when another user holds it.</summary>
public sealed record LockHolderResponse(Guid UserId, string? DisplayName);

/// <summary>The body of a 201 when the new record cannot be read back by the caller (their roles may create but not read).</summary>
public sealed record CreatedRecordResponse(long RecordNumber);

/// <summary>
/// A person or business for the Master Name Index, as on the Names create page. Only <see cref="NameType"/>
/// (<c>Person</c> or <c>Business</c>) and <see cref="LastOrBusinessName"/> are required. The index is checked for
/// the same person first: a strong match is a 409 (<c>name.possible-duplicate</c>) that lists the candidates. To
/// create anyway, send the request again with their ids in <see cref="ReviewedMatchNameIds"/> and, when the 409 says
/// <c>reasonRequired</c>, a <see cref="NotDuplicateReason"/>.
/// </summary>
/// <param name="DateOfBirth">A date (<c>1990-05-01</c>); a time or offset after it is ignored.</param>
/// <param name="DeceasedDate">A date, like <see cref="DateOfBirth"/>.</param>
/// <param name="OrganizationType">For an organization (<c>Business</c>), its type: one of <c>GET /names/organization-types</c>
/// (roadmap 1.13). Refused on a person.</param>
/// <param name="PremisesLocationId">For an organization, where it operates: a location in the jurisdiction's Master Location
/// Index, kept as its primary address. Refused on a person.</param>
/// <param name="CheckOrganizationFields">For an organization, check what the agency's <c>OrganizationRequiredFields</c>
/// setting requires (its type by default), as the organization screens do; each missing one is a 400 on its field. Left out
/// or null, nothing is checked, so a client that knows none of these fields is never refused.</param>
/// <param name="Identifiers">For an organization, its identifiers (at most 10): each a type from the agency's identifier type
/// picklist (never the Social Security number type), the number and who issued it. They are saved on the new organization and
/// matched first (roadmap 1.13, D9): the same employer identification or state taxpayer number at the same premises is a strong
/// match, so a 409. Refused on a person.</param>
public sealed record CreateNameRequest(
    string? NameType,
    string? LastOrBusinessName,
    string? FirstName = null,
    string? MiddleName = null,
    Guid? SuffixId = null,
    Guid? SexId = null,
    Guid? RaceId = null,
    Guid? EthnicityId = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? DateOfBirth = null,
    string? PlaceOfBirth = null,
    int? HeightInches = null,
    int? WeightLbs = null,
    Guid? HairColorId = null,
    Guid? EyeColorId = null,
    Guid? SkinToneId = null,
    string? DriversLicenseNumber = null,
    Guid? DriversLicenseStateId = null,
    string? SocialSecurityNumber = null,
    string? FbiNumber = null,
    string? LocalNumber = null,
    bool IsCitizen = false,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? DeceasedDate = null,
    string? PrimaryPhone = null,
    string? PrimaryPhoneExtension = null,
    string? WorkPhone = null,
    string? WorkPhoneExtension = null,
    string? OtherPhone = null,
    string? OtherPhoneExtension = null,
    bool IsUnidentified = false,
    string? FingerprintClassification = null,
    string? ModusOperandi = null,
    IReadOnlyList<Guid>? ReviewedMatchNameIds = null,
    string? NotDuplicateReason = null,
    string? OrganizationType = null,
    Guid? PremisesLocationId = null,
    bool? CheckOrganizationFields = null,
    IReadOnlyList<OrganizationIdentifierInput>? Identifiers = null)
{
    public CreateNameCommand ToCommand() => new(
        NameType ?? string.Empty, LastOrBusinessName ?? string.Empty, FirstName, MiddleName,
        SexId, RaceId, DateOfBirth,
        DriversLicenseNumber, DriversLicenseStateId,
        HeightInches, WeightLbs, HairColorId, EyeColorId,
        SuffixId, PlaceOfBirth, FbiNumber, LocalNumber,
        SocialSecurityNumber, IsCitizen, DeceasedDate,
        PrimaryPhone, PrimaryPhoneExtension, WorkPhone, WorkPhoneExtension, OtherPhone, OtherPhoneExtension,
        EthnicityId, SkinToneId, IsUnidentified, FingerprintClassification, ModusOperandi,
        ReviewedMatchNameIds, NotDuplicateReason,
        OrganizationType, PremisesLocationId, CheckOrganizationFields ?? false, Identifiers);

    /// <summary>Never prints the SSN, licence or FBI number, so the request is safe in a log or exception message.</summary>
    public override string ToString() => $"{nameof(CreateNameRequest)} {{ NameType = {NameType} }}";
}

/// <summary>
/// A save of the name's details, as the Names page's Save. Like the incident save it replaces every field below: a
/// field left out is cleared. The aliases, identifiers, addresses and other profile items are not touched. An edit
/// that makes the name match another one is a 409 (<c>name.possible-duplicate</c>), answered as on create.
/// </summary>
/// <param name="PrimaryLocationId">The name's home address in the Master Location Index.</param>
/// <param name="SocialSecurityNumber">A new number, or the masked value a read returned (<c>***-**-1234</c>) to keep
/// the stored one. Left out, the stored number is cleared.</param>
/// <param name="SocialSecurityNumberProposalId">With the masked SSN of a proposed update on this name (as
/// <c>GET /names/{id}/proposed-updates</c> answers it), take that proposal's number (1.25 PR 12a), which never leaves
/// the server in full. Otherwise ignored.</param>
/// <param name="ExpectedVersion">The <c>version</c> the name was read with. A save over a newer version is a 409
/// <c>concurrency</c>. Required: left out, the save is a 400 <c>validation</c> naming <c>ExpectedVersion</c>.</param>
/// <param name="KeepPriorNameUntil">For an organization this save renames, keep its present name as a prior name ending on this
/// date (<c>2026-06-30</c>, not after today in the agency's time zone), in the same save (roadmap 1.13, D6): the alias's
/// type is the agency's prior name (<c>PriorName</c>; 422 <c>name.prior-name.type</c> when the agency switched it off).
/// Ignored when the name does not change; a 400 on this field for a person. Left out, nothing is kept.</param>
public sealed record UpdateNameRequest(
    string? NameType,
    string? LastOrBusinessName,
    string? FirstName = null,
    string? MiddleName = null,
    Guid? SuffixId = null,
    Guid? SexId = null,
    Guid? RaceId = null,
    Guid? EthnicityId = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? DateOfBirth = null,
    string? PlaceOfBirth = null,
    int? HeightInches = null,
    int? WeightLbs = null,
    Guid? HairColorId = null,
    Guid? EyeColorId = null,
    Guid? SkinToneId = null,
    string? DriversLicenseNumber = null,
    Guid? DriversLicenseStateId = null,
    string? SocialSecurityNumber = null,
    string? FbiNumber = null,
    string? LocalNumber = null,
    bool IsCitizen = false,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? DeceasedDate = null,
    Guid? PrimaryLocationId = null,
    Guid? SecondaryLocationId = null,
    string? PrimaryPhone = null,
    string? PrimaryPhoneExtension = null,
    string? WorkPhone = null,
    string? WorkPhoneExtension = null,
    string? OtherPhone = null,
    string? OtherPhoneExtension = null,
    bool IsUnidentified = false,
    string? FingerprintClassification = null,
    string? ModusOperandi = null,
    IReadOnlyList<Guid>? ReviewedMatchNameIds = null,
    string? NotDuplicateReason = null,
    Guid? ExpectedVersion = null,
    Guid? SocialSecurityNumberProposalId = null,
    DateOnly? KeepPriorNameUntil = null)
{
    public UpdateNameDetailsCommand ToCommand(Guid id) => new(
        id, NameType ?? string.Empty, LastOrBusinessName ?? string.Empty, FirstName, MiddleName,
        SexId, RaceId, DateOfBirth,
        DriversLicenseNumber, DriversLicenseStateId,
        HeightInches, WeightLbs, HairColorId, EyeColorId,
        SuffixId, PlaceOfBirth, FbiNumber, LocalNumber,
        SocialSecurityNumber, IsCitizen, DeceasedDate,
        PrimaryLocationId, SecondaryLocationId,
        PrimaryPhone, PrimaryPhoneExtension, WorkPhone, WorkPhoneExtension, OtherPhone, OtherPhoneExtension,
        EthnicityId, SkinToneId, IsUnidentified, FingerprintClassification, ModusOperandi,
        ReviewedMatchNameIds, NotDuplicateReason, ExpectedVersion, KeepPriorNameUntil);

    /// <summary>Never prints the SSN, licence or FBI number, so the request is safe in a log or exception message.</summary>
    public override string ToString() => $"{nameof(UpdateNameRequest)} {{ NameType = {NameType} }}";
}

/// <summary>
/// An organization's type and closed date (roadmap 1.13, D2, D5), saved under the name's lock. Both are replaced: one left
/// out is cleared. Only this route changes them; <c>PUT /names/{id}</c> leaves them as they are.
/// </summary>
/// <param name="OrganizationType">One of <c>GET /names/organization-types</c>, or null for "type not recorded".</param>
/// <param name="ClosedOn">When the organization closed or stopped operating (<c>2025-06-30</c>), not after today in the
/// agency's time zone; null while it operates. A closed organization stays searchable and linkable.</param>
/// <param name="CheckOrganizationFields">Refuse clearing the type when the agency's <c>OrganizationRequiredFields</c> setting
/// requires it, as the organization screens do. Nothing else is checked on a save. Left out or null, nothing is.</param>
/// <param name="ExpectedVersion">The <c>version</c> the name was read with. A save over a newer version is a 409
/// <c>concurrency</c>. Required: left out, the save is a 400 <c>validation</c> naming <c>ExpectedVersion</c>.</param>
public sealed record SaveOrganizationDetailsRequest(
    string? OrganizationType = null,
    DateOnly? ClosedOn = null,
    bool? CheckOrganizationFields = null,
    Guid? ExpectedVersion = null)
{
    public SaveOrganizationDetailsCommand ToCommand(Guid id) =>
        new(id, OrganizationType, ClosedOn, ExpectedVersion, CheckOrganizationFields ?? false);
}

/// <summary>
/// The name record a create ended on. <see cref="LinkedToExisting"/> is true when the agency's automatic linking
/// used an existing record and created nothing (a 200, not a 201); <see cref="DetailsProposed"/> then names the
/// fields the request filled in that wait on that record as a proposed update. <see cref="Name"/> is null when the
/// caller's roles may create names but not read them.
/// </summary>
public sealed record CreateNameResponse(long RecordNumber, bool LinkedToExisting, IReadOnlyList<string> DetailsProposed, NameDto? Name);

/// <summary>
/// "Search before create": what is known about the person or business about to be entered. Sent in a POST body
/// rather than the query string, because it may carry an SSN or a licence number.
/// </summary>
/// <param name="LocationId">The address: for an organization, its premises, where a chain's places are told apart.</param>
/// <param name="ExcludeNameId">The name being edited, so it does not match itself.</param>
/// <param name="MaxResults">1 to 100; 25 when left out.</param>
/// <param name="Identifiers">For an organization, its identifiers, as on create (at most 10). Refused on a person.</param>
public sealed record FindNameMatchesRequest(
    string? NameType,
    string? LastOrBusinessName,
    string? FirstName = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? DateOfBirth = null,
    Guid? SexId = null,
    string? DriversLicenseNumber = null,
    Guid? DriversLicenseStateId = null,
    string? FbiNumber = null,
    string? SocialSecurityNumber = null,
    string? Phone = null,
    Guid? LocationId = null,
    Guid? ExcludeNameId = null,
    bool IsUnidentified = false,
    int? MaxResults = null,
    IReadOnlyList<OrganizationIdentifierInput>? Identifiers = null)
{
    public FindNameMatchesQuery ToQuery() => new(
        NameType ?? string.Empty, LastOrBusinessName ?? string.Empty, FirstName, DateOfBirth, SexId,
        DriversLicenseNumber, DriversLicenseStateId, FbiNumber, SocialSecurityNumber, Phone, LocationId,
        ExcludeNameId, IsUnidentified,
        MaxResults ?? FindNameMatchesQuery.DefaultMaxResults, Identifiers);

    /// <summary>Never prints the SSN, licence or FBI number, so the request is safe in a log or exception message.</summary>
    public override string ToString() => $"{nameof(FindNameMatchesRequest)} {{ NameType = {NameType} }}";
}

/// <summary>
/// The body of <c>POST /locations/search</c> and <c>POST /locations/export</c>: the Locations list's filters, sort and page. Every one
/// is optional. Those of <see cref="LocationListParameters"/> mean the same here; the others (roadmap 1.12) are taken in a body
/// only, so that a typed address or a point never travels in a URL.
/// </summary>
/// <param name="StateId">The state picklist item's id.</param>
/// <param name="Sort">One of <see cref="LocationListSortFields"/>: num, address, city, zip, place, or distance, which needs the point. The
/// default is distance with a point, and num without.</param>
/// <param name="Descending">The default is false for distance (nearest first), and true otherwise.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
/// <param name="Kind">Address, Intersection, NamedPlace, DescribedPlace or CoordinatesOnly.</param>
/// <param name="StreetNumberFrom">The lowest street number of a range. Either end may be left out.</param>
/// <param name="StreetNumberTo">The highest street number of a range.</param>
/// <param name="PlaceName">Part of any of the place's names; commonPlaceName is part of the first.</param>
/// <param name="CrossStreetContains">Intersections with this street as either of their two.</param>
/// <param name="NearLatitude">The point to look around, with nearLongitude and radiusMeters: all three or none.</param>
/// <param name="RadiusMeters">10 to 5,000.</param>
/// <param name="AreaLayerId">One of the agency's area layers (<c>GET /api/v1/area-layers</c>), with areaCode: the locations in that area today.</param>
/// <param name="AreaCode">The area's code, such as a beat's, in either case.</param>
public sealed record LocationSearchRequest(
    string? AddressContains = null,
    string? City = null,
    Guid? StateId = null,
    string? Zip = null,
    string? CommonPlaceName = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null,
    string? Kind = null,
    int? StreetNumberFrom = null,
    int? StreetNumberTo = null,
    string? PlaceName = null,
    string? CrossStreetContains = null,
    double? NearLatitude = null,
    double? NearLongitude = null,
    int? RadiusMeters = null,
    Guid? AreaLayerId = null,
    string? AreaCode = null)
{
    internal GetLocationsPageQuery ToQuery()
    {
        var hasPoint = NearLatitude is not null || NearLongitude is not null || RadiusMeters is not null;
        var sort = Sort ?? (hasPoint ? LocationListSortFields.Distance : LocationListSortFields.RecordNumber);
        return new(
            Blank(AddressContains), Blank(City), StateId, Blank(Zip), Blank(CommonPlaceName),
            sort, Descending ?? sort != LocationListSortFields.Distance,
            Page ?? 1, PageSize ?? ListPaging.DefaultPageSize,
            Blank(Kind), StreetNumberFrom, StreetNumberTo, Blank(PlaceName), Blank(CrossStreetContains), NearLatitude, NearLongitude, RadiusMeters,
            AreaLayerId, Blank(AreaCode));

        static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>Never prints what was typed or the point, so the request is safe in a log or exception message.</summary>
    public override string ToString() => nameof(LocationSearchRequest);
}

/// <summary>
/// An address for the Master Location Index, as on the Locations pages: the body of a create (a save's is
/// <see cref="UpdateLocationRequest"/>, the same fields and the version read). <see cref="StreetAddress"/> (the street
/// name) and <see cref="City"/> are required; the directions, street type, state and country are picklist item ids
/// (<c>GET /api/v1/picklists/{type}</c>).
/// </summary>
/// <param name="Address">The full address as one line, when it was captured that way.</param>
/// <param name="Coordinates">The point as text, "latitude, longitude", from a caller that does not send the two numbers, which decide where both
/// are sent. Text that is no point is a 422 <c>location.coordinates-unreadable</c>, or a 400 <c>validation</c> where the location needs a point.</param>
/// <param name="Kind">What the location is: Address, Intersection (two streets and a city, no number or unit), NamedPlace (a name, with a
/// city or coordinates), DescribedPlace (a description, with a city or coordinates) or CoordinatesOnly. Left out, it is an Address.</param>
/// <param name="CrossStreetName">An intersection's second street; the three beside it are its directions and type, as the street's are.</param>
/// <param name="UnitType">What <paramref name="AptSuite"/> numbers: APT, STE, UNIT, LOT, BLDG, FL, RM, SPC or TRLR.</param>
/// <param name="PlaceDescription">Where it is, in words, for a place with no address.</param>
/// <param name="PlaceNames">Every name the location is known by, in order, at most ten. The first is the common place name: leave
/// <paramref name="CommonPlaceName"/> out, or send the same name.</param>
/// <param name="PremiseTypeCode">What the premises are: a NIBRS location type code (data element 9).</param>
/// <param name="Floors">From 0 to 200.</param>
/// <param name="Latitude">The point in decimal degrees, with <paramref name="Longitude"/>: both or neither, kept to six decimals.</param>
/// <param name="CoordinateSource">Where the point came from: Geocoder, Gps, MapPin, Typed or Unspecified. Left out, it is Unspecified.</param>
/// <param name="CoordinateAccuracyMeters">How far off the point can be, in whole meters, as a GPS says it.</param>
/// <param name="GeocodeQuality">How close a geocoder's match was: Rooftop, Interpolated, Center or Approximate.</param>
/// <param name="CheckMatches">Send true when your user can be asked about a location that may be this one. Under the agency's LocationDuplicateOnCreate
/// a strong match is then a 409 <c>location.possible-duplicate</c> that lists the <c>matches</c>. Left out, the location is always created.</param>
/// <param name="ConfirmedDifferentFrom">With <paramref name="CheckMatches"/>: the ids of the matches the user said are other places.</param>
public sealed record LocationRequest(
    string? StreetAddress,
    string? City,
    string? StreetNumber = null,
    Guid? PreDirectionId = null,
    Guid? StreetTypeId = null,
    Guid? PostDirectionId = null,
    Guid? StateId = null,
    Guid? CountryId = null,
    string? Zip = null,
    string? AptSuite = null,
    string? Coordinates = null,
    string? CommonPlaceName = null,
    string? Comments = null,
    string? Address = null,
    string? Kind = null,
    Guid? CrossPreDirectionId = null,
    string? CrossStreetName = null,
    Guid? CrossStreetTypeId = null,
    Guid? CrossPostDirectionId = null,
    string? UnitType = null,
    string? County = null,
    string? PlaceDescription = null,
    IReadOnlyList<string>? PlaceNames = null,
    string? PremiseTypeCode = null,
    int? Floors = null,
    double? Latitude = null,
    double? Longitude = null,
    string? CoordinateSource = null,
    int? CoordinateAccuracyMeters = null,
    string? GeocodeQuality = null,
    bool? CheckMatches = null,
    IReadOnlyList<Guid>? ConfirmedDifferentFrom = null)
{
    public CreateLocationCommand ToCommand() => new(
        StreetAddress ?? string.Empty, City ?? string.Empty, StreetNumber,
        PreDirectionId, StreetTypeId, PostDirectionId,
        StateId, CountryId, Zip, AptSuite,
        Coordinates, CommonPlaceName, Comments, Address,
        Kind, CrossPreDirectionId, CrossStreetName, CrossStreetTypeId, CrossPostDirectionId,
        UnitType, County, PlaceDescription, PlaceNames, PremiseTypeCode, Floors,
        Latitude, Longitude, CoordinateSource, CoordinateAccuracyMeters, GeocodeQuality,
        CheckMatches ?? false, ConfirmedDifferentFrom);
}

/// <summary>
/// A save of a location, sent while holding its lock: the fields of <see cref="LocationRequest"/>, every one replaced
/// (a field left out is cleared), and the version the location was read with. Which fields that is depends on
/// <paramref name="Kind"/>.
/// </summary>
/// <param name="ExpectedVersion">The <c>version</c> the location was read with. A save over a newer version is a 409
/// <c>concurrency</c>. Required: left out, the save is a 400 <c>validation</c> naming <c>ExpectedVersion</c>.</param>
/// <param name="Kind">Sent, the location is saved whole: every field is replaced, the ones below included. Left out, only the fields
/// above are, the location's others stay as they are, and a location that is not a street address is refused (422
/// <c>location.kind-not-address</c>); a field below sent without it is a 400 <c>validation</c> naming <c>Kind</c>.</param>
/// <param name="Coordinates">With <paramref name="Kind"/>, not read: send the point as <paramref name="Latitude"/> and <paramref name="Longitude"/>.
/// It may be sent back as it was read, and a point given in it alone is a 400 <c>validation</c>. Without <paramref name="Kind"/> it is the point as
/// text, "latitude, longitude": sent back as it was read it changes nothing, blank it takes the point away, and new text that is no point is a
/// 422 <c>location.coordinates-unreadable</c>.</param>
/// <param name="CrossStreetName">An intersection's second street; the three beside it are its directions and type, as the street's are.</param>
/// <param name="UnitType">What <paramref name="AptSuite"/> numbers: APT, STE, UNIT, LOT, BLDG, FL, RM, SPC or TRLR.</param>
/// <param name="PlaceDescription">Where it is, in words, for a place with no address.</param>
/// <param name="PlaceNames">Every name the location is known by, in order, at most ten. The first is the common place name: leave
/// <paramref name="CommonPlaceName"/> out, or send the same name.</param>
/// <param name="PremiseTypeCode">What the premises are: a NIBRS location type code (data element 9).</param>
/// <param name="Floors">From 0 to 200.</param>
/// <param name="Latitude">The point in decimal degrees, with <paramref name="Longitude"/>: both or neither, kept to six decimals.</param>
/// <param name="CoordinateSource">Where the point came from: Geocoder, Gps, MapPin, Typed or Unspecified. Left out, the same point keeps its source
/// and another is Unspecified. Legacy, a point read from text recorded before the numbers, is only taken back for the same point.</param>
/// <param name="CoordinateAccuracyMeters">How far off the point can be, in whole meters, as a GPS says it.</param>
/// <param name="GeocodeQuality">How close a geocoder's match was: Rooftop, Interpolated, Center or Approximate.</param>
/// <param name="CheckMatches">As on create, for a save that changes the kind or the address, or gives a named place a new name. Any other save is
/// refused for no match.</param>
/// <param name="ConfirmedDifferentFrom">With <paramref name="CheckMatches"/>: the ids of the matches the user said are other places.</param>
/// <param name="DismissUnreadCoordinates">With <paramref name="Kind"/>: takes away the <c>coordinates</c> text of a location with
/// <c>coordinatesUnreadable</c>, when nobody can tell what point it was. Nothing where the save gives a point, which replaces the text.</param>
public sealed record UpdateLocationRequest(
    string? StreetAddress,
    string? City,
    string? StreetNumber = null,
    Guid? PreDirectionId = null,
    Guid? StreetTypeId = null,
    Guid? PostDirectionId = null,
    Guid? StateId = null,
    Guid? CountryId = null,
    string? Zip = null,
    string? AptSuite = null,
    string? Coordinates = null,
    string? CommonPlaceName = null,
    string? Comments = null,
    string? Address = null,
    Guid? ExpectedVersion = null,
    string? Kind = null,
    Guid? CrossPreDirectionId = null,
    string? CrossStreetName = null,
    Guid? CrossStreetTypeId = null,
    Guid? CrossPostDirectionId = null,
    string? UnitType = null,
    string? County = null,
    string? PlaceDescription = null,
    IReadOnlyList<string>? PlaceNames = null,
    string? PremiseTypeCode = null,
    int? Floors = null,
    double? Latitude = null,
    double? Longitude = null,
    string? CoordinateSource = null,
    int? CoordinateAccuracyMeters = null,
    string? GeocodeQuality = null,
    bool? CheckMatches = null,
    IReadOnlyList<Guid>? ConfirmedDifferentFrom = null,
    bool? DismissUnreadCoordinates = null)
{
    public UpdateLocationDetailsCommand ToCommand(Guid id) => new(
        id, StreetAddress ?? string.Empty, City ?? string.Empty, StreetNumber,
        PreDirectionId, StreetTypeId, PostDirectionId,
        StateId, CountryId, Zip, AptSuite,
        Coordinates, CommonPlaceName, Comments, Address, ExpectedVersion);

    /// <summary>The save of the whole location, for a body that says its <see cref="Kind"/>.</summary>
    public SaveLocationCommand ToSaveCommand(Guid id) => new(
        id, Kind, StreetAddress ?? string.Empty, City ?? string.Empty, StreetNumber,
        PreDirectionId, StreetTypeId, PostDirectionId,
        CrossPreDirectionId, CrossStreetName, CrossStreetTypeId, CrossPostDirectionId,
        UnitType, AptSuite, County, StateId, CountryId, Zip, Coordinates,
        PlaceDescription, CommonPlaceName, PlaceNames, PremiseTypeCode, Floors,
        Comments, Address, ExpectedVersion,
        Latitude, Longitude, CoordinateSource, CoordinateAccuracyMeters, GeocodeQuality,
        CheckMatches ?? false, ConfirmedDifferentFrom, DismissUnreadCoordinates ?? false);

    /// <summary>
    /// A field only <see cref="ToSaveCommand"/> carries was sent: without <see cref="Kind"/> the save would drop it and answer as if
    /// it had been kept.
    /// </summary>
    public bool HasFieldsOfAWholeSave() =>
        CrossPreDirectionId is not null || CrossStreetName is not null || CrossStreetTypeId is not null || CrossPostDirectionId is not null
        || UnitType is not null || County is not null || PlaceDescription is not null || PlaceNames is not null
        || PremiseTypeCode is not null || Floors is not null
        || Latitude is not null || Longitude is not null || CoordinateSource is not null || CoordinateAccuracyMeters is not null || GeocodeQuality is not null
        || CheckMatches is true || ConfirmedDifferentFrom is not null || DismissUnreadCoordinates is true;
}

/// <summary>
/// The reason a change needs: voiding or reopening an incident, taking over another user's lock. The rules for it
/// (required, its length) are the command's validator's.
/// </summary>
public sealed record ReasonRequest(string? Reason);

/// <summary>
/// Correcting an incident's number (the owner's ruling of 14 December 2026): the corrected number and why. The rules for
/// both (the number one NIBRS can report, the reason required) are the command's validator's.
/// </summary>
public sealed record CorrectIncidentNumberRequest(string? IncidentNumber, string? Reason);

/// <summary>
/// Taking over another user's lock (issue #127): the reason, and the holder the client was shown (1.25 PR 7). With
/// <c>expectedHolderUserId</c>, a takeover is refused as a 409 <c>record.lock.takeover.conflict</c> when someone else
/// holds the lock by then, so it never takes the lock from a user the client did not show. Left out, it is not checked.
/// </summary>
public sealed record TakeOverRequest(string? Reason, Guid? ExpectedHolderUserId = null);

/// <summary>Submitting a report for review (roadmap 1.1). approveNow: approve it in the same action, where the agency allows self-approval.</summary>
public sealed record SubmitForReviewRequest(bool? ApproveNow);

/// <summary>
/// A decision on, or the withdrawal of, the pending submission <c>reviewId</c> (roadmap 1.1): the id the client read,
/// so a resubmission it never saw is refused (<c>incident.review.stale</c>). The note goes with an approval only.
/// </summary>
public sealed record ReviewDecisionRequest(Guid? ReviewId, string? Note);

/// <summary>Returning the pending submission <c>reviewId</c> with the comments its authors must address (roadmap 1.1).</summary>
public sealed record ReturnReviewRequest(Guid? ReviewId, string? Comments);

/// <summary>
/// Taking an approved report for editing (roadmap 1.1 PR 3): why it is being changed. Recorded on the report and in the
/// audit trail; at most 500 characters.
/// </summary>
public sealed record StartAmendmentRequest(string? Reason);

/// <summary>
/// A decision on, or the withdrawal of, the pending request to reopen a closed incident report (roadmap 1.1 PR 8):
/// <c>requestId</c> is the one the client read, so a request it never saw is refused
/// (<c>incident.reopen-request.stale</c>). The reason goes with a decline only, where it is required.
/// </summary>
public sealed record ReopenRequestDecisionRequest(Guid? RequestId, string? Reason);

/// <summary>
/// Sent with a 409 when the caller's own lock was taken over (issue #127): who took it, when, and the reason they gave, as the
/// caller may read it (<c>GetLockTakeoverNoticeQuery</c>). Changes the caller made since their last save were not saved.
/// </summary>
public sealed record LockTakenOverResponse(Guid UserId, string? DisplayName, DateTimeOffset TakenAt, string Reason);

/// <summary>
/// A record's lock as it stands (<c>GET /{id}/lock</c>, 1.25 PR 7), read without taking or changing it: whether a live
/// lock is held and by whom (<c>lockedBy</c>, named as the lock refusal names them), whether the caller may take it
/// over now (<c>canTakeOver</c>, the takeover's own checks; false for a free lock or the caller's own), and, when the
/// caller's own lock was taken over and they have not locked the record since, who took it (<c>takenOver</c>). The same
/// answers the lock refusal's 409 gives, so a screen can offer a takeover, or explain a lost lock, as soon as it opens.
/// </summary>
public sealed record RecordLockResponse(bool IsLocked, LockHolderResponse? LockedBy, bool CanTakeOver, LockTakenOverResponse? TakenOver);

/// <summary>
/// The incident form as it stands, checked for a report of the same call before or while it is written (roadmap 2.7):
/// the same CFS number, or the same location within the agency's <c>IncidentDuplicateWindowMinutes</c> of
/// <see cref="OccurredOn"/>. Every field is optional; nothing is saved.
/// </summary>
/// <param name="OccurredOn">When the incident occurred, with its UTC offset (ISO 8601).</param>
/// <param name="ExcludeIncidentId">The incident being edited, so it does not match itself.</param>
public sealed record PossibleDuplicateIncidentsRequest(
    string? CfsNumber = null,
    Guid? LocationId = null,
    DateTimeOffset? OccurredOn = null,
    Guid? ExcludeIncidentId = null)
{
    public FindPossibleDuplicateIncidentsQuery ToQuery() => new(CfsNumber, LocationId, OccurredOn?.UtcDateTime, ExcludeIncidentId);
}

/// <summary>
/// A save of a narrative's title and text, sent while holding its lock. Like the page's Save it replaces both: the
/// title is required, and text left out is cleared.
/// </summary>
/// <param name="ExpectedVersion">The <c>version</c> the narrative was read with. A save over a newer version is a 409
/// <c>concurrency</c>. Required: left out, the save is a 400 <c>validation</c> naming <c>ExpectedVersion</c>.</param>
/// <param name="KindId">What kind of narrative it is: an active item of the agency's Narrative Kind list, the one it has
/// already, or null for none. Read only where <paramref name="ChangeKind"/> is true.</param>
/// <param name="ChangeKind">True for a save that also sets the kind to <paramref name="KindId"/>. Left out, the kind stays
/// as it is, so a client that does not know kinds never clears one.</param>
public sealed record UpdateNarrativeRequest(
    string? Title, string? Content, Guid? ExpectedVersion = null, Guid? KindId = null, bool ChangeKind = false);

/// <summary>
/// The form an attachment upload sends (roadmap 1.8, D19), described for the OpenAPI document and the client types: the
/// route reads the body itself as it arrives (<c>AttachmentUploadReader</c>), never binding this. One <c>file</c> part and the
/// text parts below, in any order; the rules for each are the upload command's validator's.
/// </summary>
public sealed class AttachmentUploadForm
{
    /// <summary>The file. What it is, is decided by its bytes, never its name or declared type.</summary>
    public required IFormFile File { get; init; }

    /// <summary>An active code of the agency's AttachmentType picklist; required unless its AttachmentTypeRequired is Off.</summary>
    public string? TypeCode { get; init; }

    /// <summary>1 to 120 characters on one line.</summary>
    public required string Title { get; init; }

    /// <summary>Up to 2,000 characters; it may break lines.</summary>
    public string? Description { get; init; }

    /// <summary>When the photo was taken or the paper made: an instant with its offset (2026-12-01T14:30:00-06:00), not in the future.</summary>
    public DateTimeOffset? TakenAt { get; init; }
}

/// <summary>
/// A change to an attachment's details (roadmap 1.8, D7): its type, title, description and when it was taken, never the file.
/// Like a save it replaces all four: the title is required (and the type, unless the agency's <c>AttachmentTypeRequired</c> is
/// Off), and a description or taken-at left out is cleared. The rules are the command's validator's.
/// </summary>
/// <param name="TakenAt">When the photo was taken or the paper made, an instant with its offset; not in the future.</param>
/// <param name="ExpectedVersion">The <c>version</c> the attachment was read with. A change over a newer version is a 409
/// <c>concurrency</c>. Required: left out, the change is a 400 <c>validation</c> naming <c>ExpectedVersion</c>.</param>
public sealed record UpdateAttachmentRequest(
    string? TypeCode, string? Title, string? Description, DateTimeOffset? TakenAt = null, long? ExpectedVersion = null)
{
    public Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails.UpdateAttachmentDetailsCommand ToCommand(Guid id) => new(
        id, TypeCode, Title ?? string.Empty, Description, TakenAt?.UtcDateTime, ExpectedVersion ?? 0);
}

/// <summary>Whether a picklist must be filled in on the record pages that use it. A picklist with no setting is not required.</summary>
public sealed record PicklistSettingResponse(string PicklistType, bool IsRequired);

/// <summary>
/// Reads a date-only field (<c>1990-05-01</c>) as that calendar date, whatever time or zone follows it: a client that sends back
/// the <c>1990-05-01T00:00:00</c> it read, or adds a zone, gets the same date, never one shifted by an offset.
/// </summary>
public sealed class CalendarDateJsonConverter : JsonConverter<DateTime?>
{
    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        var text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        if (text is { Length: >= 10 }
            && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date)
            // What follows the date must be a time (and zone), not any text after a "T".
            && (text.Length == 10
                || (text[10] == 'T' && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))))
        {
            return date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        }

        throw new JsonException("Expected a date such as 1990-05-01.");
    }

    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
    {
        if (value is { } date)
            writer.WriteStringValue(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        else
            writer.WriteNullValue();
    }
}

/// <summary>
/// The new value of the setting named in the route, and whether it is locked against the agency's roles and people (roadmap
/// 3.11, D20), for a setting one of them may hold: a missing <c>locked</c> leaves the lock as it is.
/// <c>confirmRestrictedAccess</c> answers a 422 <c>confirmation-required</c> (roadmap 1.3R, R10); left out, it is false.
/// </summary>
public sealed record SetSettingRequest(string? Value, bool? Locked = null, bool ConfirmRestrictedAccess = false)
{
    public SetAgencyConfigurationCommand ToCommand(string key) => new(key, Value!, Locked, ConfirmRestrictedAccess);
}

/// <summary>
/// Body of <c>PUT /api/v1/region/settings/{key}</c> (roadmap 3.11): the region's value and whether it is locked. Both are
/// asked for: a missing <c>locked</c> is refused, never taken as unlocked.
/// </summary>
public sealed record SetRegionSettingRequest(string? Value, bool? Locked)
{
    public SetRegionSettingCommand ToCommand(string key) => new(key, Value!, Locked);
}

/// <summary>Body of <c>POST /api/v1/region/settings/{key}/preview</c>: the change to preview, or neither for a reset.</summary>
public sealed record PreviewRegionSettingRequest(string? Value, bool? Locked)
{
    public PreviewRegionSettingQuery ToQuery(string key) => new(key, Value, Locked);
}

/// <summary>One item of a region's picklist as a request sends it; its place is its position in the list.</summary>
public sealed record RegionPicklistItemRequest(string? Value, string? Label, bool? IsActive)
{
    /// <summary>A missing <c>isActive</c> is a switched-on item: the list is sent whole, and a new item is one to offer.</summary>
    internal RegionPicklistEntry ToEntry() => new(Value ?? string.Empty, Label ?? string.Empty, IsActive ?? true);
}

/// <summary>
/// Body of <c>PUT /api/v1/region/picklists/{type}</c> (roadmap 3.11, D31): the whole list in order, whether it is locked,
/// which is asked for and never assumed, and the edition the list was read at.
/// </summary>
public sealed record PublishRegionPicklistRequest(IReadOnlyList<RegionPicklistItemRequest>? Items, bool? Locked, int? Edition)
{
    public PublishRegionPicklistCommand ToCommand(string type) => new(type, Entries(Items) ?? [], Locked, Edition);

    internal static IReadOnlyList<RegionPicklistEntry>? Entries(IReadOnlyList<RegionPicklistItemRequest>? items) =>
        items is null ? null : [.. items.Select(i => i?.ToEntry() ?? new RegionPicklistEntry(string.Empty, string.Empty, true))];
}

/// <summary>Body of <c>POST /api/v1/region/picklists/{type}/preview</c>: the list to preview, or no items for withdrawing it.</summary>
public sealed record PreviewRegionPicklistRequest(IReadOnlyList<RegionPicklistItemRequest>? Items, bool? Locked)
{
    public PreviewRegionPicklistQuery ToQuery(string type) => new(type, PublishRegionPicklistRequest.Entries(Items), Locked);
}

/// <summary>
/// Body of <c>PUT /api/v1/modules/{key}</c>. <paramref name="ExpectedVersion"/> is the version the list returned;
/// <paramref name="ConfirmRestrictedAccess"/> answers a 422 <c>confirmation-required</c> (roadmap 1.3R, R10).
/// </summary>
public sealed record SetAgencyModuleRequest(bool Enabled, long ExpectedVersion, bool ConfirmRestrictedAccess = false);

/// <summary>The module's version after the change, for the next change.</summary>
public sealed record SetAgencyModuleResponse(string Key, long Version);

/// <summary>Body of <c>POST /api/v1/evidence-locations</c> (roadmap 1.11, D10). A missing <c>isTemporary</c> is false.</summary>
public sealed record CreateEvidenceLocationRequest(
    string? Code, string? Name, Modules.Records.Domain.Entities.Evidence.EvidenceLocationKind? Kind, bool? IsTemporary, string? Address,
    int? SortOrder, Guid? ParentId);

/// <summary>
/// Body of <c>PUT /api/v1/evidence-locations/{id}</c>: every field but the parent (a move is its own route), and the version the
/// list returned. <c>kind</c>, <c>isTemporary</c> and <c>sortOrder</c> are required, so a partial body never clears a drop locker's flag.
/// </summary>
public sealed record UpdateEvidenceLocationRequest(
    string? Code, string? Name, Modules.Records.Domain.Entities.Evidence.EvidenceLocationKind? Kind, bool? IsTemporary, string? Address,
    int? SortOrder, long ExpectedVersion);

/// <summary>Body of <c>POST /api/v1/evidence-locations/{id}/move</c>: the new parent (null: the top) and the version the list returned.</summary>
public sealed record MoveEvidenceLocationRequest(Guid? ParentId, long ExpectedVersion);

/// <summary>
/// Query string of <c>GET /api/v1/evidence</c> (roadmap 1.11): every filter optional; <c>sort</c> is <c>tag</c>, <c>intake</c> (the
/// default, newest first) or <c>due</c>. It is the optional body of <c>POST /api/v1/evidence/export</c> too, which reads every page.
/// </summary>
public sealed record EvidenceListParameters(
    Modules.Records.Domain.Entities.Evidence.EvidenceStatus? Status = null,
    Guid? LocationId = null,
    Modules.Records.Domain.Entities.Evidence.EvidenceCustodyReason? CustodyReason = null,
    string? RetentionClass = null,
    bool? HeldByMe = null,
    bool? Overdue = null,
    bool? OnHold = null,
    bool? Eligible = null,
    string? OwnerType = null,
    Guid? OwnerId = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null)
{
    public Modules.Records.Application.Evidence.Items.GetEvidenceItemsPageQuery ToQuery() => new(
        Status, LocationId, CustodyReason, string.IsNullOrWhiteSpace(RetentionClass) ? null : RetentionClass.Trim(), HeldByMe ?? false,
        Overdue ?? false, OnHold ?? false, Eligible ?? false, string.IsNullOrWhiteSpace(OwnerType) ? null : OwnerType.Trim(), OwnerId,
        string.IsNullOrWhiteSpace(Sort) ? Modules.Records.Application.Evidence.Items.EvidenceListSortFields.Intake : Sort.Trim(),
        Descending ?? true, Page ?? 1, PageSize ?? ListPaging.DefaultPageSize);
}

/// <summary>
/// Body of <c>POST /api/v1/evidence</c>, intake (roadmap 1.11, D1 to D5): the report (<c>ownerType</c>, Incident when left out,
/// Arrest or Citation; <c>ownerId</c>) and its property entry (<c>entryId</c>), why it is held and its category, the values, into a
/// drop locker (<c>dropOffLocationId</c>) or to a custodian (<c>custodianUserId</c>), the witness where the class needs one, the
/// Texas fields where the state records them, the tag on a pre-numbered bag, when it happened (<c>occurredAt</c>, with its offset;
/// now when left out) with the reason for a late entry, and the notes.
/// </summary>
public sealed record TakeEvidenceInRequest(
    string? OwnerType,
    Guid OwnerId,
    Guid EntryId,
    Modules.Records.Domain.Entities.Evidence.EvidenceCustodyReason? CustodyReason,
    string? CategoryCode,
    Modules.Records.Application.Evidence.Items.EvidenceValuesInput? Values,
    Guid? DropOffLocationId = null,
    Guid? CustodianUserId = null,
    Guid? WitnessUserId = null,
    Modules.Records.Domain.Entities.Evidence.EvidenceSeizureBasis? SeizureBasis = null,
    bool? IsFromPawnshop = null,
    string? PrePrintedTag = null,
    DateTimeOffset? OccurredAt = null,
    string? Reason = null,
    string? Notes = null);

/// <summary>
/// Body of <c>POST /api/v1/evidence/custody-events</c>: one custody act (<c>kind</c>) on up to 200 items by id or tag, all or
/// nothing (D9), with the fields that act takes (see the route's description).
/// </summary>
public sealed record RecordCustodyEventsRequest(
    Modules.Records.Domain.Entities.Evidence.EvidenceCustodyKind? Kind,
    IReadOnlyList<Guid>? ItemIds = null,
    IReadOnlyList<string>? Tags = null,
    Guid? LocationId = null,
    Guid? UserId = null,
    Modules.Records.Application.Evidence.Items.EvidenceOutsidePartyInput? Party = null,
    string? PurposeCode = null,
    DateOnly? DueOn = null,
    string? ExternalReference = null,
    bool? SealIntact = null,
    Modules.Records.Application.Evidence.Items.EvidenceValuesInput? Values = null,
    Guid? WitnessUserId = null,
    DateTimeOffset? OccurredAt = null,
    string? Reason = null);

/// <summary>Body of <c>POST /api/v1/evidence/labels</c>: the items to label, by id, tag or both.</summary>
public sealed record PrintEvidenceLabelsRequest(IReadOnlyList<Guid>? ItemIds = null, IReadOnlyList<string>? Tags = null);

/// <summary>Body of <c>POST /api/v1/evidence-locations/labels</c>: the storage locations to label.</summary>
public sealed record PrintEvidenceLocationLabelsRequest(IReadOnlyList<Guid>? LocationIds = null);

/// <summary>Body of <c>POST /api/v1/evidence/receipts</c>: each item handed over and its checkout or hand-over event.</summary>
public sealed record PrintEvidenceReceiptRequest(
    IReadOnlyList<Modules.Records.Application.Evidence.Prints.EvidenceHandOffInput>? HandOffs = null);

/// <summary>Optional body of <c>POST /api/v1/evidence/{id}/print</c>: who the copy is for, printed on it and logged.</summary>
public sealed record PrintEvidenceChainRequest(string? Recipient = null);

/// <summary>
/// Optional body of <c>POST /api/v1/evidence-dispositions/{id}/print</c> and <c>POST /api/v1/evidence-inventories/{id}/print</c>: who the
/// copy is for, printed on it and logged.
/// </summary>
public sealed record PrintEvidencePaperRequest(string? Recipient = null);

/// <summary>Body of <c>POST /api/v1/evidence/confirmations</c>: the item and the act waiting for you (a hand-off to receive, an act to witness).</summary>
public sealed record ConfirmEvidenceActRequest(Guid ItemId, Guid EventId, DateTimeOffset? OccurredAt = null, string? Reason = null);

/// <summary>Body of <c>POST /api/v1/evidence/{id}/custody-events/{eventId}/correction</c>: why, and where the item really came from and went to.</summary>
public sealed record CorrectCustodyEventRequest(
    string? Reason,
    Modules.Records.Application.Evidence.Items.EvidenceEndpointInput? From = null,
    Modules.Records.Application.Evidence.Items.EvidenceEndpointInput? To = null,
    DateTimeOffset? OccurredAt = null);

/// <summary>
/// Body of <c>POST /api/v1/evidence/{id}/reclassification</c>: the new custody reason, category, class (the category's when left out),
/// seizure basis and pawnshop flag, the item's values as the new class records them, and why.
/// </summary>
public sealed record RequestReclassificationRequest(
    Modules.Records.Domain.Entities.Evidence.EvidenceCustodyReason? CustodyReason,
    string? CategoryCode,
    string? Reason,
    string? RetentionClass = null,
    Modules.Records.Domain.Entities.Evidence.EvidenceSeizureBasis? SeizureBasis = null,
    bool? IsFromPawnshop = null,
    Modules.Records.Application.Evidence.Items.EvidenceValuesInput? Values = null,
    DateTimeOffset? OccurredAt = null);

/// <summary>Body of <c>POST /api/v1/evidence/{id}/reclassification/confirm</c>: the request answered, confirmed or declined (with the reason).</summary>
public sealed record ConfirmReclassificationRequest(Guid RequestEventId, bool? Confirm, string? Reason = null, DateTimeOffset? OccurredAt = null);

/// <summary>Body of <c>PUT /api/v1/evidence/{id}/notes</c>: the notes (none clears them) and the version the item was read at.</summary>
public sealed record UpdateEvidenceNotesRequest(string? Notes, long ExpectedVersion);

/// <summary>
/// Query string of <c>GET /api/v1/evidence-inventories</c> (roadmap 1.11, D19): every filter optional; <c>sort</c> is <c>opened</c>
/// (the default, newest first) or <c>number</c>.
/// </summary>
public sealed record EvidenceInventoryListParameters(
    Modules.Records.Domain.Entities.Evidence.EvidenceInventoryStatus? Status = null,
    Modules.Records.Domain.Entities.Evidence.EvidenceInventoryKind? Kind = null,
    Guid? LocationId = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null)
{
    public Modules.Records.Application.Evidence.Inventories.GetEvidenceInventoriesPageQuery ToQuery() => new(
        Status, Kind, LocationId,
        string.IsNullOrWhiteSpace(Sort) ? Modules.Records.Application.Evidence.Inventories.EvidenceInventorySortFields.Opened : Sort.Trim(),
        Descending ?? true, Page ?? 1, PageSize ?? ListPaging.DefaultPageSize);
}

/// <summary>
/// Body of <c>POST /api/v1/evidence-inventories</c> (roadmap 1.11, D19): an inventory or an audit, the location counted with those
/// beneath it, who conducts it (you, when left out) and the second person present, if any.
/// </summary>
public sealed record OpenEvidenceInventoryRequest(
    Modules.Records.Domain.Entities.Evidence.EvidenceInventoryKind? Kind, Guid LocationId, Guid? ConductorUserId = null, Guid? WitnessUserId = null);

/// <summary>Body of <c>POST /api/v1/evidence-inventories/{id}/scans</c>: the counted location stood in, and up to 200 tags scanned there.</summary>
public sealed record RecordInventoryScansRequest(Guid LocationId, IReadOnlyList<string>? Tags);

/// <summary>Body of <c>POST /api/v1/evidence-inventories/{id}/cancel</c>: why.</summary>
public sealed record CancelEvidenceInventoryRequest(string? Reason);

/// <summary>
/// Body of <c>POST /api/v1/evidence/{id}/holds</c> (roadmap 1.11, D11): why the item is held, the court and its order's number for a
/// court's order to keep it, and a note.
/// </summary>
public sealed record PlaceEvidenceHoldRequest(
    Modules.Records.Domain.Evidence.EvidenceHoldReason? Reason, string? Court = null, string? OrderNumber = null, string? Note = null);

/// <summary>Body of <c>POST /api/v1/evidence-holds</c>: the report every item of which is held, and the hold as on one item.</summary>
public sealed record PlaceReportEvidenceHoldRequest(
    string? OwnerType, Guid OwnerId, Modules.Records.Domain.Evidence.EvidenceHoldReason? Reason, string? Court = null,
    string? OrderNumber = null, string? Note = null);

/// <summary>Body of <c>POST /api/v1/evidence-holds/{id}/lift</c>: why, and the releasing order's court and number for one a court ordered.</summary>
public sealed record LiftEvidenceHoldRequest(string? Reason, string? Court = null, string? OrderNumber = null);

/// <summary>
/// Body of <c>POST /api/v1/evidence-hold-releases</c>: the report, whether its voiding (<c>VoidedReport</c>, with the reason) or its
/// prosecution (<c>ProsecutionConcluded</c>, with the court or prosecutor's office, the reference and the day) stops holding its evidence.
/// </summary>
public sealed record ReleaseEvidenceHoldRequest(
    Modules.Records.Domain.Entities.Evidence.EvidenceHoldReleaseKind? Kind, string? OwnerType, Guid OwnerId, string? Reason = null,
    string? Court = null, string? Reference = null, DateOnly? ProsecutionConcludedOn = null);

/// <summary>
/// Query string of <c>GET /api/v1/evidence-dispositions</c> (roadmap 1.11, D14): every filter optional; <c>sort</c> is <c>requested</c>
/// (the default, newest first) or <c>number</c>.
/// </summary>
public sealed record EvidenceDispositionListParameters(
    Modules.Records.Domain.Entities.Evidence.EvidenceDispositionStatus? Status = null,
    Modules.Records.Domain.Evidence.EvidenceDispositionKind? Kind = null,
    Guid? ItemId = null,
    bool? AwaitingMySignOff = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null)
{
    public Modules.Records.Application.Evidence.Dispositions.GetEvidenceDispositionsPageQuery ToQuery() => new(
        Status, Kind, ItemId, AwaitingMySignOff ?? false,
        string.IsNullOrWhiteSpace(Sort) ? Modules.Records.Application.Evidence.Dispositions.EvidenceDispositionSortFields.Requested : Sort.Trim(),
        Descending ?? true, Page ?? 1, PageSize ?? ListPaging.DefaultPageSize);
}

/// <summary>
/// What a disposition request asks for besides its kind (roadmap 1.11, D14): why, who receives the items, how they are destroyed, when a
/// kept item is reviewed again, whom a return gives the items back to (D17), and the court's order that is the basis, with the condition it sets
/// a return; and, in a state whose law asks for more, <paramref name="State"/>.
/// </summary>
public sealed record EvidenceDispositionTermsRequest(
    string? Reason,
    string? PartyCode = null,
    string? PartyReference = null,
    string? DestructionMethodCode = null,
    DateOnly? ReviewOn = null,
    Guid? CourtOrderId = null,
    bool? OrderDirectsDisposition = null,
    string? OrderCourt = null,
    string? OrderNumber = null,
    Modules.Records.Domain.Evidence.EvidenceStateTerms? State = null,
    Guid? RecipientNameId = null,
    string? OrderCondition = null)
{
    public Modules.Records.Domain.Entities.Evidence.EvidenceDispositionTerms ToTerms() => new(
        Reason ?? "", PartyCode, PartyReference, DestructionMethodCode, ReviewOn, CourtOrderId, OrderDirectsDisposition ?? false, OrderCourt, OrderNumber, State,
        RecipientNameId, OrderCondition);
}

/// <summary>Body of <c>POST /api/v1/evidence-dispositions</c>: the kind, its terms, and up to 500 items by id, by tag or both.</summary>
public sealed record RequestEvidenceDispositionRequest(
    Modules.Records.Domain.Evidence.EvidenceDispositionKind? Kind, EvidenceDispositionTermsRequest? Terms,
    IReadOnlyList<Guid>? ItemIds = null, IReadOnlyList<string>? Tags = null);

/// <summary>
/// Body of <c>PUT /api/v1/evidence-dispositions/{id}</c>: every term, the version of them that was read, and any items to add.
/// </summary>
public sealed record ChangeEvidenceDispositionRequest(
    int TermsVersion, EvidenceDispositionTermsRequest? Terms, IReadOnlyList<Guid>? AddItemIds = null, IReadOnlyList<string>? AddTags = null);

/// <summary>Body of <c>POST /api/v1/evidence-dispositions/{id}/items/remove</c>: the items taken off the request.</summary>
public sealed record RemoveEvidenceDispositionItemsRequest(IReadOnlyList<Guid>? ItemIds);

/// <summary>
/// Body of <c>POST /api/v1/evidence-dispositions/{id}/sign-offs</c> (roadmap 1.11, D15): <c>CaseOfficer</c>, your own sign-off of the items,
/// or <c>Prosecutor</c>, the prosecutor's by the document they sent, with who signed, their office, the day and the document, and whether it says
/// what the state's law asks of it.
/// </summary>
public sealed record SignOffEvidenceDispositionRequest(
    Modules.Records.Domain.Evidence.EvidenceSignOffKind? Kind,
    int TermsVersion,
    IReadOnlyList<Guid>? ItemIds,
    string? ProsecutorName = null,
    string? ProsecutorOffice = null,
    DateOnly? SignedOn = null,
    string? DocumentReference = null,
    bool? AttestsGround = null);

/// <summary>Body of <c>POST /api/v1/evidence-dispositions/{id}/decisions</c>: approve or deny the items; a denial says why.</summary>
public sealed record DecideEvidenceDispositionRequest(int TermsVersion, bool? Approve, IReadOnlyList<Guid>? ItemIds, string? Note = null);

/// <summary>
/// Body of <c>POST /api/v1/evidence-dispositions/{id}/carry-out</c> (roadmap 1.11, D14 to D16): the approved items; for a destruction the
/// witness, for items that go to an outside party who took them, and for a return the kind of identification that was shown and who took it,
/// where that was not the recipient; when it was done, if not now, and then why it is recorded late; and what whoever does it has to confirm.
/// </summary>
public sealed record CarryOutEvidenceDispositionRequest(
    int TermsVersion,
    IReadOnlyList<Guid>? ItemIds,
    Guid? WitnessUserId = null,
    EvidencePartyReceiptRequest? Receipt = null,
    DateTimeOffset? OccurredAt = null,
    string? Reason = null,
    IReadOnlyList<Modules.Records.Domain.Evidence.EvidenceAttestation>? Attestations = null,
    Modules.Records.Domain.Evidence.EvidenceIdentification? Identification = null);

/// <summary>Who took an item for the outside party: their name and staff or badge number, never a government identity document's, and the party's reference.</summary>
public sealed record EvidencePartyReceiptRequest(string? PersonName, string? PersonNumber = null, string? Reference = null)
{
    public Modules.Records.Domain.Evidence.EvidencePartyReceipt ToReceipt() => new(PersonName, PersonNumber, Reference);
}

/// <summary>Body of <c>POST /api/v1/evidence-dispositions/{id}/cancel</c>: why.</summary>
public sealed record CancelEvidenceDispositionRequest(string? Reason);

/// <summary>
/// Body of <c>POST /api/v1/incidents/{id}/digital-evidence</c> (roadmap 1.11, D22): the system that holds the recording and what it
/// shows (values of the agency's <c>DigitalEvidenceSystem</c> and <c>DigitalEvidenceCategory</c> picklists), the system's id for it,
/// when it was captured (<c>capturedAt</c>, with its offset) and, for an exported copy, its SHA-256. There is no field for an address.
/// </summary>
public sealed record AddDigitalEvidenceRequest(
    string? SystemCode, string? ExternalId, string? CategoryCode, DateTimeOffset? CapturedAt, string? Sha256 = null);

/// <summary>Body of <c>POST /api/v1/incidents/{id}/digital-evidence/{referenceId}/withdraw</c>: why, 5 to 500 characters.</summary>
public sealed record WithdrawDigitalEvidenceRequest(string? Reason);

/// <summary>Body of <c>POST /api/v1/units</c>.</summary>
public sealed record CreateOrgUnitRequest(
    string? Name, string? Code, Modules.Records.Domain.Entities.Organization.OrgUnitKind? Kind, string? TypeLabel, Guid? ParentId);

/// <summary>
/// Body of <c>PUT /api/v1/units/{id}</c>: every field, and the version the list returned. <c>confirmRestrictedAccess</c> answers
/// a 422 <c>confirmation-required</c> to a move (roadmap 1.3R, R10).
/// </summary>
public sealed record UpdateOrgUnitRequest(
    string? Name, string? Code, Modules.Records.Domain.Entities.Organization.OrgUnitKind? Kind, string? TypeLabel, Guid? ParentId, long ExpectedVersion,
    bool ConfirmRestrictedAccess = false);

/// <summary>
/// Body of <c>POST /api/v1/shifts</c>: agency-local times of day, <c>HH:mm</c> or <c>HH:mm:ss</c> (a time that is not one,
/// such as <c>25:00</c>, is a 400 on its field).
/// </summary>
public sealed record ShiftRequest(string? Name, string? StartsAt, string? EndsAt);

/// <summary>Body of <c>PUT /api/v1/shifts/{id}</c>.</summary>
public sealed record UpdateShiftRequest(string? Name, string? StartsAt, string? EndsAt, long ExpectedVersion);

/// <summary>Body of <c>PUT /api/v1/personnel/{userId}/badge</c>: a user's badge or ID number in the agency; null or blank clears it.</summary>
public sealed record SetBadgeNumberRequest(string? BadgeNumber);

/// <summary>
/// Body of <c>POST /api/v1/personnel/{userId}/assignments</c>: agency-local dates; <c>endsOn</c> is the last day.
/// <c>confirmRestrictedAccess</c> answers a 422 <c>confirmation-required</c> (roadmap 1.3R, R10).
/// </summary>
public sealed record AssignUserRequest(
    Guid UnitId,
    Modules.Records.Domain.Entities.Organization.AssignmentPosition? Position,
    Modules.Records.Domain.Entities.Organization.AssignmentKind? Kind,
    Guid? ShiftId,
    DateOnly? StartsOn,
    DateOnly? EndsOn,
    bool ConfirmRestrictedAccess = false);

/// <summary>
/// Body of <c>POST /api/v1/assignments/{id}/end</c>: the last day, and the version the assignments were read with. <c>confirmRestrictedAccess</c> answers a 422 <c>confirmation-required</c>, which
/// only a later last day can meet (roadmap 1.3R, R10).
/// </summary>
public sealed record EndAssignmentRequest(DateOnly? EndsOn, long ExpectedVersion, bool ConfirmRestrictedAccess = false);

/// <summary>
/// Body of <c>PUT /api/v1/modules/{key}/units</c>. <c>confirmRestrictedAccess</c> answers a 422 <c>confirmation-required</c> (roadmap
/// 1.3R, R10).
/// </summary>
public sealed record SetModuleUnitsRequest(
    bool? Limited, IReadOnlyList<Guid>? UnitIds, long ExpectedVersion, bool ConfirmRestrictedAccess = false);

/// <summary>The unit to move a record to (roadmap 1.3).</summary>
public sealed record SetOwningUnitRequest(Guid UnitId);

/// <summary>The id of a record just created.</summary>
public sealed record CreatedIdResponse(Guid Id);

/// <summary>A record's version after a change, for the next change.</summary>
public sealed record VersionResponse(long Version);

/// <summary>How many records a seeding step created.</summary>
public sealed record SeededResponse(int Created);


/// <summary>
/// Reads a time as the arrest and citation screens enter it: the time on the clock (<c>2026-11-26T14:30:00</c>, with or
/// without seconds, or a date alone), read in the zone named beside it (<c>entryTimeZoneId</c>, else the agency's).
/// A value with an offset or <c>Z</c> is refused: the commands take the time on the clock, not an instant, and the
/// JSON reader would otherwise move it into the server's own zone. Written the same way, as the record keeps it.
/// </summary>
public sealed class WallClockDateTimeJsonConverter : JsonConverter<DateTime>
{
    /// <summary>The shape accepted, which the OpenAPI document publishes as the field's pattern.</summary>
    public const string Pattern = @"^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?)?$";

    private static readonly Regex Shape = new(Pattern, RegexOptions.CultureInvariant);

    private static readonly string[] Formats =
        ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", "yyyy-MM-dd"];

    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String
            && reader.GetString() is { } text && Shape.IsMatch(text)
            && DateTime.TryParseExact(text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            return DateTime.SpecifyKind(value, DateTimeKind.Unspecified);

        throw new JsonException("Expected the time on the clock, such as 2026-11-26T14:30:00, with no offset or Z; name its zone in entryTimeZoneId.");
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
}

/// <summary>
/// A new arrest, as the Arrest create page sends it. <c>arrestedAt</c> is the time on the clock in
/// <c>entryTimeZoneId</c> (an IANA id such as <c>America/Chicago</c>; left out, the agency's zone).
/// </summary>
/// <param name="IncidentRecordNumbers">The incidents the arrest is linked to, by record number (every incident read carries it).</param>
/// <param name="PrimaryIncidentId">The incident the arrest is made on; it is linked too.</param>
/// <param name="ArrestedAtChoice">For a time that happened twice as the clocks went back: 0 the second (standard time), 1 the first (daylight time). Left out, such a time is a 400.</param>
/// <param name="ArrestedAtTimeUnknown">Only the date is known; the time of day is not.</param>
/// <param name="ArrestTypeId">The arrest type, one of the agency's active choices (1.25 PR 8), so a create is one call.</param>
/// <param name="ChargeIds">The charges to link, active and offered to the agency, as the save adds them (1.25 PR 8).</param>
/// <param name="FromMotorVehicleStop">Whether it came from a motor vehicle stop, as the save takes it.</param>
/// <param name="Charges">The charges as lines, in order, as the save takes them (post-MVP item 5), with no <c>lineId</c>. Not with chargeIds.</param>
public sealed record CreateArrestRequest(
    Guid NameId,
    [property: JsonConverter(typeof(WallClockDateTimeJsonConverter))] DateTime ArrestedAt,
    IReadOnlyList<long>? IncidentRecordNumbers = null,
    string? ArrestNum = null,
    Guid? PrimaryIncidentId = null,
    Guid? LocationId = null,
    string? EntryTimeZoneId = null,
    Modules.Records.Domain.Common.AmbiguousTimeChoice? ArrestedAtChoice = null,
    bool ArrestedAtTimeUnknown = false,
    Guid? ArrestTypeId = null,
    IReadOnlyList<Guid>? ChargeIds = null,
    bool? FromMotorVehicleStop = null,
    IReadOnlyList<Modules.Records.Application.Arrests.ArrestChargeInput>? Charges = null)
{
    public Modules.Records.Application.Arrests.Commands.CreateArrest.CreateArrestCommand ToCommand() => new(
        NameId, ArrestedAt, IncidentRecordNumbers ?? [], ArrestNum ?? string.Empty, PrimaryIncidentId, LocationId,
        EntryTimeZoneId, ArrestedAtChoice, ArrestedAtTimeUnknown, ArrestTypeId, ChargeIds, FromMotorVehicleStop, Charges);
}

/// <summary>
/// A save of the arrest page, sent while holding the arrest's lock. Like the page's Save it replaces every field it
/// carries: a field left out is cleared. Incidents and charges are linked and unlinked by the lists to add and remove;
/// the primary incident is always linked. <c>arrestedAt</c> is the time on the clock in <c>entryTimeZoneId</c>; sent
/// back as a read returned it, the arrest keeps its time and zone.
/// </summary>
/// <param name="AtTimeOfName">The arrestee as they were at the arrest. Left out, it is copied from the linked name when
/// the name changes or the arrest has none yet, and otherwise kept.</param>
/// <param name="ArrestedAtChoice">For a time that happened twice as the clocks went back: 0 the second (standard time), 1 the first (daylight time).</param>
/// <param name="ArrestedAtTimeUnknown">Only the date is known, as on create (1.25 PR 8): true keeps a date-only arrest date-only when its date is corrected; false records the time as known. Left out, as before the field existed: a time changed in this save is known, and an arrest whose time is not changed keeps what it says.</param>
/// <param name="RefreshAtTimeOfName">Copy the arrestee as they were afresh from the linked name ("Copy current Name", 1.25 PR 8). Not with atTimeOfName.</param>
/// <param name="ExpectedVersion">The <c>version</c> the arrest was read with. A save over a newer version is a 409
/// <c>concurrency</c>. Required: left out, the save is a 400 <c>validation</c> naming <c>ExpectedVersion</c>.</param>
/// <param name="Officers">
/// The arrest's officers of record (post-MVP item 1, PR 2), all of them, in order: one <c>Arresting</c> officer, at most one
/// <c>Transporting</c> officer and any <c>Assisting</c> officers. Left out (null), they stay as they are. An agency user by
/// <c>userId</c> alone (from GET <c>/arrests/officer-choices</c>, or yourself); an officer of another agency, transporting or
/// assisting, by <c>name</c>, <c>otherAgency</c> and <c>badgeNumber</c>. The arresting officer may also be the transporting
/// officer. Once named, an arresting officer can be replaced but not removed. Refusals are 422s:
/// <c>officers.arresting.required</c>, <c>officers.arresting.cannot-act</c> (they may not work on this arrest),
/// <c>officers.arresting.date-changed</c> (the same save changes the arrest's date, arrestee, linked reports or primary report),
/// <c>officers.user.unknown</c>, <c>officers.repeated</c> and the others under <c>officers.</c>.
/// </param>
/// <param name="FromMotorVehicleStop">Whether it came from a motor vehicle stop, asked where the agency's state has stop data
/// recorded (Texas); elsewhere an answer is refused. Left out, the answer stays as it is: it can be corrected, not taken back.</param>
/// <param name="Charges">
/// The arrest's charges (post-MVP item 5), all of them, in order, most serious first by custom. Left out (null), they stay as
/// they are; a line left out of the list is taken off, with its tracking numbers. A line the arrest has already is named by its
/// <c>lineId</c> (GET <c>/arrests/{id}/charges</c>, <c>arrestLine</c>); a new one has none. The same charge may stand on two
/// lines when the offense date or the family violence answer differs; otherwise give it more <c>counts</c> (1 to 99, 1 when
/// left out). An <c>offenseDate</c> is not after the arrest's date, and the charge must have been in effect on it (else on the
/// arrest's date). Not with chargeIdsToAdd or chargeIdsToRemove, which link and unlink whole charges. Needs charge.read.
/// </param>
public sealed record UpdateArrestRequest(
    Guid NameId,
    [property: JsonConverter(typeof(WallClockDateTimeJsonConverter))] DateTime ArrestedAt,
    Guid? ArrestTypeId = null,
    string? ArrestNum = null,
    Guid? LocationId = null,
    Guid? PrimaryIncidentId = null,
    IReadOnlyList<Guid>? IncidentIdsToAdd = null,
    IReadOnlyList<Guid>? IncidentIdsToRemove = null,
    IReadOnlyList<Guid>? ChargeIdsToAdd = null,
    IReadOnlyList<Guid>? ChargeIdsToRemove = null,
    NameSnapshotRequest? AtTimeOfName = null,
    string? EntryTimeZoneId = null,
    Modules.Records.Domain.Common.AmbiguousTimeChoice? ArrestedAtChoice = null,
    Guid? ExpectedVersion = null,
    bool? ArrestedAtTimeUnknown = null,
    bool RefreshAtTimeOfName = false,
    IReadOnlyList<OfficerOfRecordRequest>? Officers = null,
    bool? FromMotorVehicleStop = null,
    IReadOnlyList<Modules.Records.Application.Arrests.ArrestChargeInput>? Charges = null)
{
    public Modules.Records.Application.Arrests.Commands.SaveArrestPage.SaveArrestPageCommand ToCommand(Guid arrestId, string? socialSecurityNumber) => new(
        arrestId, NameId, ArrestedAt, ArrestTypeId, ArrestNum ?? string.Empty, LocationId, PrimaryIncidentId,
        IncidentIdsToAdd, IncidentIdsToRemove, ChargeIdsToAdd, ChargeIdsToRemove,
        AtTimeOfName?.ToInput(socialSecurityNumber), EntryTimeZoneId, ArrestedAtChoice, ExpectedVersion,
        ArrestedAtTimeUnknown, RefreshAtTimeOfName,
        Officers?.Select(o => new OfficerChoice(o.Role ?? string.Empty, o.UserId, o.Name, o.OtherAgency, o.BadgeNumber)).ToList(),
        FromMotorVehicleStop, Charges);
}

/// <summary>
/// The arrest's booking and state numbers, all of them (post-MVP item 5): one left out is cleared, except the charges'.
/// </summary>
/// <param name="ExpectedVersion">The <c>version</c> the numbers were read with, null while the arrest had none. A save over newer
/// ones is a 409 <c>concurrency</c>.</param>
/// <param name="BookingNumber">The jail's number for the booking, up to 30 characters.</param>
/// <param name="StateTrackingNumber">In Texas the TRN: nine digits and a check digit (a digit or X), refused when the check digit is
/// wrong. Spaces and hyphens are dropped. Elsewhere letters, digits and hyphens, up to 20.</param>
/// <param name="StateIdNumber">The person's state ID number. In Texas up to eight digits, stored with its leading zeros.</param>
/// <param name="ChargeNumbers">Each charge line's numbers within the tracking number, at most one for each count and none twice on
/// the arrest: in Texas the TRS, A001 and on. Every line is sent, one left out loses its numbers; the whole list left out (null)
/// stays as it is. Needs charge.read.</param>
public sealed record ArrestTrackingRequest(
    Guid? ExpectedVersion = null,
    string? BookingNumber = null,
    string? StateTrackingNumber = null,
    string? StateIdNumber = null,
    IReadOnlyList<Modules.Records.Application.Arrests.Tracking.ArrestChargeNumbersInput>? ChargeNumbers = null)
{
    public Modules.Records.Application.Arrests.Tracking.SaveArrestTrackingCommand ToCommand(Guid arrestId) =>
        new(arrestId, ExpectedVersion, BookingNumber, StateTrackingNumber, StateIdNumber, ChargeNumbers);
}

/// <summary>
/// What became of the arrested person, all of it (post-MVP item 5): a field left out is cleared, and no answer clears the whole record.
/// Which fields an answer takes is in the read's <c>answers</c>; one it does not take is refused.
/// </summary>
/// <param name="ExpectedVersion">The <c>version</c> the record was read with, null while the arrest had none. A save over a newer one is
/// a 409 <c>concurrency</c>.</param>
/// <param name="Answer">Where the person went: Jail, CitedAndReleased, ReleasedWithoutCharges, Hospital or OtherAgency; for a juvenile's
/// arrest ProcessingOffice, ReleasedToAdult, JuvenileFacility, School, Hospital, CitedAndReleased or OtherAgency.</param>
/// <param name="FacilityId">The jail, an item of the agency's BookingFacility picklist.</param>
/// <param name="PlaceName">The hospital, the school, or the agency the person was turned over to, up to 200 characters.</param>
/// <param name="MedicalReleaseAt">When the hospital let the person go, where they were taken to one before a magistrate saw them.</param>
/// <param name="MagistrateName">Up to 100 characters, with <paramref name="MagistrateAt"/>.</param>
/// <param name="ProbableCauseAt">When a magistrate found probable cause: on the papers, on seeing the person, or before the arrest, on a warrant.</param>
/// <param name="ReleasedAt">When the person left the agency's custody.</param>
/// <param name="ReleaseMethodId">How, an item of the agency's CustodyReleaseMethod picklist, with <paramref name="ReleasedAt"/>.</param>
/// <param name="ForeignNational">Null while not answered. The three fields after it are for a foreign national only.</param>
/// <param name="CountryId">An item of the agency's Country picklist.</param>
/// <param name="ConsularRightsAt">When the person was told that their consulate can be told of the arrest.</param>
/// <param name="EntryTimeZoneId">The IANA zone the times were typed in: the read's <c>timeZoneId</c>, which is used when left out.</param>
/// <param name="Juvenile">What only a juvenile's record has, all of it. Left out, what is recorded stays, less what the new answer no longer asks.</param>
public sealed record ArrestCustodyRequest(
    Guid? ExpectedVersion = null,
    string? Answer = null,
    Guid? FacilityId = null,
    string? PlaceName = null,
    CustodyTimeRequest? BookedAt = null,
    CustodyTimeRequest? MedicalReleaseAt = null,
    CustodyTimeRequest? MagistrateAt = null,
    string? MagistrateName = null,
    CustodyTimeRequest? ProbableCauseAt = null,
    CustodyTimeRequest? ReleasedAt = null,
    Guid? ReleaseMethodId = null,
    bool AffidavitWritten = false,
    bool? ForeignNational = null,
    Guid? CountryId = null,
    CustodyTimeRequest? ConsularRightsAt = null,
    CustodyTimeRequest? ConsulateToldAt = null,
    string? EntryTimeZoneId = null,
    JuvenileCustodyRequest? Juvenile = null)
{
    public Modules.Records.Application.Arrests.Custody.SaveArrestCustodyCommand ToCommand(Guid arrestId) => new(
        arrestId, ExpectedVersion, Answer, FacilityId, PlaceName, BookedAt?.ToTime(), MedicalReleaseAt?.ToTime(), MagistrateAt?.ToTime(), MagistrateName,
        ProbableCauseAt?.ToTime(), ReleasedAt?.ToTime(), ReleaseMethodId, AffidavitWritten, ForeignNational, CountryId, ConsularRightsAt?.ToTime(),
        ConsulateToldAt?.ToTime(), EntryTimeZoneId, Juvenile?.ToInput());
}

/// <summary>What only the custody record of a person taken into custody as a juvenile has (post-MVP item 6): a field left out is cleared.</summary>
/// <param name="ProcessingOfficeId">An item of the agency's JuvenileProcessingOffice picklist.</param>
/// <param name="ProcessingOutAt">When they left it, with <paramref name="ProcessingInAt"/>.</param>
/// <param name="ParentName">The parent, guardian or adult the juvenile lives with, told or not, up to 100 characters.</param>
/// <param name="ParentRelation">Parent, Guardian or Custodian (the read's <c>juvenile.parentRelations</c>).</param>
/// <param name="ParentNote">How they were told, or what was tried, up to 500 characters.</param>
/// <param name="CourtOfficeToldAt">When the office the juvenile court takes notice through was told.</param>
/// <param name="StatementWarnedAt">When a magistrate gave the warnings a juvenile's statement needs.</param>
/// <param name="StatementWarnedBy">That magistrate, up to 100 characters, with <paramref name="StatementWarnedAt"/>.</param>
/// <param name="ReleasedToName">Up to 100 characters, with the record's <c>releasedAt</c>.</param>
/// <param name="ReleasedToRelation">Parent, Guardian, Custodian or OtherAdult (<c>juvenile.releaseRelations</c>).</param>
/// <param name="ReturnPromised">Whether that adult promised to bring the juvenile to court; null while not answered.</param>
/// <param name="FacilityId">Where they were detained, an item of the agency's JuvenileFacility picklist.</param>
/// <param name="CaseHandling">Referred, LocalCourt, Informal or FirstOffender (<c>juvenile.caseHandlings</c>), with <paramref name="CaseHandledAt"/>.</param>
public sealed record JuvenileCustodyRequest(
    Guid? ProcessingOfficeId = null,
    CustodyTimeRequest? ProcessingInAt = null,
    CustodyTimeRequest? ProcessingOutAt = null,
    string? ParentName = null,
    string? ParentRelation = null,
    CustodyTimeRequest? ParentToldAt = null,
    string? ParentNote = null,
    CustodyTimeRequest? CourtOfficeToldAt = null,
    CustodyTimeRequest? StatementWarnedAt = null,
    string? StatementWarnedBy = null,
    string? ReleasedToName = null,
    string? ReleasedToRelation = null,
    bool? ReturnPromised = null,
    Guid? FacilityId = null,
    string? CaseHandling = null,
    CustodyTimeRequest? CaseHandledAt = null)
{
    public Modules.Records.Application.Arrests.Custody.JuvenileCustodyInput ToInput() => new(
        ProcessingOfficeId, ProcessingInAt?.ToTime(), ProcessingOutAt?.ToTime(), ParentName, ParentRelation, ParentToldAt?.ToTime(), ParentNote,
        CourtOfficeToldAt?.ToTime(), StatementWarnedAt?.ToTime(), StatementWarnedBy, ReleasedToName, ReleasedToRelation, ReturnPromised, FacilityId,
        CaseHandling, CaseHandledAt?.ToTime());
}

/// <summary>An incident's whole family violence section (post-MVP item 7): a field left out is cleared, and no answer clears the section.</summary>
/// <param name="ExpectedVersion">The read's <c>version</c>; null when the incident has no section yet. An older one is a 409.</param>
/// <param name="Answer">Yes, Possible or No (the read's <c>choices.answers</c>). Under No only the victims and their notices are taken.</param>
/// <param name="EarlierViolence">Yes, No or Unknown (<c>choices.earlierViolence</c>).</param>
/// <param name="OrderRequestedBy">Who asked for an emergency protective order (<c>choices.orderRequesters</c>).</param>
/// <param name="FosterHome">Taken where the read's <c>asksByStateLaw</c> is true, as <paramref name="SuspectMilitary"/> is.</param>
/// <param name="FosterHomeReportedAt">With <paramref name="FosterHome"/> true.</param>
/// <param name="MilitaryNoticeAt">With <paramref name="SuspectMilitary"/> true.</param>
/// <param name="Victims">Every victim, empty for none: one left out is taken off the section. Leaving the list out is a 400.</param>
/// <param name="EntryTimeZoneId">The IANA zone the times were typed in: the read's <c>timeZoneId</c>, which is used when left out.</param>
public sealed record FamilyViolenceRequest(
    Guid? ExpectedVersion = null,
    string? Answer = null,
    bool? ChildrenPresent = null,
    bool? DeadlyWeapon = null,
    string? EarlierViolence = null,
    string? OrderRequestedBy = null,
    bool? FosterHome = null,
    CustodyTimeRequest? FosterHomeReportedAt = null,
    bool? SuspectMilitary = null,
    CustodyTimeRequest? MilitaryNoticeAt = null,
    IReadOnlyList<FamilyViolenceVictimRequest>? Victims = null,
    string? EntryTimeZoneId = null)
{
    public Modules.Records.Application.Incidents.FamilyViolence.SaveFamilyViolenceCommand ToCommand(Guid incidentId) => new(
        incidentId, ExpectedVersion,
        new(Answer, ChildrenPresent, DeadlyWeapon, EarlierViolence, OrderRequestedBy, FosterHome, FosterHomeReportedAt?.ToTime(), SuspectMilitary,
            MilitaryNoticeAt?.ToTime(), Victims?.Select(v => v?.ToInput()!).ToList()),
        EntryTimeZoneId);
}

/// <param name="InvolvementId">The entry of a person on the incident, as its people give it (<c>involvementId</c>). Not an organization, and not
/// an entry in the role Suspect or Arrestee: somebody who is a victim as well has another entry as one.</param>
/// <param name="NoticeGivenAt">When they were given the written notice, or <paramref name="NoticeNotGiven"/>, not both.</param>
/// <param name="NoticeNotGiven">Child, NotPresent, Refused, Medical or Other (<c>choices.noticeReasons</c>).</param>
/// <param name="Injury">None, Reported, Visible or Serious (<c>choices.injuries</c>).</param>
/// <param name="InjuriesPhotographed">With an injury only.</param>
/// <param name="Lethality">HighDanger, NotHighDanger, Declined or NotDone (<c>choices.lethalityResults</c>), where the read's <c>asksLethality</c> is true.</param>
public sealed record FamilyViolenceVictimRequest(
    Guid InvolvementId,
    CustodyTimeRequest? NoticeGivenAt = null,
    string? NoticeNotGiven = null,
    bool? BreathingImpeded = null,
    string? Injury = null,
    bool? InjuriesPhotographed = null,
    string? Lethality = null)
{
    public Modules.Records.Application.Incidents.FamilyViolence.FamilyViolenceVictimInput ToInput() =>
        new(InvolvementId, NoticeGivenAt?.ToTime(), NoticeNotGiven, BreathingImpeded, Injury, InjuriesPhotographed, Lethality);
}

/// <summary>Starts an affidavit on an arrest (post-MVP item 12, PR 2).</summary>
/// <param name="ReplacesAffidavitId">The sworn affidavit of this arrest that the new one corrects; left out for a first one.</param>
public sealed record StartAffidavitRequest(Guid? ReplacesAffidavitId = null);

/// <summary>The writer's choices on an affidavit that is not sworn: all of them, each time.</summary>
/// <param name="ChargeLineIds">The arrest's charge lines it alleges, of the read's <c>chargeLines</c>.</param>
/// <param name="AffiantIsWriter">True makes the caller the affiant in place of the arresting officer.</param>
/// <param name="Form"><c>Oath</c> or <c>Declaration</c> for this document alone, where the read's <c>writerChoosesForm</c> is true; null to follow the agency.</param>
public sealed record AffidavitChoicesRequest(IReadOnlyList<Guid>? ChargeLineIds = null, bool AffiantIsWriter = false, string? Form = null);

/// <param name="Recipient">Who the copy is for, as on any print.</param>
public sealed record PrintAffidavitRequest(string? Recipient = null);

/// <summary>What the signed paper says of its signing; the same body marks an affidavit as sworn and corrects that marking.</summary>
/// <param name="FileId">The print that was signed, of the affidavit's <c>prints</c>. Not sent with a correction.</param>
/// <param name="SwornAt">When it was sworn to, or the declaration signed: the clock in the arrest's zone.</param>
/// <param name="OathGiverUserId">Who gave the oath, where it was one of the agency's people: their name is then read, not typed.</param>
/// <param name="OathGiverName">Who gave the oath, up to 256 characters. Not for a declaration.</param>
/// <param name="OathGiverTitle">Their title, of the read's <c>oathGiverTitles</c> or typed, up to 100 characters.</param>
/// <param name="DeclarationCounty">The county a declaration was signed in. Not for an oath.</param>
/// <param name="Reason">Why the marking is corrected, up to 500 characters. Sent with a correction only.</param>
/// <param name="EntryTimeZoneId">The IANA zone the time was typed in: the read's <c>timeZoneId</c>, which is used when left out.</param>
public sealed record AffidavitSwornRequest(
    Guid? FileId = null,
    CustodyTimeRequest? SwornAt = null,
    Guid? OathGiverUserId = null,
    string? OathGiverName = null,
    string? OathGiverTitle = null,
    string? DeclarationCounty = null,
    string? Reason = null,
    string? EntryTimeZoneId = null);

/// <summary>A time on the clock of the zone the save names, with no offset.</summary>
/// <param name="Choice">Which of the two, for a time that happens twice when daylight saving time ends.</param>
public sealed record CustodyTimeRequest(
    [property: JsonConverter(typeof(WallClockDateTimeJsonConverter))] DateTime At,
    Modules.Records.Domain.Common.AmbiguousTimeChoice? Choice = null)
{
    public Modules.Records.Application.Arrests.Custody.CustodyTime ToTime() => new(At, Choice);
}

/// <summary>
/// A person or business as they were on a record (an arrest, a citation): the snapshot the record keeps beside the
/// linked name. Dates of birth and death are calendar dates.
/// </summary>
/// <param name="SocialSecurityNumber">A new number, or the masked value a read returned (<c>***-**-1234</c>) to keep
/// the stored one. Left out, the stored number is cleared.</param>
/// <param name="EthnicityId">An item of the agency's Ethnicity picklist (NCIC's: Hispanic or Latino, not Hispanic or
/// Latino, unknown), beside the race. Left out, the stored ethnicity is cleared, as every other field is.</param>
public sealed record NameSnapshotRequest(
    string NameType,
    string LastOrBusinessName,
    string? FirstName = null,
    string? MiddleName = null,
    Guid? SexId = null,
    Guid? RaceId = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? DateOfBirth = null,
    string? DriversLicenseNumber = null,
    Guid? DriversLicenseStateId = null,
    int? HeightInches = null,
    int? WeightLbs = null,
    Guid? HairColorId = null,
    Guid? EyeColorId = null,
    Guid? SuffixId = null,
    string? PlaceOfBirth = null,
    string? FbiNumber = null,
    string? LocalNumber = null,
    string? PrimaryPhone = null,
    string? PrimaryPhoneExtension = null,
    string? WorkPhone = null,
    string? WorkPhoneExtension = null,
    string? OtherPhone = null,
    string? OtherPhoneExtension = null,
    string? SocialSecurityNumber = null,
    bool IsCitizen = false,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? DeceasedDate = null,
    NameSnapshotAddressDto? PrimaryAddress = null,
    NameSnapshotAddressDto? SecondaryAddress = null,
    Guid? EthnicityId = null)
{
    /// <param name="socialSecurityNumber">The number to store: the one sent, or the stored one its mask stood for.</param>
    public NameSnapshotInput ToInput(string? socialSecurityNumber) => new(
        NameType, LastOrBusinessName, FirstName, MiddleName, SexId, RaceId, DateOfBirth, DriversLicenseNumber,
        DriversLicenseStateId, HeightInches, WeightLbs, HairColorId, EyeColorId, SuffixId, PlaceOfBirth, FbiNumber,
        LocalNumber, PrimaryPhone, PrimaryPhoneExtension, WorkPhone, WorkPhoneExtension, OtherPhone, OtherPhoneExtension,
        socialSecurityNumber, IsCitizen, DeceasedDate, PrimaryAddress, SecondaryAddress, EthnicityId);
}

/// <summary>A narrative to add to an arrest or a citation (they have no supplements).</summary>
/// <param name="KindId">What kind of narrative it is: the id of an active item of the agency's Narrative Kind list
/// (<c>GET /picklists/NarrativeKind</c>). Left out, it has none: the server never chooses one.</param>
public sealed record CreateRecordNarrativeRequest(string? Title, string? Content, Guid? KindId = null);

/// <summary>
/// <see cref="WallClockDateTimeJsonConverter"/> for a field that may be left out or null: a court appearance not yet
/// set. A value is the time on the clock with no offset or <c>Z</c>, as there.
/// </summary>
public sealed class NullableWallClockDateTimeJsonConverter : JsonConverter<DateTime?>
{
    private static readonly WallClockDateTimeJsonConverter Inner = new();

    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Null ? null : Inner.Read(ref reader, typeof(DateTime), options);

    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
    {
        if (value is { } time)
            Inner.Write(writer, time, options);
        else
            writer.WriteNullValue();
    }
}

/// <summary>
/// A new citation, as the Citation create page sends it. <c>issueDate</c> is the time on the clock in
/// <c>entryTimeZoneId</c> (an IANA id such as <c>America/Chicago</c>; left out, the agency's zone).
/// </summary>
/// <param name="IncidentRecordNumbers">The incidents the citation is linked to, by record number (every incident read
/// carries it). One the caller cannot read is left unlinked.</param>
/// <param name="CitationNum">The citation number; left out or blank, the agency's citation number format gives one.</param>
/// <param name="IssueDateChoice">For a time that happened twice as the clocks went back: 0 the second (standard time), 1 the first (daylight time). Left out, such a time is a 400.</param>
/// <param name="IssueTimeUnknown">Only the date is known; the time of day is not. Such a citation cannot be issued until
/// its time is entered: the date and time of the offense is a legal element.</param>
/// <param name="DefendantNameId">The defendant's name record; the defendant as they were is copied from it. Needs
/// <c>name.read</c>.</param>
/// <param name="LocationId">Where the offense happened, a location record of the jurisdiction. Needs <c>location.read</c>.</param>
/// <param name="CourtId">The court, one of the agency's active court picklist items.</param>
/// <param name="ChargeIds">The charges, as the save's <c>chargeIdsToAdd</c> takes them: active, citation-eligible charges of
/// the agency's catalog, in effect on the citation's date. Each of these four is checked as the save checks it, and a
/// refused create takes no citation number.</param>
/// <param name="FromMotorVehicleStop">Whether it came from a motor vehicle stop, as the save takes it.</param>
public sealed record CreateCitationRequest(
    [property: JsonConverter(typeof(WallClockDateTimeJsonConverter))] DateTime IssueDate,
    string? Description = null,
    IReadOnlyList<long>? IncidentRecordNumbers = null,
    string? CitationNum = null,
    string? EntryTimeZoneId = null,
    Modules.Records.Domain.Common.AmbiguousTimeChoice? IssueDateChoice = null,
    bool IssueTimeUnknown = false,
    Guid? DefendantNameId = null,
    Guid? LocationId = null,
    Guid? CourtId = null,
    IReadOnlyList<Guid>? ChargeIds = null,
    bool? FromMotorVehicleStop = null)
{
    public Modules.Records.Application.Citations.Commands.CreateCitation.CreateCitationCommand ToCommand() => new(
        Description ?? string.Empty, IssueDate, IncidentRecordNumbers ?? [], CitationNum ?? string.Empty,
        EntryTimeZoneId, IssueDateChoice, IssueTimeUnknown, DefendantNameId, LocationId, CourtId, ChargeIds, FromMotorVehicleStop);
}

/// <summary>
/// A save of the citation page, sent while holding the citation's lock (a draft no one holds may be saved without it).
/// Like the page's Save it replaces every field it carries: a field or block left out is cleared, except
/// <c>violationFlags</c>, which left out keeps the flags as they are (an empty list clears them), and
/// <c>atTimeOfName</c> (see its parameter; a snapshot is never removed). Incidents and charges
/// are linked and unlinked by the lists to add and remove. <c>issueDate</c> and the court appearance are the time on
/// the clock in <c>entryTimeZoneId</c>; sent back as a read returned them, the citation keeps its times and zones.
/// </summary>
/// <param name="DefendantNameId">The defendant's name record. Changed, and with no <c>atTimeOfName</c>, the snapshot is copied from it.</param>
/// <param name="AtTimeOfName">The defendant as they were at the citation. Left out, it is copied from the linked name
/// when the name changes or the citation has none yet, and otherwise kept.</param>
/// <param name="TexasDetails">The Texas citation form's docket and page number. Ignored, and kept as stored, for an agency
/// outside Texas.</param>
/// <param name="Vehicle">The vehicle as the citation records it. Left out, it is removed.</param>
/// <param name="ViolationFlags">The officer-ticked violation boxes, by name, replacing the ticked set. Left out, unchanged.</param>
/// <param name="IssueDateChoice">For a time that happened twice as the clocks went back: 0 the second (standard time), 1 the first (daylight time).</param>
/// <param name="ExpectedVersion">The <c>version</c> the citation was read with. A save over a newer version is a 409
/// <c>concurrency</c>. Required: left out, the save is a 400 <c>validation</c> naming <c>ExpectedVersion</c>.</param>
/// <param name="IssueTimeUnknown">Only the date of the offense is known, as on create: true keeps a date-only citation
/// date-only when its date is corrected; false records the time as known. Left out, as before the field existed: a time
/// changed in this save is known, and a citation whose time is not changed keeps what it says. A date-only citation
/// cannot be issued: the date and time of the offense is a legal element.</param>
/// <param name="RefreshAtTimeOfName">Copy the defendant as they were afresh from the linked name ("Copy current Name").
/// Needs <c>name.read</c> and a <c>defendantNameId</c>; not with <c>atTimeOfName</c>.</param>
/// <param name="CorrectionReason">Why an issued citation is being changed (at most 500 characters), kept in its history
/// (<c>GET /citations/{id}/corrections</c>) and the audit trail. Required while the agency's <c>CitationCorrectionReason</c>
/// setting says so (<c>citationCorrectionReasonRequired</c> in <c>/agency/settings</c>): a save of an issued citation
/// without one is a 400 with the error on <c>correctionReason</c>. For a citation not yet issued it is not required and
/// not kept, though its length is still checked.</param>
/// <param name="FromMotorVehicleStop">Whether it came from a motor vehicle stop, asked where the agency's state has stop data
/// recorded (Texas); elsewhere an answer is refused. Left out, the answer stays as it is: it can be corrected, not taken back.</param>
public sealed record UpdateCitationRequest(
    [property: JsonConverter(typeof(WallClockDateTimeJsonConverter))] DateTime IssueDate,
    string? Description = null,
    Guid? DefendantNameId = null,
    Guid? CourtId = null,
    string? CitationNum = null,
    Guid? LocationId = null,
    NameSnapshotRequest? AtTimeOfName = null,
    CitationOfficerProfileInput? OfficerProfile = null,
    CitationTexasDetailsInput? TexasDetails = null,
    CitationVehicleRequest? Vehicle = null,
    CitationOffenseDetailsRequest? OffenseDetails = null,
    IReadOnlyList<Modules.Records.Domain.Common.Violations.ViolationFlagKey>? ViolationFlags = null,
    IReadOnlyList<Guid>? IncidentIdsToAdd = null,
    IReadOnlyList<Guid>? IncidentIdsToRemove = null,
    IReadOnlyList<Guid>? ChargeIdsToAdd = null,
    IReadOnlyList<Guid>? ChargeIdsToRemove = null,
    string? EntryTimeZoneId = null,
    Modules.Records.Domain.Common.AmbiguousTimeChoice? IssueDateChoice = null,
    Guid? ExpectedVersion = null,
    bool? IssueTimeUnknown = null,
    bool RefreshAtTimeOfName = false,
    string? CorrectionReason = null,
    bool? FromMotorVehicleStop = null)
{
    /// <param name="socialSecurityNumber">The snapshot's number to store: the one sent, or the stored one its mask stood for.</param>
    public Modules.Records.Application.Citations.Commands.SaveCitationPage.SaveCitationPageCommand ToCommand(Guid citationId, string? socialSecurityNumber) => new(
        citationId, DefendantNameId, Description ?? string.Empty, IssueDate, CourtId, CitationNum ?? string.Empty, LocationId,
        AtTimeOfName?.ToInput(socialSecurityNumber), OfficerProfile, TexasDetails, Vehicle?.ToInput(), OffenseDetails?.ToInput(),
        ViolationFlags, IncidentIdsToAdd, IncidentIdsToRemove, ChargeIdsToAdd, ChargeIdsToRemove,
        EntryTimeZoneId, IssueDateChoice, ExpectedVersion, IssueTimeUnknown, RefreshAtTimeOfName, CorrectionReason,
        FromMotorVehicleStop);
}

/// <summary>
/// The vehicle as a citation records it, the same fields a read returns in <c>vehicle</c>. Roadmap 1.9 links it to the
/// vehicle index; a field it adds will be optional, so a body without it stays valid.
/// </summary>
/// <param name="PlateStateId">An active item of the agency's State picklist.</param>
public sealed record CitationVehicleRequest(
    string? PlateNumber = null,
    Guid? PlateStateId = null,
    int? PlateYear = null,
    int? ModelYear = null,
    string? Make = null,
    string? Style = null,
    string? Color = null,
    bool IsCommercial = false,
    bool CarriesHazardousMaterial = false)
{
    public CitationVehicleInput ToInput() => new(
        PlateNumber, PlateStateId, PlateYear, ModelYear, Make, Style, Color, IsCommercial, CarriesHazardousMaterial);
}

/// <summary>
/// The offense on a citation: the violation, the court appearance and the signatures. The picklist fields are active
/// items of the agency's ViolationSourceType, ViolationGroup and SpeedBand picklists; the appearance's place is a
/// location in the jurisdiction.
/// </summary>
/// <param name="CourtAppearanceDateTime">The time on the clock in the save's <c>entryTimeZoneId</c> (else the agency's
/// zone), with no offset. Sent back as a read returned it, the appearance keeps its own zone.</param>
/// <param name="AffidavitSignedDate">A calendar date (<c>2026-11-20</c>).</param>
/// <param name="DefendantDemandedEarlierHearing">Kept only where the agency's state lets the demand lift the minimum days to
/// the appearance (Texas); elsewhere it is stored as false.</param>
public sealed record CitationOffenseDetailsRequest(
    Guid? ViolationSourceTypeId = null,
    string? ViolationSection = null,
    Guid? ViolationGroupId = null,
    string? PrimaryViolationDescription = null,
    int? SpeedMph = null,
    int? ZoneMph = null,
    Guid? SpeedBandId = null,
    string? NarrativeOtherViolations = null,
    string? OccurredAtText = null,
    [property: JsonConverter(typeof(NullableWallClockDateTimeJsonConverter))] DateTime? CourtAppearanceDateTime = null,
    Guid? CourtAppearanceLocationId = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? AffidavitSignedDate = null,
    string? ComplainantSignatureText = null,
    string? DefendantSignatureText = null,
    string? AcceptedBondNotes = null,
    string? ReceiptNumber = null,
    bool DefendantDemandedEarlierHearing = false)
{
    public CitationOffenseDetailsInput ToInput() => new(
        ViolationSourceTypeId, ViolationSection, ViolationGroupId, PrimaryViolationDescription, SpeedMph, ZoneMph, SpeedBandId,
        NarrativeOtherViolations, OccurredAtText, CourtAppearanceDateTime, CourtAppearanceLocationId, AffidavitSignedDate,
        ComplainantSignatureText, DefendantSignatureText, AcceptedBondNotes, ReceiptNumber, DefendantDemandedEarlierHearing);
}

/// <summary>
/// What the issue rule says of a citation now: <c>problems</c> keep it from being issued (for an issued citation, what
/// the law requires that it lacks today, which prints it as not valid); <c>warnings</c> do not (an issued citation's
/// appearance sooner than the state's floor). Each has a stable <c>code</c> and a message for the user.
/// </summary>
public sealed record CitationIssueCheckResponse(
    IReadOnlyList<Modules.Records.Domain.Common.CitationIssueProblem> Problems,
    IReadOnlyList<Modules.Records.Domain.Common.CitationIssueProblem> Warnings);

/// <summary>A configuration file to compare with the caller's agency.</summary>
/// <param name="Document">The file, as <c>GET /configuration/export</c> returns it.</param>
/// <param name="ChangeStateAndTimeZone">Take the file's state and time zone; without it the agency keeps its own.</param>
/// <param name="Sections">The sections to compare; left out, every section the file lists. Import with the same.</param>
public sealed record PreviewConfigurationImportRequest(
    AgencyConfigurationDocument? Document, bool ChangeStateAndTimeZone = false, IReadOnlyList<string>? Sections = null)
{
    public PreviewAgencyConfigurationImportQuery ToQuery() => new(Document!, ChangeStateAndTimeZone, Sections);
}

/// <summary>A configuration file to apply to the caller's agency, after its preview.</summary>
/// <param name="Sections">The sections to import, each one the file lists; left out, all of them. The same as the preview's.</param>
/// <param name="BaseFingerprint">The preview's <c>baseFingerprint</c>.</param>
public sealed record ImportConfigurationRequest(
    AgencyConfigurationDocument? Document,
    IReadOnlyList<string>? Sections,
    string? BaseFingerprint,
    bool ChangeStateAndTimeZone = false)
{
    public ImportAgencyConfigurationCommand ToCommand() =>
        new(Document!, Sections ?? Document?.Sections ?? [], BaseFingerprint ?? string.Empty, ChangeStateAndTimeZone);
}

/// <summary>
/// A save of a property item (roadmap 1.10), sent while holding its lock when someone else may hold it. Like every
/// save it replaces every field of <see cref="Details"/>: a field left out is cleared (<c>serialNumberState</c> left
/// out is <c>Unknown</c>), and <c>isIdentifiable</c> is required, as on a create. Errors are keyed
/// <c>Details.SerialNumber</c>, as the body nests them. <see cref="ExpectedVersion"/> is the item's <c>version</c> as
/// read when the edit began, and required (left out, a 400 <c>validation</c> naming <c>ExpectedVersion</c>): a save over
/// a newer version is a 409 <c>concurrency</c>.
/// </summary>
public sealed record UpdatePropertyItemRequest(PropertyItemDetailsInput? Details, Guid? ExpectedVersion = null)
{
    // Details left out: the command's validator answers it, keyed Details.
    public UpdatePropertyItemDetailsCommand ToCommand(Guid propertyItemId) => new(propertyItemId, Details!, ExpectedVersion);

    // The serial and owner-applied numbers stay out of logs.
    public override string ToString() => nameof(UpdatePropertyItemRequest);
}

/// <summary>
/// A search of the property index by part of a serial or owner-applied number (a partly legible serial). Sent in a
/// POST body because a number never travels in a URL. <see cref="Fragment"/> needs at least 4 letters and digits.
/// </summary>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record PropertySerialSearchRequest(string? Fragment, int? Page = null, int? PageSize = null)
{
    public SearchPropertyBySerialQuery ToQuery() => new(Fragment ?? string.Empty, Page ?? 1, PageSize ?? ListPaging.DefaultPageSize);

    // The fragment stays out of logs.
    public override string ToString() => $"{nameof(PropertySerialSearchRequest)} {{ Page = {Page} }}";
}

/// <summary>
/// The search across the indices and reports (roadmap 1.14, <c>POST /api/v1/search</c>). Sent in a POST body because the
/// term is what a person typed and never travels in a URL (#342). The query's audit tokens are worked out from the term,
/// so they are not fields a client sends.
/// </summary>
/// <param name="Term">What was typed: at least 3 letters or digits unless a number, at most 100 characters and 6 words.</param>
/// <param name="Kind">One of <see cref="Modules.Records.Application.Search.SearchKinds.All"/> to page that group alone; none for every group the caller reads.</param>
/// <param name="Page">1-based, with <see cref="Kind"/>. A page past the last is empty.</param>
/// <param name="PageSize">Rows per page with <see cref="Kind"/>, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
/// <param name="OrganizationType">
/// Organizations of this type only, one of <c>GET /names/organization-types</c> (roadmap 1.13): narrows the Organization
/// group alone, so it is sent with that kind or none.
/// </param>
/// <param name="OrganizationTypeNotRecorded">Organizations whose type is not recorded only; not with <see cref="OrganizationType"/>.</param>
public sealed record SearchRequest(
    string? Term,
    string? Kind = null,
    int? Page = null,
    int? PageSize = null,
    string? OrganizationType = null,
    bool? OrganizationTypeNotRecorded = null)
{
    public Modules.Records.Application.Search.SearchAllQuery ToQuery() =>
        new(Term ?? string.Empty, Kind, Page ?? 1, PageSize ?? ListPaging.DefaultPageSize,
            string.IsNullOrWhiteSpace(OrganizationType) ? null : OrganizationType, OrganizationTypeNotRecorded == true);

    // The term stays out of logs.
    public override string ToString() =>
        $"{nameof(SearchRequest)} {{ Kind = {Kind}, Page = {Page}, PageSize = {PageSize}, OrganizationType = {OrganizationType}, "
        + $"OrganizationTypeNotRecorded = {OrganizationTypeNotRecorded} }}";
}

/// <summary>
/// A property item put on a report in a role (the agency's <c>PropertyInvolvementRole</c> picklist: stolen, recovered,
/// seized ...), with what the report says about it. <see cref="InvolvedOn"/> is the date of the loss, seizure or find,
/// a calendar date (<c>2026-11-20</c>); for a recovery it is the date recovered, and required. The report is the route's.
/// </summary>
public sealed record LinkPropertyRequest(
    Guid? PropertyItemId,
    Guid? RoleId,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? InvolvedOn = null,
    ReportPropertyFactsInput? Facts = null)
{
    public LinkPropertyInvolvementCommand ToCommand(string ownerType, Guid ownerId) => new(
        ownerType, ownerId, PropertyItemId ?? Guid.Empty, RoleId ?? Guid.Empty, InvolvedOn, Facts);

    // The remarks and value stay out of logs.
    public override string ToString() => $"{nameof(LinkPropertyRequest)} {{ PropertyItemId = {PropertyItemId}, RoleId = {RoleId} }}";
}

/// <summary>
/// A save of what a report says about a property item: quantity, total value or unknown, whose estimate, where, the
/// owner, remarks and drug lines. Like every save it replaces all of <see cref="Facts"/>, drug lines included: a fact
/// left out is cleared. <see cref="Facts"/> itself is required (a 400 keyed <c>Facts</c>), so a body that sends the
/// facts flat clears nothing. Errors are keyed <c>Facts.Value</c>, as the body nests them.
/// </summary>
/// <param name="ExpectedVersion">
/// The <c>incidentVersion</c> the entry was read with (optional). A save over a newer version of the incident is a 409
/// <c>concurrency</c>, as after a victim's pseudonym is withdrawn: reload the entry and make the change again.
/// </param>
public sealed record UpdateReportPropertyRequest(ReportPropertyFactsInput? Facts, Guid? ExpectedVersion = null)
{
    // Facts left out: the command's validator answers it, keyed Facts.
    public UpdatePropertyInvolvementCommand ToCommand(Guid involvementId) => new(involvementId, Facts!, ExpectedVersion);

    // The remarks and value stay out of logs.
    public override string ToString() => nameof(UpdateReportPropertyRequest);
}

/// <summary>
/// A new role or date for an entry on a report. Both are sent: the role is required, and a date left out is cleared.
/// <see cref="InvolvedOn"/> is a calendar date (<c>2026-11-20</c>).
/// </summary>
public sealed record ChangeInvolvementRoleRequest(
    Guid? RoleId,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? InvolvedOn = null)
{
    public UpdateInvolvementCommand ToCommand(string indexType, Guid involvementId) =>
        new(indexType, involvementId, RoleId ?? Guid.Empty, InvolvedOn);
}

/// <summary>
/// The entry that now holds an index record on a report: the new entry's id, or after a role change the id of the
/// entry in the new role (a change of the date alone keeps the id).
/// </summary>
public sealed record InvolvementIdResponse(Guid InvolvementId);

/// <summary>
/// The entry a link ended on. <see cref="LinkedToExisting"/> is true (and the answer a 200, not a 201) when the item
/// was already on the report in that role: the existing entry is answered unchanged, and the facts sent were not
/// applied. Save them with <c>PUT .../property/{involvementId}</c>.
/// </summary>
public sealed record LinkPropertyResponse(Guid InvolvementId, bool LinkedToExisting);

// ---- Cases (1.25 slice D) ----

/// <summary>The filters of <c>GET /api/v1/cases</c>, which carry no typed text.</summary>
/// <param name="Queue">The Cases page's queue (default Open), by its number, as the cases export takes it.</param>
/// <param name="InvestigatorUserId">Only the cases whose primary investigator this user is.</param>
public sealed record CaseListParameters(
    Modules.Records.Application.Cases.Queries.GetCases.CaseQueue? Queue = null,
    Guid? InvestigatorUserId = null,
    int? Page = null,
    int? PageSize = null);

/// <summary>The body of <c>POST /api/v1/cases/search</c>: the list's filters with the typed search, kept out of the URL.</summary>
/// <param name="Queue">The Cases page's queue (default Open), by its number, as the cases export takes it.</param>
/// <param name="Search">Contains, on the incident number and the incident's summary.</param>
public sealed record CaseSearchRequest(
    Modules.Records.Application.Cases.Queries.GetCases.CaseQueue? Queue = null,
    Guid? InvestigatorUserId = null,
    string? Search = null,
    int? Page = null,
    int? PageSize = null);

/// <summary>A case status by its name only: its numbers are not a contract.</summary>
public sealed class CaseStatusJsonConverter() : JsonStringEnumConverter<Modules.Records.Domain.Common.CaseStatus>(namingPolicy: null, allowIntegerValues: false);

/// <summary>An item a request created under a case (an activity entry, a task, a filing): its id.</summary>
public sealed record CreatedItemResponse(Guid Id);

/// <summary>The disclosure a filing or a later disclosure sent the prosecutor, numbered from 1 on the filing.</summary>
public sealed record FilingDisclosureResponse(int DisclosureNumber);

/// <summary>
/// A supervisor's decision on the suspension or closure request waiting on a case (approve or return it).
/// </summary>
/// <param name="RequestId">The request decided, as read (<c>approval.pending.id</c> on the case). Required: when another
/// request is waiting now (the one read was withdrawn and asked again), the decision is a 409 <c>concurrency</c>, so a
/// supervisor never approves a request they did not see.</param>
/// <param name="Note">A note for the investigator: optional on an approval, required on a return.</param>
public sealed record ClosureDecisionRequest(Guid RequestId, string? Note = null);

/// <summary>Assign the case to an investigator, optionally in a unit (<c>AssignCaseCommand</c>).</summary>
public sealed record AssignCaseRequest(Guid? InvestigatorUserId, Guid? UnitId = null, string? Reason = null);

/// <summary>Move a worked case between its working statuses (<c>ChangeCaseStatusCommand</c>).</summary>
/// <param name="Status">Active, PendingLab, PendingWarrant or PendingProsecution, by name. Suspend, close and reopen have their own routes.</param>
public sealed record ChangeCaseStatusRequest(
    [property: JsonConverter(typeof(CaseStatusJsonConverter))] Modules.Records.Domain.Common.CaseStatus? Status,
    string? Reason = null);

/// <summary>Suspend the case, or ask a supervisor to (<c>SuspendCaseCommand</c>, <c>RequestCaseSuspensionCommand</c>).</summary>
/// <param name="SuspensionReason">A suspension reason code (the case page's list).</param>
public sealed record SuspendCaseRequest(string? SuspensionReason, string? Reason);

/// <summary>Close the case, or ask a supervisor to (<c>CloseCaseCommand</c>, <c>RequestCaseClosureCommand</c>).</summary>
/// <param name="Disposition">A disposition code (the case page's list).</param>
/// <param name="ExceptionalClearance">Required with the ClearedExceptionally disposition and refused with any other: the NIBRS
/// exceptional clearance code, its date (<c>2026-11-20</c>) and the confirmation that its conditions are met.</param>
public sealed record CloseCaseRequest(
    string? Disposition,
    string? Reason,
    Modules.Records.Application.Cases.CaseClearanceInput? ExceptionalClearance = null);

/// <summary>Screen the case in for follow-up (<c>ScreenInCaseCommand</c>), to a unit and optionally an investigator.</summary>
public sealed record ScreenInCaseRequest(Guid? UnitId, Guid? InvestigatorUserId = null, string? Reason = null);

/// <summary>Screen the case out: not assigned for follow-up (<c>ScreenOutCaseCommand</c>).</summary>
/// <param name="DeclineReason">A screening decline reason code.</param>
/// <param name="VictimNotifiedBy">How the victim was told, when they were.</param>
public sealed record ScreenOutCaseRequest(string? DeclineReason, string? Explanation, string? VictimNotifiedBy = null);

/// <summary>Record the solvability factors present (<c>AssessCaseSolvabilityCommand</c>); the others are absent.</summary>
public sealed record AssessCaseSolvabilityRequest(IReadOnlyList<string>? PresentFactors);

/// <summary>Log an entry in the case's activity log (<c>LogCaseActivityCommand</c>).</summary>
/// <param name="TypeCode">An activity type code (the agency's list).</param>
/// <param name="PerformedAt">When the work was done: an instant with its offset (<c>2026-11-20T14:30:00-06:00</c>).</param>
/// <param name="NarrativeId">A narrative on the case's incident that records the work.</param>
public sealed record LogCaseActivityRequest(string? TypeCode, DateTimeOffset? PerformedAt, string? Summary, Guid? NarrativeId = null);

/// <summary>Assign a task on the case (<c>AssignCaseTaskCommand</c>).</summary>
/// <param name="TypeCode">A task type code (the agency's list).</param>
/// <param name="DueOn">The agency date it is due (<c>2026-11-30</c>).</param>
public sealed record AssignCaseTaskRequest(string? TypeCode, string? Instructions, Guid? AssigneeUserId, DateOnly? DueOn);

/// <summary>Give a task to another assignee or a new due date (<c>ChangeCaseTaskCommand</c>).</summary>
public sealed record ChangeCaseTaskRequest(Guid? AssigneeUserId, DateOnly? DueOn);

/// <summary>Complete a task, logging the work as an activity entry (<c>CompleteCaseTaskCommand</c>).</summary>
/// <param name="PerformedAt">When the work was done: an instant with its offset.</param>
public sealed record CompleteCaseTaskRequest(DateTimeOffset? PerformedAt, string? Summary, Guid? NarrativeId = null);

/// <summary>Start a filing with the prosecutor (<c>StartCaseFilingCommand</c>), as a draft.</summary>
/// <param name="DefendantNameId">
/// A person on the incident, or the subject of an arrest linked to it. Left out for one the filings answer gives with
/// <c>nameWithheld</c>: they are taken from <paramref name="ArrestId"/>, or from the filing refiled.
/// </param>
/// <param name="ArrestId">An arrest linked to the incident, of that defendant.</param>
/// <param name="ProsecutorOfficeId">One of the agency's prosecutor offices.</param>
/// <param name="CustodyStatus">The defendant's custody status code.</param>
/// <param name="RefilesFilingId">The returned filing this one refiles.</param>
public sealed record StartCaseFilingRequest(
    Guid? DefendantNameId,
    Guid? ArrestId,
    Guid? ProsecutorOfficeId,
    string? CustodyStatus,
    IReadOnlyList<Modules.Records.Application.Cases.Filing.FilingChargeInput>? Charges,
    Guid? RefilesFilingId = null);

/// <summary>Replace a draft filing's defendant, arrest, office, custody, charges and checklist (<c>UpdateCaseFilingCommand</c>).</summary>
/// <param name="DefendantNameId">As when a filing is started. Left out for a draft with <c>nameWithheld</c>, which keeps its defendant.</param>
/// <param name="Checklist">The checklist answers; left out, the stored answers are kept.</param>
public sealed record UpdateCaseFilingRequest(
    Guid? DefendantNameId,
    Guid? ArrestId,
    Guid? ProsecutorOfficeId,
    string? CustodyStatus,
    IReadOnlyList<Modules.Records.Application.Cases.Filing.FilingChargeInput>? Charges,
    IReadOnlyList<Modules.Records.Application.Cases.Filing.FilingChecklistInput>? Checklist = null);

/// <summary>Send the filing to the prosecutor (<c>FileCaseCommand</c>).</summary>
/// <param name="Method">How it was sent (the filing method code).</param>
/// <param name="Certified">The filer certifies the disclosure is complete, as the page's checkbox asks.</param>
public sealed record FileCaseRequest(string? Method, bool Certified = false, string? ProsecutorCaseNumber = null);

/// <summary>Send the prosecutor what they have not received yet (<c>DiscloseToProsecutorCommand</c>).</summary>
public sealed record DiscloseToProsecutorRequest(bool Certified = false);

/// <summary>Record the prosecutor's decision on a filing (<c>RecordFilingDecisionCommand</c>).</summary>
/// <param name="Decision">The decision code.</param>
/// <param name="AcceptedCharges">The charges the prosecutor accepted, when not all.</param>
/// <param name="TaskTypeCode">A follow-up task the decision asks for, with <paramref name="TaskDueOn"/>.</param>
public sealed record RecordFilingDecisionRequest(
    string? Decision,
    string? DeclineReason = null,
    string? Note = null,
    string? ProsecutorCaseNumber = null,
    IReadOnlyList<Modules.Records.Application.Cases.Filing.FilingChargeInput>? AcceptedCharges = null,
    string? TaskTypeCode = null,
    DateOnly? TaskDueOn = null);

/// <summary>The prosecutor's own number for the filing (<c>SetFilingCaseNumberCommand</c>); null clears it.</summary>
public sealed record FilingCaseNumberRequest(string? ProsecutorCaseNumber);

/// <summary>Which packet to export (<c>ExportFilingPacketCommand</c>).</summary>
/// <param name="DisclosureNumber">A disclosure already sent, exported as it was; left out on a draft, a preview of what filing would send.</param>
public sealed record FilingPacketRequest(int? DisclosureNumber = null);

/// <summary>Body of <c>POST /api/v1/records/{type}/{id}/restrictions</c> (roadmap 1.3, PR 4c).</summary>
/// <param name="Category"><c>Sensitive</c> or <c>Internal</c>.</param>
public sealed record RestrictRecordRequest(string? Category, string? Reason);

/// <summary>Body of <c>POST /api/v1/records/{type}/{id}/restrictions/{category}/lift</c> (roadmap 1.3, PR 4c).</summary>
public sealed record LiftRecordRestrictionRequest(string? Reason);

/// <summary>Body of <c>PUT /api/v1/records/{type}/{id}/access-list</c> (roadmap 1.3, PR 4c): the whole list.</summary>
/// <param name="FromUserIds">The users on the list as it was read; when given, a list changed since is refused (409).</param>
/// <param name="FromUnitIds">The units on the list as it was read, the same way.</param>
public sealed record SetRecordAccessListRequest(IReadOnlyList<Guid>? UserIds, IReadOnlyList<Guid>? UnitIds,
    IReadOnlyList<Guid>? FromUserIds = null, IReadOnlyList<Guid>? FromUnitIds = null);

/// <summary>Body of <c>PUT /api/v1/units/{unitId}/default-restriction</c> (roadmap 1.3, PR 4c).</summary>
/// <param name="Category"><c>Sensitive</c> or <c>Internal</c>; null or empty clears the unit's default.</param>
/// <param name="Reason">Why the unit's records are restricted, or no longer are; required either way.</param>
public sealed record SetUnitDefaultRestrictionRequest(string? Category, string? Reason);

/// <summary>
/// A charge the agency adds to its catalog (roadmap 1.25 PR 14): an ordinance or a local row; the state's list comes from
/// its import. The fields are the Charges screen's. The level is required: left out it would bind as the first level, a
/// capital felony. Whether a citation may carry it is required too.
/// </summary>
/// <param name="UcrCode">The NIBRS offense code; blank for a charge NIBRS does not collect.</param>
public sealed record CreateChargeRequest(
    string OffenseName,
    string UcrCategory,
    string NibrsGroup,
    string CrimeAgainst,
    string UcrCode,
    [property: JsonRequired] OffenseLevel OffenseLevel,
    [property: JsonRequired] bool IsCitationEligible,
    bool IsActive = true,
    string? StatuteCode = null,
    string? StatuteCitation = null,
    string? DpsOffenseCode = null)
{
    public Modules.Records.Application.Charges.Commands.CreateCharge.CreateChargeCommand ToCommand() =>
        new(OffenseName, UcrCategory, NibrsGroup, CrimeAgainst, UcrCode, OffenseLevel, IsCitationEligible, IsActive,
            StatuteCode, StatuteCitation, DpsOffenseCode);
}

/// <summary>
/// An agency-defined charge's every field, as the Charges screen's Save sends them (roadmap 1.25 PR 14): a field left out
/// is cleared, and the level, citation eligibility and active state are required. A row imported from the state's list cannot be edited.
/// </summary>
public sealed record UpdateChargeRequest(
    string OffenseName,
    string UcrCategory,
    string NibrsGroup,
    string CrimeAgainst,
    string UcrCode,
    [property: JsonRequired] OffenseLevel OffenseLevel,
    [property: JsonRequired] bool IsCitationEligible,
    [property: JsonRequired] bool IsActive,
    string? StatuteCode = null,
    string? StatuteCitation = null,
    string? DpsOffenseCode = null)
{
    public Modules.Records.Application.Charges.Commands.UpdateCharge.UpdateChargeCommand ToCommand(Guid chargeId) =>
        new(chargeId, OffenseName, UcrCategory, NibrsGroup, CrimeAgainst, UcrCode, OffenseLevel, IsCitationEligible, IsActive,
            StatuteCode, StatuteCitation, DpsOffenseCode);
}

/// <summary>A shorthand for the agency's pickers (post-MVP item 11): the words, what they find and whether it is on.</summary>
/// <param name="Words">What officers type, at most 60 characters.</param>
/// <param name="Finds">Up to ten, in order: "PC 30.04" (a statute code and section) or a state code of eight digits.</param>
public sealed record AddChargeShorthandRequest(string Words, IReadOnlyList<string>? Finds, bool IsEnabled = true);

/// <summary>What one of the agency's shorthand lines finds from now on, and whether it is on.</summary>
public sealed record UpdateChargeShorthandRequest(IReadOnlyList<string>? Finds, [property: JsonRequired] bool IsEnabled);

/// <summary>The charge to move up the agency's pickers.</summary>
public sealed record MoveChargeUpRequest([property: JsonRequired] Guid ChargeId);

/// <summary>Every charge the agency moved up, by its line's id, first place first.</summary>
public sealed record OrderMovedUpChargesRequest(IReadOnlyList<Guid>? EntryIds);

/// <summary>An item added to one of the agency's picklists (roadmap 1.25 PR 14); the list is the route's.</summary>
/// <param name="Value">The code stored on a record; unique in the list, and never changed once added.</param>
/// <param name="Label">What the pickers show.</param>
/// <param name="SortOrder">Its place in the list, lowest first.</param>
public sealed record CreatePicklistItemRequest(string Value, string Label, int SortOrder)
{
    public Modules.Records.Application.Picklists.Commands.CreatePicklistItem.CreatePicklistItemCommand ToCommand(string picklistType) =>
        new(picklistType, Value, Label, SortOrder);
}

/// <summary>A picklist item's label and place in its list (roadmap 1.25 PR 14); its code never changes.</summary>
public sealed record UpdatePicklistItemRequest(string Label, int SortOrder)
{
    public Modules.Records.Application.Picklists.Commands.UpdatePicklistItem.UpdatePicklistItemCommand ToCommand(Guid itemId) =>
        new(itemId, Label, SortOrder);
}

/// <summary>Whether the record pages that use a picklist require a value from it (roadmap 1.25 PR 14).</summary>
public sealed record SetPicklistSettingRequest([property: JsonRequired] bool IsRequired);

/// <summary>
/// Clearing a file of protected names (roadmap 1.8, D13): the file's <c>pseudonymsRecordedUpToUtc</c> and <c>version</c> as the
/// holder saw them. Either left out, the clearing is a 400 <c>validation</c>.
/// </summary>
/// <param name="PseudonymsRecordedUpToUtc">Older than the latest pseudonym in force, a 422 <c>attachment.clear.changed</c>.</param>
/// <param name="ExpectedVersion">The <c>version</c> the attachment was read with. A clearing of a newer version is a 409
/// <c>concurrency</c>.</param>
public sealed record ClearProtectedNamesRequest(DateTimeOffset? PseudonymsRecordedUpToUtc, long? ExpectedVersion = null)
{
    public Modules.Records.Application.Attachments.Commands.ClearAttachmentOfProtectedNames.ClearAttachmentOfProtectedNamesCommand
        ToCommand(Guid id) => new(id, PseudonymsRecordedUpToUtc?.UtcDateTime ?? default, ExpectedVersion ?? 0);
}

/// <summary>
/// What a field contact says (roadmap 1.17), whole: a field left out is cleared. People and vehicles are records picked after a
/// search for them, or descriptions; none is made here.
/// </summary>
/// <param name="Kind">Observation, Consensual, Detention or MotorVehicleStop.</param>
/// <param name="ContactedAt">When it was made: an instant, sent with its offset or Z.</param>
/// <param name="ReasonId">An item of the agency's FieldContactReason list. A stop may be saved without one; it is submitted
/// with one, unless the agency's state has stop data recorded, whose reason for the stop stands in for it.</param>
/// <param name="LocationId">A record of the location index. Left out of a save, a place you may not see is kept; otherwise it is required.</param>
/// <param name="Officers">Role Reporting (one, an agency user) or Assisting. Left out of a save, the officers stay as they are; left out of a new
/// contact, its author is the reporting officer.</param>
public sealed record FieldContactRequest(
    Modules.Records.Domain.FieldContacts.FieldContactKind? Kind,
    DateTimeOffset? ContactedAt,
    Guid? ReasonId = null,
    DateTimeOffset? EndedAt = null,
    Guid? LocationId = null,
    string? LocationDetail = null,
    string? LegalBasis = null,
    string? Narrative = null,
    IReadOnlyList<FieldContactPersonRequest>? Persons = null,
    IReadOnlyList<FieldContactVehicleRequest>? Vehicles = null,
    IReadOnlyList<FieldContactActionRequest>? Actions = null,
    IReadOnlyList<OfficerOfRecordRequest>? Officers = null)
{
    public override string ToString() => nameof(FieldContactRequest);

    /// <summary>The details as the commands take them; a choice left out is refused by their validators, never defaulted.</summary>
    public Modules.Records.Application.FieldContacts.FieldContactEntry ToEntry() => new()
    {
        Kind = Kind ?? default,
        ContactedAt = ContactedAt ?? default,
        ReasonId = ReasonId,
        EndedAt = EndedAt,
        LocationId = LocationId,
        LocationDetail = LocationDetail,
        LegalBasis = LegalBasis,
        Narrative = Narrative,
        // An element sent as null stays one, for the validator to refuse on its field.
        Persons = Persons?.Select(p => p?.ToEntry()!).ToList() ?? [],
        Vehicles = Vehicles?.Select(v => v?.ToEntry()!).ToList() ?? [],
        Actions = Actions?.Select(a => a is null ? null! : new FieldContactActionInput(a.ActionId ?? Guid.Empty, a.Basis)).ToList() ?? [],
        Officers = Officers?.Select(o => o is null ? null! : new OfficerChoice(o.Role ?? string.Empty, o.UserId, o.Name, o.OtherAgency, o.BadgeNumber)).ToList(),
    };
}

/// <summary>A person on a field contact: a name record, or a description of someone not identified (descriptionAtTime is then required).</summary>
/// <param name="Role">Contacted, Driver, Passenger or Companion.</param>
/// <param name="LineId">In a save, the contact's line this person already has: it keeps the copy of the person taken when they were put on it.</param>
/// <param name="VehicleNumber">The position, from 1, of the vehicle they were in among vehicles.</param>
public sealed record FieldContactPersonRequest(
    Modules.Records.Domain.FieldContacts.FieldContactPersonRole? Role,
    Guid? NameId = null,
    Guid? LineId = null,
    int? EstimatedAgeLow = null,
    int? EstimatedAgeHigh = null,
    string? DescriptionAtTime = null,
    int? VehicleNumber = null)
{
    public override string ToString() => nameof(FieldContactPersonRequest);

    public Modules.Records.Application.FieldContacts.FieldContactPersonEntry ToEntry() => new()
    {
        LineId = LineId,
        Role = Role ?? default,
        NameId = NameId,
        EstimatedAgeLow = EstimatedAgeLow,
        EstimatedAgeHigh = EstimatedAgeHigh,
        DescriptionAtTime = DescriptionAtTime,
        VehicleNumber = VehicleNumber,
    };
}

/// <summary>A vehicle on a field contact: a vehicle record, or the plate seen or a description.</summary>
/// <param name="LineId">In a save, the contact's line this vehicle already has.</param>
/// <param name="PlateStateCode">The plate's state, by its postal code.</param>
/// <param name="VehicleWithheld">The line was shown with <c>vehicleWithheld</c>, so a missing record and plate mean "as recorded", not "none".</param>
public sealed record FieldContactVehicleRequest(
    Guid? VehicleId = null, Guid? LineId = null, string? PlateNumber = null, string? PlateStateCode = null, string? Description = null,
    bool VehicleWithheld = false)
{
    public override string ToString() => nameof(FieldContactVehicleRequest);

    public Modules.Records.Application.FieldContacts.FieldContactVehicleEntry ToEntry() => new()
    {
        LineId = LineId,
        VehicleId = VehicleId,
        PlateNumber = PlateNumber,
        PlateStateCode = PlateStateCode,
        Description = Description,
        VehicleWithheld = VehicleWithheld,
    };
}

/// <summary>
/// The body of <c>POST /api/v1/field-contacts/search</c> (roadmap 1.17, D21): what is known of a person, a vehicle or a place.
/// At least one of those is needed; everything sent has to fit.
/// </summary>
/// <param name="NameId">A name record.</param>
/// <param name="Name">As typed in the search box: names, a date or a year of birth beside one, or a record number.</param>
/// <param name="PlatePattern">A plate: ? for one unknown character, * for any number, and at least four known.</param>
/// <param name="PlateStateCode">The plate's state (postal code). A plate recorded with its state unknown still fits.</param>
/// <param name="VehicleId">A vehicle record.</param>
/// <param name="LocationId">A location record.</param>
/// <param name="AddressContains">Words of a street address or an intersection, a city, a ZIP code or any of a place's names, each of which has to fit.</param>
/// <param name="From">On or after this day, in the agency's time zone.</param>
/// <param name="To">On or before this day.</param>
/// <param name="Purpose">Why the search is made, up to 200 characters; kept with it in the audit log.</param>
public sealed record FieldContactSearchRequest(
    Guid? NameId = null, string? Name = null, DateOnly? DateOfBirth = null, string? PlatePattern = null,
    string? PlateStateCode = null, Guid? VehicleId = null, Guid? LocationId = null, string? AddressContains = null, DateOnly? From = null, DateOnly? To = null,
    string? Purpose = null, int? PageNumber = null, int? PageSize = null)
{
    public override string ToString() => nameof(FieldContactSearchRequest);

    public Modules.Records.Application.FieldContacts.Queries.SearchFieldContactsQuery ToQuery() => new(
        NameId, Name, DateOfBirth, PlatePattern, PlateStateCode, VehicleId, LocationId, AddressContains, From, To, Purpose,
        PageNumber ?? 1, PageSize ?? Modules.Records.Application.Common.Paging.ListPaging.DefaultPageSize);
}

/// <summary>An action taken: an item of the agency's FieldContactAction list, with its basis for a frisk or a search.</summary>
public sealed record FieldContactActionRequest(Guid? ActionId, string? Basis = null)
{
    public override string ToString() => nameof(FieldContactActionRequest);
}

/// <summary>A new field contact, saved as a draft.</summary>
public sealed record CreateFieldContactRequest(FieldContactRequest? Details)
{
    public Modules.Records.Application.FieldContacts.Commands.CreateFieldContactCommand ToCommand() => new(Details?.ToEntry()!);
}

/// <summary>A save of a field contact.</summary>
/// <param name="Reason">Required once the contact is reviewed.</param>
/// <param name="ExpectedVersion">The version the change began from; a save over a newer one is a 409 (concurrency).</param>
public sealed record UpdateFieldContactRequest(FieldContactRequest? Details, string? Reason = null, Guid? ExpectedVersion = null)
{
    public override string ToString() => nameof(UpdateFieldContactRequest);

    public Modules.Records.Application.FieldContacts.Commands.UpdateFieldContactCommand ToCommand(Guid id) =>
        new(id, Details?.ToEntry()!, Reason, ExpectedVersion);
}

/// <summary>A step in a field contact's review (submit, review), with the version it was read at.</summary>
public sealed record FieldContactStepRequest(Guid? ExpectedVersion = null);

/// <summary>A submitted field contact returned to its officer, with why.</summary>
public sealed record ReturnFieldContactRequest(string? Reason, Guid? ExpectedVersion = null)
{
    public override string ToString() => nameof(ReturnFieldContactRequest);
}

/// <summary>A hold on a field contact (roadmap 1.17, D19).</summary>
/// <param name="Reason">Why the contact is kept past its retention period; required.</param>
/// <param name="ReviewOn">The last day it holds, on the agency's calendar; required, today to twelve months ahead.</param>
public sealed record PlaceFieldContactHoldRequest(string? Reason, DateOnly? ReviewOn)
{
    public override string ToString() => nameof(PlaceFieldContactHoldRequest);
}

/// <summary>A disposal of expired field contacts to propose (roadmap 1.17, D20).</summary>
/// <param name="FieldContactIds">Contacts of the retention queue's Expired view; required, up to a page of it.</param>
/// <param name="ScheduleItem">The item of the agency's retention schedule they are disposed of under; required.</param>
/// <param name="Reason">Why; required. It is kept when the contacts are gone, so name nobody in it.</param>
public sealed record ProposeFieldContactDisposalRequest(IReadOnlyList<Guid>? FieldContactIds, string? ScheduleItem, string? Reason)
{
    public override string ToString() => nameof(ProposeFieldContactDisposalRequest);
}

/// <summary>A disposal to confirm (roadmap 1.17, D20).</summary>
/// <param name="ExpectedVersion">The <c>version</c> of the disposal as it was read; required.</param>
public sealed record ConfirmFieldContactDisposalRequest(Guid? ExpectedVersion);

/// <summary>A motor vehicle stop's data (roadmap 1.17), whole: an answer left out is taken back.</summary>
/// <param name="StopData">The answers, by the codes GET <c>/field-contacts/options</c> gives in <c>stopData</c>.</param>
/// <param name="Reason">Required once the contact is reviewed.</param>
/// <param name="ExpectedVersion">The version the change began from; a save over a newer one is a 409 (concurrency).</param>
public sealed record RecordStopDataRequest(
    Modules.Records.Domain.FieldContacts.FieldContactStopData? StopData, string? Reason = null, Guid? ExpectedVersion = null)
{
    public override string ToString() => nameof(RecordStopDataRequest);
}

/// <summary>
/// The motor vehicle stop a citation or an arrest came from (roadmap 1.17): recorded now, or, with <paramref name="StopNumber"/>,
/// one already recorded.
/// </summary>
/// <param name="StopData">The answers known so far, by the codes GET <c>/field-contacts/options</c> gives in <c>stopData</c>; required
/// unless a stop is linked.</param>
/// <param name="ContactedAt">When the vehicle was stopped: an instant, sent with its offset or Z. Left out, the record's own time.</param>
/// <param name="LocationId">Where the vehicle was stopped, a record of the location index. Left out, the record's own place.</param>
/// <param name="Vehicle">Left out, the vehicle on the citation; an arrest has none.</param>
/// <param name="LegalBasis">Why the vehicle was stopped, which a stop recorded from an arrest needs; and what justified a search on
/// probable cause, or force.</param>
/// <param name="StopNumber">The record number of a stop already recorded, to link instead. Sent with a reason or alone.</param>
/// <param name="Reason">For a link: required of a reviewer who links another officer's stop, or one already reviewed.</param>
public sealed record StopContactRequest(
    Modules.Records.Domain.FieldContacts.FieldContactStopData? StopData = null,
    DateTimeOffset? ContactedAt = null,
    DateTimeOffset? EndedAt = null,
    Guid? LocationId = null,
    string? LocationDetail = null,
    FieldContactVehicleRequest? Vehicle = null,
    string? LegalBasis = null,
    string? Narrative = null,
    long? StopNumber = null,
    string? Reason = null)
{
    public override string ToString() => nameof(StopContactRequest);

    /// <summary>Everything that describes a new stop is left out, as it is when one already recorded is linked.</summary>
    internal bool DescribesNoStop =>
        this == new StopContactRequest(StopNumber: StopNumber, Reason: Reason);

    public Modules.Records.Application.FieldContacts.StopContactEntry ToEntry() => new()
    {
        StopData = StopData!, // left out, it is refused as a field of the request
        ContactedAt = ContactedAt,
        EndedAt = EndedAt,
        LocationId = LocationId,
        LocationDetail = LocationDetail,
        Vehicle = Vehicle?.ToEntry(),
        LegalBasis = LegalBasis,
        Narrative = Narrative,
    };
}

/// <summary>A record to tie a field contact to.</summary>
/// <param name="RecordType">Incident, Arrest or Citation.</param>
/// <param name="Reason">Required of a reviewer who links another officer's contact, or one already reviewed.</param>
public sealed record LinkFieldContactRequest(string? RecordType, Guid? RecordId, string? Reason = null)
{
    public override string ToString() => nameof(LinkFieldContactRequest);
}

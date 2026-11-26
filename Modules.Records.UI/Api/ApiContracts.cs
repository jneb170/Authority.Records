using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.UI.Api;

// Request and response shapes the MediatR types cannot serve as they are. Responses are otherwise the
// application DTOs (IncidentDto, NarrativeDto, PicklistItemDto, ChargeDto) unchanged, so the API and the UI read
// the same thing.

/// <summary>Email and password, as on the sign-in page.</summary>
public sealed record SignInRequest(string? Email, string? Password);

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

/// <summary>The antiforgery request token for the <see cref="HeaderName"/> header of every unsafe request.</summary>
public sealed record AntiforgeryTokenResponse(string HeaderName, string RequestToken);

/// <summary>Who is signed in, in which agency, and what they may do there.</summary>
public sealed record CurrentUserResponse(
    Guid UserId,
    string? Email,
    string? DisplayName,
    Guid? AgencyId,
    Guid? JurisdictionId,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    bool IsDemoUser);

/// <summary>
/// The incident's editable report fields. Every field is optional: a blank incident number is generated from the
/// agency's numbering format, as on the create page.
/// </summary>
public sealed record CreateIncidentRequest(
    string? IncidentNum,
    string? LocalNum,
    string? Description,
    string? CfsNum)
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
/// <param name="OccurredOn">When the incident occurred, with its UTC offset (ISO 8601).</param>
/// <param name="OccurredOnTimeZoneId">
/// The IANA zone the incident keeps for <see cref="OccurredOn"/>, such as <c>America/Chicago</c>. Left out, the
/// agency's zone.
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
    IReadOnlyList<Guid>? ChargeIdsToRemove = null)
{
    public IncidentDetails ToDetails() => new CreateIncidentRequest(IncidentNum, LocalNum, Description, CfsNum).ToDetails();
}

/// <summary>A narrative to add to the incident. A supplement is the kind still allowed once the report is closed.</summary>
public sealed record CreateNarrativeRequest(string? Title, string? Content, bool AsSupplement = false);

/// <summary>Who holds a record's lock, sent with a 409 when another user holds it.</summary>
public sealed record LockHolderResponse(Guid UserId, string? DisplayName);

/// <summary>The body of a 201 when the new record cannot be read back by the caller (their roles may create but not read).</summary>
public sealed record CreatedRecordResponse(long RecordNumber);

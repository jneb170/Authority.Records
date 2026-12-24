using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Search;

/// <summary>
/// One search across the indices and reports (roadmap 1.14, D1): the term is read once (<see cref="SearchTermReader"/>)
/// and each group the caller may read is searched for it, every visibility rule in the query before ranking and counting.
/// Without <see cref="Kind"/> each group returns its first rows (the agency's <c>SearchResultsPerGroup</c>) and whether
/// there are more; with one, that group alone, paged, up to <see cref="SearchAllHandler.KindCap"/> results. A group whose
/// type the caller does not read is not searched and not listed in <see cref="SearchAllResult.SearchedKinds"/>, so the
/// answer names nothing but the caller's own access. A search is complete or it fails (D15).
/// <see cref="OrganizationType"/> or <see cref="OrganizationTypeNotRecorded"/> narrows the organizations group alone
/// (1.14 PR 6, the 1.13 type filter): the organizations of that type, or those whose type is not recorded.
/// </summary>
/// <remarks>
/// <see cref="Term"/> stays readable in the audit row with SSN- and phone-shaped runs made tokens (D16), and the four
/// token properties let a "who searched this plate" lookup find it. A search that showed a holder a protected victim's
/// true name, or found an arrest by its state ID number, keeps the term only as its token (<see cref="AuditScope.WithholdTypedCriteria"/>). <see cref="ToString"/> leaves the term out, so no
/// log line holds it; nor does any URL (#342).
/// </remarks>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Search)]
public sealed record SearchAllQuery(
    [property: AuditRedact(AuditMask.FreeText)] string Term,
    [property: AuditKeep] string? Kind = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    [property: AuditKeep] string? OrganizationType = null,
    bool OrganizationTypeNotRecorded = false) : IRequest<SearchAllResult>
{
    // The audit's readings take any whole date as a date of birth; the handler's takes only one on or before the
    // agency's today. A future date typed is rare, and its token names nothing the term does not.
    private SearchTerm? Reading => string.IsNullOrWhiteSpace(Term) || SearchTermReader.Refusal(Term) is not null
        ? null
        : SearchTermReader.Read(Term, DateOnly.MaxValue);

    /// <summary>The term's plate reading, for the audit's plate lookup.</summary>
    [AuditRedact(AuditMask.Token, AuditIdentifier.PlateNumber)]
    public string? PlateToken => Reading?.PlatePattern;

    /// <summary>The term's VIN or serial reading, for the audit's serial lookup.</summary>
    [AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)]
    public string? SerialToken => Reading is { } reading ? reading.Vin ?? reading.SerialFragment : null;

    /// <summary>The term's date-of-birth reading, for the audit's date-of-birth lookup.</summary>
    [AuditRedact(AuditMask.Token, AuditIdentifier.DateOfBirth)]
    public DateTime? DateOfBirthToken => Reading?.DateOfBirth?.ToDateTime(TimeOnly.MinValue);

    /// <summary>
    /// The term as a state ID number, by which an arrest is found (post-MVP item 5), for the audit's lookup of one: as typed, since the
    /// lookup tries a number's other spellings (<see cref="AuditIdentifierTokens.Spellings"/>).
    /// </summary>
    [AuditRedact(AuditMask.Token, AuditIdentifier.StateIdNumber)]
    public string? StateIdToken => Reading is { Token: { Length: <= ArrestTrackingRules.MaxStateIdLength } token }
        && token.Count(char.IsAsciiDigit) >= SearchTermReader.MinimumCharacters ? token : null;

    public override string ToString() =>
        $"{nameof(SearchAllQuery)} {{ Kind = {Kind}, PageNumber = {PageNumber}, PageSize = {PageSize}, "
        + $"OrganizationType = {OrganizationType}, OrganizationTypeNotRecorded = {OrganizationTypeNotRecorded} }}";
}

/// <summary>The groups a search answers with, in the order they are shown (D2): one code a group.</summary>
public static class SearchKinds
{
    public const string Person = "Person";
    public const string Organization = "Organization";
    public const string Location = "Location";
    public const string Vehicle = "Vehicle";
    public const string Property = "Property";
    public const string Incident = "Incident";
    public const string Arrest = "Arrest";
    public const string Citation = "Citation";
    public const string FieldContact = "FieldContact";
    public const string Case = "Case";

    /// <summary>Every kind, in the order D2 shows them for a term that is not a number.</summary>
    public static readonly IReadOnlyList<string> All =
        [Person, Organization, Location, Vehicle, Property, Incident, Arrest, Citation, FieldContact, Case];

    /// <summary>
    /// The kinds found by a number of their own, shown first for a term that looks like a number (D2): the reports, their
    /// cases and the field contacts (roadmap 1.17, D22).
    /// </summary>
    public static readonly IReadOnlyList<string> Reports = [Incident, Arrest, Citation, FieldContact, Case];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);

    /// <summary>The record type the audit names a row of this kind by.</summary>
    public static string AuditSubjectType(string kind) => kind switch
    {
        Person or Organization => AuditSubjects.Name,
        Location => AuditSubjects.Location,
        Vehicle => AuditSubjects.Vehicle,
        Property => AuditSubjects.PropertyItem,
        Incident => AuditSubjects.Incident,
        Arrest => AuditSubjects.Arrest,
        Citation => AuditSubjects.Citation,
        FieldContact => AuditSubjects.FieldContact,
        Case => AuditSubjects.Case,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a search kind."),
    };
}

/// <summary>A search's answer: the groups searched that found something, and every kind searched (D2).</summary>
/// <param name="Groups">One a kind that found a record, in <paramref name="SearchedKinds"/> order.</param>
/// <param name="SearchedKinds">The kinds searched, in the order shown: what "nothing found" covers. Never a kind the caller does not read.</param>
public sealed record SearchAllResult(
    IReadOnlyList<SearchResultGroupDto> Groups,
    IReadOnlyList<string> SearchedKinds,
    int PageNumber,
    int PageSize) : IAuditSubjects
{
    /// <summary>Every row of every group (D16).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Groups.SelectMany(g => g.Items).Select(i => i.GetAuditSubject());
}

/// <summary>One group's rows.</summary>
/// <param name="Count">How many records matched, counted up to the cap: the agency's <c>SearchResultsPerGroup</c> without a kind, <see cref="SearchAllHandler.KindCap"/> with one.</param>
/// <param name="CountIsCapped">More matched than <paramref name="Count"/>: "more than N" without a kind, "200 or more" with one (A9).</param>
public sealed record SearchResultGroupDto(
    string Kind,
    IReadOnlyList<SearchResultItemDto> Items,
    int Count,
    bool CountIsCapped);

/// <summary>
/// One record found, as a row shows it (D9): its own numbers and description, never a linked record, an owner or free text.
/// </summary>
/// <param name="Kind">One of <see cref="SearchKinds"/>.</param>
/// <param name="Title">What the record is called: a report's number (else "#" and its record number), a location's street line.</param>
/// <param name="Details">The row's other lines, in order (a report's other numbers, a location's place name and city, a field contact's kind and reason).</param>
/// <param name="Date">A report's or field contact's date (occurred, arrested, issued, contacted, a case's incident occurred), on the agency's calendar.</param>
/// <param name="Status">A report's status; a citation's Issued or Pending; where a field contact stands, in its list's words.</param>
/// <param name="MatchedOn">What the term matched, in words ("Incident number", "Record number", "Address", "Sounds like").</param>
/// <param name="SoundsLike">A person found only by how the name sounds (D5), listed after the exact matches.</param>
/// <param name="Pseudonym">
/// For a holder of <c>records.pseudonym</c>, the pseudonym in force of a victim whose true name the row shows (D13), shown
/// beside it as on the incident's screens (one of them, the same each time, for a victim with pseudonyms on several
/// incidents, as the screens show one); null otherwise, and where the screens give the reader none to show.
/// </param>
/// <param name="OrganizationType">
/// An organization's type (roadmap 1.13, D2: one of <c>OrganizationTypes</c>), null when it is not recorded and on every
/// other kind's row (1.14 PR 6).
/// </param>
/// <param name="ClosedOn">
/// The day an organization closed or stopped operating (1.13, D5), on the agency's calendar; such a row is listed after the
/// open ones it ranks with. Null for an open one and on every other kind's row.
/// </param>
public sealed record SearchResultItemDto(
    string Kind,
    Guid RecordId,
    long RecordNumber,
    string Title,
    IReadOnlyList<string> Details,
    DateOnly? Date,
    string? Status,
    string MatchedOn,
    bool SoundsLike = false,
    string? Pseudonym = null,
    string? OrganizationType = null,
    DateOnly? ClosedOn = null) : IAuditSubject
{
    // A case's number is its incident's, so a case is named by its id alone, as everywhere else in the audit trail.
    public AuditSubject GetAuditSubject() => Kind == SearchKinds.Case
        ? AuditSubject.ById(AuditSubjects.Case, RecordId)
        : new AuditSubject(SearchKinds.AuditSubjectType(Kind), RecordId, RecordNumber);
}

/// <summary>
/// A search that could not finish (roadmap 1.14, A6): it took longer than its budget, or the read models were being
/// rebuilt. Never a partial answer. The HTTP API answers each with its code (PR 4).
/// </summary>
public sealed class SearchUnavailableException(string code, string message) : Exception(message)
{
    public const string TimeoutCode = "search-timeout";
    public const string RebuildingCode = "search-rebuilding";

    public string Code { get; } = code;

    public static SearchUnavailableException TimedOut() =>
        new(TimeoutCode, "The search took too long. Add a word or search one kind.");

    public static SearchUnavailableException Rebuilding() =>
        new(RebuildingCode, "The lists are being rebuilt. Try again shortly.");
}

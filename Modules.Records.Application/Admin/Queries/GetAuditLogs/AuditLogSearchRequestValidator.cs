using System.Globalization;
using FluentValidation;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// The audit search's filters (roadmap 1.4 PR 6b): what the Logs page offers in its pickers, held on the server too, since
/// <c>POST /api/v1/audit/entries/search</c> is behind no picker. A value no row can hold is refused rather than answered
/// with an empty page, so a client's typo is not read as "nobody did this".
/// </summary>
public sealed class AuditLogSearchRequestValidator : AbstractValidator<AuditLogSearchRequest>
{
    /// <summary>The categories a row is written with, and the two views over them (changes, access).</summary>
    public static readonly IReadOnlyList<string> Categories =
    [
        AuditLogCategoryFilters.Changes, AuditLogCategoryFilters.Access, AuditCategories.Command, AuditCategories.Authentication,
        AuditCategories.Account, AuditCategories.Integrity,
        .. Enum.GetNames<AuditKind>().Where(kind => kind != nameof(AuditKind.Change)),
    ];

    public static readonly IReadOnlyList<string> Outcomes =
    [
        AuditOutcomes.Succeeded, AuditOutcomes.Denied, AuditOutcomes.Rejected, AuditOutcomes.NotFound, AuditOutcomes.Conflict,
        AuditOutcomes.Cancelled, AuditOutcomes.Failed,
    ];

    public static readonly IReadOnlyList<string> Sources = [AuditSources.Web, AuditSources.Api, AuditSources.System, AuditSources.Interface];

    public static readonly IReadOnlyList<string> SortFields =
    [
        AuditLogSortFields.OccurredOnUtc, AuditLogSortFields.Severity, AuditLogSortFields.RecordType,
        AuditLogSortFields.ActionType, AuditLogSortFields.EventType,
    ];

    public static readonly IReadOnlyList<string> Scopes = [AuditLogScopes.All, AuditLogScopes.Jurisdiction, AuditLogScopes.System];

    /// <summary>
    /// The longest range a search of the messages may cover, in days (roadmap 1.4 PR 6b2; the spec's "Reading the audit log"):
    /// a message is matched by a scan of the rows in the range, which grows with every read the agency makes.
    /// </summary>
    public const int MaxTextSearchDays = 31;

    /// <summary>The message column's width: longer text can match no row.</summary>
    public const int MaxSearchTextLength = 512;

    public AuditLogSearchRequestValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);

        RuleFor(x => x.Category).Must(Categories.Contains!).When(x => !string.IsNullOrWhiteSpace(x.Category))
            .WithMessage($"Category is one of {string.Join(", ", Categories)}.");
        RuleFor(x => x.Outcome).Must(Outcomes.Contains!).When(x => !string.IsNullOrWhiteSpace(x.Outcome))
            .WithMessage($"Outcome is one of {string.Join(", ", Outcomes)}.");
        RuleFor(x => x.Source).Must(Sources.Contains!).When(x => !string.IsNullOrWhiteSpace(x.Source))
            .WithMessage($"Source is one of {string.Join(", ", Sources)}.");
        RuleFor(x => x.SortField).Must(SortFields.Contains)
            .WithMessage($"Sort is one of {string.Join(", ", SortFields)}.");
        RuleFor(x => x.Scope).Must(Scopes.Contains)
            .WithMessage($"Scope is one of {string.Join(", ", Scopes)}.");

        // As long as the columns they are compared with: a longer value can match no row.
        RuleFor(x => x.Severity).MaximumLength(32);
        RuleFor(x => x.RecordType).MaximumLength(64);
        RuleFor(x => x.ActionType).MaximumLength(64);
        RuleFor(x => x.SubjectRecordType).Must(AuditSubjects.All.Contains!).When(x => !string.IsNullOrWhiteSpace(x.SubjectRecordType))
            .WithMessage("SubjectRecordType is a record type the audit log names (Incident, Arrest, Citation, Name, Location, "
                         + "PropertyItem, Vehicle, ProtectionOrder, Warrant, ...), as written.");
        RuleFor(x => x.SessionId).MaximumLength(64);
        RuleFor(x => x.ClientAddress).MaximumLength(64);

        RuleFor(x => x.RecordNumber).GreaterThan(0).When(x => x.RecordNumber.HasValue);
        RuleFor(x => x.SubjectRecordType).Empty().When(x => !x.RecordNumber.HasValue)
            .WithMessage("SubjectRecordType says which record a RecordNumber is: give it with RecordNumber.");
        RuleFor(x => x.ToUtc).GreaterThanOrEqualTo(x => x.FromUtc!.Value).When(x => x.FromUtc.HasValue && x.ToUtc.HasValue)
            .WithMessage("ToUtc is on or after FromUtc.");

        // Free text matches the message only, within a range of at most a month, both ends given (roadmap 1.4 PR 6b2). The
        // messages say nothing that quotes the text (it may be an identifier).
        RuleFor(x => x.SearchText).MaximumLength(MaxSearchTextLength);
        // An hour over, for a range of 31 days on the agency's clock across the autumn clock change, which is an hour longer
        // in UTC.
        RuleFor(x => x.SearchText)
            .Must((request, _) => request.FromUtc.HasValue && request.ToUtc.HasValue
                                  && request.ToUtc.Value - request.FromUtc.Value <= TimeSpan.FromDays(MaxTextSearchDays) + TimeSpan.FromHours(1))
            .When(x => !string.IsNullOrWhiteSpace(x.SearchText))
            .WithMessage($"Searching the messages needs a date range of at most {MaxTextSearchDays} days: give both From and To.");

        // The identifier lookup (roadmap 1.4 PR 6b2): a kind it takes and a value, given together. Never a user name.
        RuleFor(x => x.IdentifierKind)
            .Must(kind => AuditIdentifierLookups.TryParseKind(kind, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.IdentifierKind) || !string.IsNullOrWhiteSpace(x.Identifier))
            .WithMessage($"IdentifierKind is one of {string.Join(", ", AuditIdentifierLookups.Kinds)}, given with Identifier.");
        RuleFor(x => x.Identifier)
            .NotEmpty().When(x => !string.IsNullOrWhiteSpace(x.IdentifierKind))
            .WithMessage("Identifier is the value to look up: give it with IdentifierKind.");
        RuleFor(x => x.Identifier)
            .MaximumLength(AuditIdentifierLookups.MaxLength)
            .Must(value => value!.Any(char.IsLetterOrDigit))
            .WithMessage("Identifier holds letters or digits.")
            .When(x => !string.IsNullOrWhiteSpace(x.Identifier));
        // A date of birth is tokenized as the criteria write a date (yyyy-MM-dd), so it is looked up as one.
        RuleFor(x => x.Identifier)
            .Must(value => DateOnly.TryParseExact(value!.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Identifier)
                       && AuditIdentifierLookups.TryParseKind(x.IdentifierKind, out var kind) && kind == AuditIdentifier.DateOfBirth)
            .WithMessage("A date of birth is given as yyyy-MM-dd.");
    }
}

public sealed class GetJurisdictionAuditLogsQueryValidator : AbstractValidator<GetJurisdictionAuditLogsQuery>
{
    public GetJurisdictionAuditLogsQueryValidator() =>
        RuleFor(x => x.Request).NotNull().SetValidator(new AuditLogSearchRequestValidator());
}

public sealed class GetSuperAuditLogsQueryValidator : AbstractValidator<GetSuperAuditLogsQuery>
{
    public GetSuperAuditLogsQueryValidator()
    {
        RuleFor(x => x.Request).NotNull().SetValidator(new AuditLogSearchRequestValidator());

        // The identifier lookup reads one agency's log, under that agency's hourly limit (roadmap 1.4 PR 6b2): Super's search
        // across every jurisdiction does not offer it.
        RuleFor(x => x.Request.Identifier).Empty().When(x => x.Request is not null)
            .WithMessage("The identifier lookup is on an agency's Logs page, not Super's.");
        RuleFor(x => x.Request.IdentifierKind).Empty().When(x => x.Request is not null)
            .WithMessage("The identifier lookup is on an agency's Logs page, not Super's.");
    }
}

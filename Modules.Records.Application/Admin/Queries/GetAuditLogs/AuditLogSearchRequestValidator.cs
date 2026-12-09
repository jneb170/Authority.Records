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

    public static readonly IReadOnlyList<string> Sources = [AuditSources.Web, AuditSources.Api, AuditSources.System];

    public static readonly IReadOnlyList<string> SortFields =
    [
        AuditLogSortFields.OccurredOnUtc, AuditLogSortFields.Severity, AuditLogSortFields.RecordType,
        AuditLogSortFields.ActionType, AuditLogSortFields.EventType,
    ];

    public static readonly IReadOnlyList<string> Scopes = [AuditLogScopes.All, AuditLogScopes.Jurisdiction, AuditLogScopes.System];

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
    }
}

public sealed class GetJurisdictionAuditLogsQueryValidator : AbstractValidator<GetJurisdictionAuditLogsQuery>
{
    public GetJurisdictionAuditLogsQueryValidator() =>
        RuleFor(x => x.Request).NotNull().SetValidator(new AuditLogSearchRequestValidator());
}

public sealed class GetSuperAuditLogsQueryValidator : AbstractValidator<GetSuperAuditLogsQuery>
{
    public GetSuperAuditLogsQueryValidator() =>
        RuleFor(x => x.Request).NotNull().SetValidator(new AuditLogSearchRequestValidator());
}

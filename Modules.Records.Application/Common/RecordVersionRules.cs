using FluentValidation;

namespace Modules.Records.Application.Common;

/// <summary>
/// A record save carries the version of the record its edit began with (roadmap 1.25, "Record versions required"): every
/// screen and the API send it, and a save without one would overwrite whatever changed since the edit began, unseen.
/// The aggregates' <c>EnsureVersion</c> refuses a stale one (409); this refuses none at all (400).
/// </summary>
public static class RecordVersionRules
{
    public const string Message =
        "Send the version of the record your edit began with (expectedVersion); read the record for it if you do not have it.";

    /// <summary>The save's expected version is required.</summary>
    public static IRuleBuilderOptions<T, Guid?> RequiredRecordVersion<T>(this IRuleBuilder<T, Guid?> rule) =>
        rule.NotNull().WithMessage(Message);
}

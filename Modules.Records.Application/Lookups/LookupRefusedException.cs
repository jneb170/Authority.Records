using System.Globalization;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>
/// A lookup our own check refused before anything was sent (roadmap 1G.1, D7, D8, D10, D33), in the words of the specification's "Failures in words". It says which check and who
/// can put it right, and nothing of what was asked.
/// </summary>
public sealed class LookupRefusedException(LookupRefusal refusal, string message) : DomainException(CodeOf(refusal), message)
{
    public const string NotAnOperatorCode = "lookup-not-operator";
    public const string CertificationExpiredCode = "lookup-certification-expired";
    public const string TrainingExpiredCode = "lookup-training-expired";
    public const string LimitCode = "lookup-limit";
    public const string NoOriCode = "lookup-no-ori";
    public const string SwitchDownCode = "lookup-switch-down";

    public const string NotConnected = "Lookups are not connected right now. Use your terminal or ask dispatch. Your administrator can see why.";

    public LookupRefusal Refusal { get; } = refusal;

    /// <param name="passedOn">The date that ran out, for the two that are about one.</param>
    /// <param name="limit">The agency's hourly limit.</param>
    public static LookupRefusedException For(LookupRefusal refusal, DateOnly? passedOn = null, int? limit = null) => new(refusal, refusal switch
    {
        LookupRefusal.NoOri => "The agency's ORI is not set, so no lookup can be sent. Your administrator enters it in the agency settings.",
        LookupRefusal.NotAnOperator => "You are not recorded as an operator of the state system. See your agency's terminal coordinator (TAC).",
        LookupRefusal.CertificationExpired => $"Your certification date passed{On(passedOn)}. See your agency's terminal coordinator (TAC).",
        LookupRefusal.TrainingExpired => $"Your year of security awareness training ran out{On(passedOn)}. See your agency's terminal coordinator (TAC).",
        LookupRefusal.HourlyLimit => $"You have run {limit?.ToString(CultureInfo.InvariantCulture) ?? "as many"} lookups in the last hour, the most your agency allows. Try again later.",
        LookupRefusal.AgencyBusy => $"Your agency has {LookupHold.AtOncePerAgency} lookups under way. Try again in a moment.",
        LookupRefusal.NotConnected => NotConnected,
        _ => throw new ArgumentOutOfRangeException(nameof(refusal)),
    });

    private static string On(DateOnly? date) => date is { } d ? $" on {d.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)}" : "";

    private static string CodeOf(LookupRefusal refusal) => refusal switch
    {
        LookupRefusal.NoOri => NoOriCode,
        LookupRefusal.NotAnOperator => NotAnOperatorCode,
        LookupRefusal.CertificationExpired => CertificationExpiredCode,
        LookupRefusal.TrainingExpired => TrainingExpiredCode,
        LookupRefusal.HourlyLimit or LookupRefusal.AgencyBusy => LimitCode,
        LookupRefusal.NotConnected => SwitchDownCode,
        _ => throw new ArgumentOutOfRangeException(nameof(refusal)),
    };
}

/// <summary>The lookup's own row, or that it was about to be sent, could not be saved, so nothing was sent (D17).</summary>
public sealed class LookupNotLoggedException()
    : DomainException(NotLoggedCode, "Not sent: the lookup could not be logged. Nothing was searched. Try again, or use your terminal.")
{
    public const string NotLoggedCode = "lookup-not-logged";
}

/// <summary>The answers of one's own lookup are no longer held for this session (D12).</summary>
public sealed class LookupEndedException()
    : DomainException(EndedCode, "The answers to this lookup are no longer held. Run it again if you still need them.")
{
    public const string EndedCode = "lookup-ended";
}

/// <summary>
/// What was asked in a lookup is withheld from this reader (D18, D32). A refusal of access, so the audit row says that it was refused; it says no more than the lookup's line in the log does.
/// </summary>
public sealed class LookupWithheldException(LookupWithheld withheld) : UnauthorizedAccessException(withheld == LookupWithheld.RestrictedRecord
    ? "What was asked is withheld from you: it was asked for a restricted record."
    : "What was asked is withheld from you: it may tell a protected name.")
{
    public const string Code = "lookup-withheld";
}

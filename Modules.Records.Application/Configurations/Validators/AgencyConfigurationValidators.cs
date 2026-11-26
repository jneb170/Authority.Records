using FluentValidation;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Validators;

/// <summary>
/// Settings whose value is required for correct behavior. Deleting one silently fell back to a
/// default (for TimeZoneId, America/Chicago), which moves every incident time shown and printed
/// (issue #125); deleting AgencyState would quietly switch an agency in another state to Texas
/// forms and statutes. They can be changed but not deleted.
/// </summary>
public static class RequiredConfigurationKeys
{
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        ConfigurationKeys.TimeZoneId,
        ConfigurationKeys.AgencyState,
    };
}

public sealed class SetAgencyConfigurationCommandValidator : AbstractValidator<SetAgencyConfigurationCommand>
{
    public SetAgencyConfigurationCommandValidator()
    {
        RuleFor(x => x.Key).NotEmpty().WithMessage("Key is required.");
        RuleFor(x => x.Value).NotNull().WithMessage("Value is required.");

        // The column holds 500 characters (AgencyConfigurationEntityConfiguration). SQLite does not
        // enforce it, SQL Server does, so refuse a longer value here for every key, measured as it is stored.
        RuleFor(x => x.Value)
            .Must((cmd, v) => v is null || SetAgencyConfigurationHandler.Canonical(cmd.Key ?? string.Empty, v).Length <= ConfigurationKeys.MaxValueLength)
            .WithMessage($"A setting's value can be at most {ConfigurationKeys.MaxValueLength} characters.");

        RuleFor(x => x.Value)
            .Must(BeAKnownTimeZone)
            .When(x => x.Key == ConfigurationKeys.TimeZoneId)
            .WithMessage("TimeZoneId must be an IANA time zone, for example America/Chicago. A Windows id such as Central Standard Time is converted to IANA when saved.");

        RuleFor(x => x.Value)
            .Must(v => AmbiguousLocalTimeModes.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.AmbiguousLocalTime)
            .WithMessage($"AmbiguousLocalTime must be one of: {string.Join(", ", AmbiguousLocalTimeModes.All)}.");

        RuleFor(x => x.Value)
            .Must(v => NonexistentLocalTimeModes.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.NonexistentLocalTime)
            .WithMessage($"NonexistentLocalTime must be one of: {string.Join(", ", NonexistentLocalTimeModes.All)}.");

        RuleFor(x => x.Value)
            .Must(v => TimeDisplayFormats.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.TimeDisplayFormat)
            .WithMessage($"TimeDisplayFormat must be one of: {string.Join(", ", TimeDisplayFormats.All)}.");

        RuleFor(x => x.Value)
            .Must(v => UsStates.Normalize(v) is not null)
            .When(x => x.Key == ConfigurationKeys.AgencyState)
            .WithMessage("AgencyState must be a two-letter US state or territory code, for example TX.");

        RuleFor(x => x.Value)
            .Must(v => int.TryParse(v?.Trim(), out var age) && age is >= ConfigurationKeys.MinAdultCriminalAge and <= ConfigurationKeys.MaxAdultCriminalAge)
            .When(x => x.Key == ConfigurationKeys.AdultCriminalAge)
            .WithMessage($"AdultCriminalAge must be a whole number of years between {ConfigurationKeys.MinAdultCriminalAge} and {ConfigurationKeys.MaxAdultCriminalAge}.");

        RuleFor(x => x.Value)
            .Must(v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= 200)
            .When(x => x.Key == ConfigurationKeys.CaseFilingDisclosureLaw)
            .WithMessage("CaseFilingDisclosureLaw must name the law, in at most 200 characters, for example \"Article 39.14, Code of Criminal Procedure\".");

        RuleFor(x => x.Value)
            .Must(v => int.TryParse(v, out var seconds) && seconds is >= 60 and <= 86_400)
            .When(x => x.Key is ConfigurationKeys.LockTimeoutSeconds or ConfigurationKeys.NarrativeLockTimeoutSeconds)
            .WithMessage("Lock timeouts must be a whole number of seconds between 60 and 86400.");

        RuleFor(x => x.Value)
            .Custom((v, context) =>
            {
                if (!LockTakeoverRoles.TryParse(v, out _, out var error))
                    context.AddFailure($"LockTakeoverRoles: {error}");
            })
            .When(x => x.Key == ConfigurationKeys.LockTakeoverRoles);

        RuleFor(x => x.Value)
            .Must(v => int.TryParse(v?.Trim(), out var minutes) && minutes is >= 0 and <= ConfigurationKeys.MaxIncidentDuplicateWindowMinutes)
            .When(x => x.Key == ConfigurationKeys.IncidentDuplicateWindowMinutes)
            .WithMessage($"IncidentDuplicateWindowMinutes must be a whole number of minutes between 0 (CFS number only) and {ConfigurationKeys.MaxIncidentDuplicateWindowMinutes}.");

        RuleFor(x => x.Value)
            .Must(v => CaseIntakeModes.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.CaseIntakeMode)
            .WithMessage($"CaseIntakeMode must be one of: {string.Join(", ", CaseIntakeModes.All)}.");

        RuleFor(x => x.Value)
            .Must(v => int.TryParse(v?.Trim(), out var days) && days is >= 1 and <= 365)
            .When(x => x.Key == ConfigurationKeys.CaseStalledAfterDays)
            .WithMessage("CaseStalledAfterDays must be a whole number of days between 1 and 365.");

        RuleFor(x => x.Value)
            .Must(v => int.TryParse(v?.Trim(), out var days) && days is >= 0 and <= 365)
            .When(x => x.Key == ConfigurationKeys.CaseSupplementIntervalDays)
            .WithMessage("CaseSupplementIntervalDays must be a whole number of days between 0 (off) and 365.");

        RuleFor(x => x.Value)
            .Custom((v, context) =>
            {
                if (!SolvabilityWeights.TryParse(v, out _, out var error))
                    context.AddFailure($"CaseSolvabilityWeights: {error}");
            })
            .When(x => x.Key == ConfigurationKeys.CaseSolvabilityWeights);

        RuleFor(x => x.Value)
            .Must(v => int.TryParse(v?.Trim(), out var score) && score is >= 0 and <= 1000)
            .When(x => x.Key == ConfigurationKeys.CaseSolvabilityThreshold)
            .WithMessage("CaseSolvabilityThreshold must be a whole number between 0 (off) and 1000.");

        RuleFor(x => x.Value)
            .Must(v => CaseClosureApprovalModes.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.CaseClosureApproval)
            .WithMessage($"CaseClosureApproval must be one of: {string.Join(", ", CaseClosureApprovalModes.All)}.");

        // Report approval (roadmap 1.1).
        RuleFor(x => x.Value)
            .Must(v => string.Equals(v?.Trim(), ReportApprovalTypes.None, StringComparison.OrdinalIgnoreCase)
                       || ReportApprovalTypes.Parse(v) is not null)
            .When(x => x.Key == ConfigurationKeys.ReportApprovalRequired)
            .WithMessage($"ReportApprovalRequired must be \"{ReportApprovalTypes.None}\" or a comma-separated list of: {string.Join(", ", ReportApprovalTypes.All)}.");

        RuleFor(x => x.Value)
            .Must(v => ReportApprovalModes.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.ReportApprovalMode)
            .WithMessage($"ReportApprovalMode must be one of: {string.Join(", ", ReportApprovalModes.All)}.");

        RuleFor(x => x.Value)
            .Must(v => ReportApprovalNibrsModes.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.ReportApprovalNibrsErrors)
            .WithMessage($"ReportApprovalNibrsErrors must be one of: {string.Join(", ", ReportApprovalNibrsModes.All)}.");

        RuleFor(x => x.Value)
            .Must(v => ReportAmendmentModes.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.ReportAmendmentMode)
            .WithMessage($"ReportAmendmentMode must be one of: {string.Join(", ", ReportAmendmentModes.All)}.");

        RuleFor(x => x.Value)
            .Must(v => CaseFilingChecklistModes.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.CaseFilingChecklistMode)
            .WithMessage($"CaseFilingChecklistMode must be one of: {string.Join(", ", CaseFilingChecklistModes.All)}.");

        RuleFor(x => x.Value)
            .Must(v => int.TryParse(v?.Trim(), out var days) && days is >= 0 and <= 30)
            .When(x => x.Key == ConfigurationKeys.CaseFilingInCustodyDays)
            .WithMessage("CaseFilingInCustodyDays must be a whole number of days between 0 (off) and 30.");

        RuleFor(x => x.Value)
            .Must(v => NameDuplicateIdentifierModes.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.NameDuplicateIdentifierMatch)
            .WithMessage($"NameDuplicateIdentifierMatch must be one of: {string.Join(", ", NameDuplicateIdentifierModes.All)}.");

        RuleFor(x => x.Value)
            .Must(v => NameDuplicateStrongMatchModes.All.Contains(v?.Trim()))
            .When(x => x.Key == ConfigurationKeys.NameDuplicateStrongMatch)
            .WithMessage($"NameDuplicateStrongMatch must be one of: {string.Join(", ", NameDuplicateStrongMatchModes.All)}.");

        RuleFor(x => x.Value)
            .Custom((v, context) =>
            {
                if (string.IsNullOrWhiteSpace(v))
                    context.AddFailure($"CitationIssueRequiredFields must list citation elements, or {CitationIssueRequirements.None}.");
                else if (!CitationIssueRequirements.TryParseOptional(v, out _, out var error))
                    context.AddFailure($"CitationIssueRequiredFields: {error}");
            })
            .When(x => x.Key == ConfigurationKeys.CitationIssueRequiredFields);

        RuleFor(x => x.Value)
            .Must(v => int.TryParse(v?.Trim(), out var days) && days is >= 0 and <= 60)
            .When(x => x.Key == ConfigurationKeys.CitationMinimumDaysToAppearance)
            .WithMessage("CitationMinimumDaysToAppearance must be a whole number of days between 0 and 60.");

        RuleFor(x => x.Value)
            .Must(v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= ConfigurationKeys.MaxCitationFineAlternativesNoticeLength)
            .When(x => x.Key == ConfigurationKeys.CitationFineAlternativesNotice)
            .WithMessage($"CitationFineAlternativesNotice is the notice printed on a citation about alternatives to paying the full fine and costs. " +
                         $"It is required by law, so it cannot be blank; delete the setting to use the default. At most {ConfigurationKeys.MaxCitationFineAlternativesNoticeLength} characters.");
        // The state's legal floor needs the agency's state, so SetAgencyConfigurationHandler checks it.

        RuleFor(x => x.Value)
            .Custom((v, context) =>
            {
                if (!IncidentReportRequirements.TryParse(v, out _, out var error))
                    context.AddFailure($"IncidentRequiredFields: {error}");
            })
            .When(x => x.Key == ConfigurationKeys.IncidentRequiredFields);

        // ---- Prints and exports (1.7) ----

        RuleFor(x => x.Value)
            .Must(v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= ConfigurationKeys.MaxPrintHeaderTextLength)
            .When(x => x.Key == ConfigurationKeys.PrintHeaderText)
            .WithMessage($"PrintHeaderText is the heading printed on every report, from 1 to {ConfigurationKeys.MaxPrintHeaderTextLength} characters. Delete the setting to print the agency's name.");

        RuleFor(x => x.Value)
            .Must(v => v is not null && v.Trim().Length <= ConfigurationKeys.MaxPrintMarkingLength)
            .When(x => x.Key == ConfigurationKeys.PrintMarking)
            .WithMessage($"PrintMarking is printed after \"{ConfigurationKeys.PrintInternalCopyLine}\" on every report, at most {ConfigurationKeys.MaxPrintMarkingLength} characters. Leave it blank to print only that line.");

        AddSectionsRule(ConfigurationKeys.IncidentPrintSections, PrintSections.Incident);
        AddSectionsRule(ConfigurationKeys.ArrestPrintSections, PrintSections.Arrest);
        AddSectionsRule(ConfigurationKeys.CasePrintSections, PrintSections.CaseReport);

        RuleFor(x => x.Value)
            .Must(v => int.TryParse(v?.Trim(), out var rows) && rows is >= ConfigurationKeys.MinExportMaxRows and <= ConfigurationKeys.MaxExportMaxRows)
            .When(x => x.Key == ConfigurationKeys.ExportMaxRows)
            .WithMessage($"ExportMaxRows must be a whole number of rows between {ConfigurationKeys.MinExportMaxRows:N0} and {ConfigurationKeys.MaxExportMaxRows:N0}.");
    }

    private void AddSectionsRule(string key, IReadOnlyList<string> allowed) =>
        RuleFor(x => x.Value)
            .Custom((v, context) =>
            {
                if (!PrintSections.TryParse(v, allowed, out _, out var error))
                    context.AddFailure($"{key}: {error}");
            })
            .When(x => x.Key == key);

    /// <summary>
    /// An IANA id, or a Windows id the handler can convert to one (the setting is stored as IANA only,
    /// decided in #196). A Windows zone with no IANA equivalent is refused.
    /// </summary>
    private static bool BeAKnownTimeZone(string? value) => AgencyTimeZone.TryGetIanaId(value, out _);
}

public sealed class DeleteAgencyConfigurationCommandValidator : AbstractValidator<DeleteAgencyConfigurationCommand>
{
    public DeleteAgencyConfigurationCommandValidator()
    {
        RuleFor(x => x.Key)
            .Must(key => !RequiredConfigurationKeys.All.Contains(key))
            .WithMessage(x => $"{x.Key} is a required setting and can't be deleted. Change its value instead.");
    }
}

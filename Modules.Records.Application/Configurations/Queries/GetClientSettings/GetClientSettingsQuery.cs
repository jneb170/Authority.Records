using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.Incidents;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Configurations.Queries.GetClientSettings;

/// <summary>
/// The settings a client needs to behave as the agency is configured: how to show and enter times, how long a
/// record lock lasts, which incident fields the agency requires, and the keyboard shortcuts. Each
/// is the agency's value when set and valid, otherwise its code default. Read by the React front end
/// (<c>GET /api/v1/agency/settings</c>); later modules add their client-facing settings here.
/// </summary>
/// <remarks>
/// Every value here is one the pages already read for any signed-in user, so it needs only
/// <see cref="Permissions.ConfigRead"/>, which every role holds by default. The agency and jurisdiction are the
/// caller's own (the tenant provider); nothing in the request can choose another.
/// </remarks>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetClientSettingsQuery : IRequest<ClientSettingsDto>;

/// <param name="AgencyId">The agency the caller acts in (through the API, the one their session works in: classic B0).</param>
/// <param name="AgencyName">That agency's name, or null when it cannot be read.</param>
/// <param name="TimeZoneId">The agency's IANA time zone, such as <c>America/Chicago</c>.</param>
/// <param name="State">The two-letter code of the state whose law the agency works under; empty when unknown.</param>
/// <param name="TimeDisplayFormat"><c>24h</c> or <c>12h</c>.</param>
/// <param name="AmbiguousLocalTime">How an entered time in the repeated hour is taken: <c>Ask</c>, <c>AssumeDaylight</c> or <c>AssumeStandard</c>.</param>
/// <param name="NonexistentLocalTime">How an entered time in the skipped hour is taken: <c>Reject</c> or <c>ShiftForward</c>.</param>
/// <param name="LockTimeoutSeconds">How long a record lock lasts without renewal.</param>
/// <param name="NarrativeLockTimeoutSeconds">How long a narrative lock lasts without renewal.</param>
/// <param name="IncidentRequiredFields">The incident fields the agency requires before a report opens or closes.</param>
/// <param name="Hotkeys">The keyboard shortcuts that apply to the caller: the agency's, its region's or the product's, or the caller's own where they set one (roadmaps 3.11 and 5.3).</param>
/// <param name="HasStateCitationForm">Whether the agency's state has its own printed citation form, and the fields only
/// that form has (in Texas, the Uniform Traffic Citation's docket and page number). From the state profile, so a
/// client never tests for a state's code.</param>
/// <param name="CitationMinimumWaivedOnEarlierHearingDemand">Whether a defendant who demands an earlier hearing waives the
/// minimum days between a citation and its court appearance (the state profile).</param>
/// <param name="CitationCorrectionReasonRequired">Whether a correction to an issued citation needs a reason (the
/// agency's <c>CitationCorrectionReason</c> setting); the save's validator refuses one without it either way.</param>
/// <param name="AttachmentFileKinds">The kinds of file the agency takes as attachments (roadmap 1.8, its
/// <c>AttachmentFileKinds</c> setting: <c>Image</c>, <c>Pdf</c>, <c>OfficeDocument</c>, <c>Text</c>, <c>Audio</c>), for the upload dialog's file picker; the upload's
/// validator judges the bytes either way.</param>
/// <param name="AttachmentMaxFileMegabytes">The largest file an upload may be, in megabytes: the smaller of the agency's
/// <c>AttachmentMaxFileMegabytes</c> and the host's <c>Attachments:MaxUploadMegabytes</c> (A6), so the dialog never offers a
/// size the route refuses. A demo account's own limit is smaller still, and its refusal says so.</param>
/// <param name="AttachmentTypeRequired">Whether an attachment needs a type (the agency's <c>AttachmentTypeRequired</c>
/// setting, on by default), so the upload dialog marks it required; the validator refuses one without it either way.</param>
/// <param name="EvidenceTagsPrePrinted">Whether an evidence intake takes the number on the agency's pre-numbered bag (its
/// <c>EvidenceTagSource</c> is <c>PrePrinted</c>, roadmap 1.11, D3), so the intake form asks for it; otherwise the next number is
/// generated and the form leaves the tag out. The intake refuses the wrong one either way.</param>
/// <param name="EvidenceSeizureBases">The seizure bases the agency's state records for a firearm or weapon taken into evidence
/// (the state profile, roadmap 1.11, D2; none outside Texas), so a client never tests for a state's code.</param>
/// <param name="EvidenceRecordsPawnshop">Whether the agency's state records if an item recorded as stolen or recovered came from a pawnshop
/// (the state profile, roadmap 1.11, D2).</param>
/// <param name="EvidenceTakesStateTerms">Whether the law of the agency's state asks for more when evidence is disposed of (the state profile,
/// roadmap 1.11, D18; for 30 days that of a state the agency left): only then does a request take <c>terms.state</c>.</param>
/// <param name="OrganizationRequiredFields">What a new organization must carry when the screen asks the server to check it
/// (<c>OrganizationRequiredFields</c> codes: Type, Premises, Phone; none when the agency requires none; roadmap 1.13, D18).</param>
/// <param name="ArrestNumberAsked">Whether an arrest is shown as lacking the state's tracking number (the agency has days to report an
/// arrest, <c>ArrestReportDays</c>: post-MVP item 5), so the arrests list offers that filter only then.</param>
/// <param name="ArrestLimitsSet">Whether the agency holds an arrest to any hours (<c>ArrestMagistrateHours</c>, a release limit or
/// <c>JuvenileProcessingHours</c>: post-MVP items 5 and 6), so the arrests list offers "Held past a limit" only then.</param>
/// <param name="ArrestMagistrateLimitSet">Whether one of them is the magistrate's (<c>ArrestMagistrateHours</c>), so the list offers
/// "Magistrate due" only then: an agency may set a release limit alone.</param>
/// <param name="JuvenileCustodyUnderAge">The age under which a person is a juvenile for what they did, where custody is asked about (the law's of the
/// agency's state, else the agency's own; post-MVP item 6, D2), so the new-arrest form offers a juvenile's answers. The arrest itself decides.</param>
/// <param name="IncidentReviewOn">Whether the agency reviews incident reports (<c>ReportApprovalRequired</c> includes Incident), which
/// a page that starts a report needs before the report exists: its button is "Save and submit" where they are reviewed and "Save and
/// open" where they are not (roadmap 4.13, entry by type, E23). A report's own review read says the same of a report on file.</param>
/// <param name="NibrsReportsCargoTheft">Whether the agency reports cargo theft (<c>NibrsReportsCargoTheft</c>), which a page that starts
/// a report needs before the report exists: only then may it fill in "not a cargo theft" for the officer to check (roadmap 4.13, entry
/// by type, E16). A report's own NIBRS read says the same of a report on file.</param>
/// <param name="AssignmentEndingNoticeDays">How many days ahead the personnel, person and role screens mark an assignment about to end
/// (roadmap 1.3R); 0 marks none.</param>
public sealed record ClientSettingsDto(
    Guid AgencyId,
    string? AgencyName,
    string TimeZoneId,
    string State,
    string TimeDisplayFormat,
    string AmbiguousLocalTime,
    string NonexistentLocalTime,
    int LockTimeoutSeconds,
    int NarrativeLockTimeoutSeconds,
    IReadOnlyList<string> IncidentRequiredFields,
    ClientHotkeysDto Hotkeys,
    bool HasStateCitationForm,
    bool CitationMinimumWaivedOnEarlierHearingDemand,
    bool CitationCorrectionReasonRequired,
    IReadOnlyList<string> AttachmentFileKinds,
    int AttachmentMaxFileMegabytes,
    bool AttachmentTypeRequired,
    bool EvidenceTagsPrePrinted,
    IReadOnlyList<string> EvidenceSeizureBases,
    bool EvidenceRecordsPawnshop,
    bool EvidenceTakesStateTerms,
    IReadOnlyList<string> OrganizationRequiredFields,
    bool ArrestNumberAsked,
    bool ArrestLimitsSet,
    bool ArrestMagistrateLimitSet,
    int JuvenileCustodyUnderAge,
    bool RecordsReviewOn,
    bool IncidentReviewOn,
    bool NibrsReportsCargoTheft,
    int AssignmentEndingNoticeDays);

/// <summary>Keyboard shortcuts as the browser names them, such as <c>Alt+N</c> or <c>F2</c>.</summary>
public sealed record ClientHotkeysDto(string New, string Modify, string Save, string Release)
{
    /// <summary>The shortcuts a jurisdiction gets until it sets its own.</summary>
    public static ClientHotkeysDto Default { get; } = new("Alt+N", "F2", "Alt+S", "Escape");
}

public sealed class GetClientSettingsHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IAgencyNameLookup agencyNames,
    ICurrentUserContext currentUser,
    IAgencyRolePermissions roles,
    IOptions<AttachmentUploadOptions> uploads)
    : IRequestHandler<GetClientSettingsQuery, ClientSettingsDto>
{
    public async Task<ClientSettingsDto> Handle(GetClientSettingsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenantProvider.GetAgencyId();
        // Each value as the settings catalog resolves it: the agency's when set and valid, as its reader takes it,
        // otherwise the recommended default (roadmap 1.26).
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var attachments = AttachmentSettings.From(settings);

        return new ClientSettingsDto(
            AgencyId: agencyId,
            AgencyName: agencyId == Guid.Empty ? null : await agencyNames.GetNameAsync(agencyId, cancellationToken),
            TimeZoneId: settings.Effective(ConfigurationKeys.TimeZoneId)!,
            State: settings.State.Code,
            TimeDisplayFormat: settings.Effective(ConfigurationKeys.TimeDisplayFormat)!,
            AmbiguousLocalTime: settings.Effective(ConfigurationKeys.AmbiguousLocalTime)!,
            NonexistentLocalTime: settings.Effective(ConfigurationKeys.NonexistentLocalTime)!,
            LockTimeoutSeconds: settings.EffectiveInt(ConfigurationKeys.LockTimeoutSeconds),
            NarrativeLockTimeoutSeconds: settings.EffectiveInt(ConfigurationKeys.NarrativeLockTimeoutSeconds),
            IncidentRequiredFields: IncidentReportRequirements.FromSetting(settings.Effective(ConfigurationKeys.IncidentRequiredFields), settings.State),
            // The ones that apply to the caller: the agency's, each replaced by the caller's own where they set one (roadmap 5.3).
            // The screen that changes them reads the two apart (GET /api/v1/me/settings).
            Hotkeys: await MyHotkeys.InUseAsync(db, tenantProvider, currentUser, roles, settings, cancellationToken),
            HasStateCitationForm: settings.State.HasTexasCitationForm,
            CitationMinimumWaivedOnEarlierHearingDemand: settings.State.CitationMinimumWaivedOnEarlierHearingDemand,
            CitationCorrectionReasonRequired: CitationCorrectionReasonModes.IsRequired(settings.Effective(ConfigurationKeys.CitationCorrectionReason)),
            AttachmentFileKinds: attachments.FileKinds,
            AttachmentMaxFileMegabytes: Math.Min(attachments.MaxFileMegabytes, uploads.Value.MaxUploadMegabytes),
            AttachmentTypeRequired: attachments.TypeRequired,
            EvidenceTagsPrePrinted: EvidenceTagSources.FromSetting(settings.Effective(ConfigurationKeys.EvidenceTagSource)) == EvidenceTagSources.PrePrinted,
            EvidenceSeizureBases: [.. settings.State.EvidenceSeizureBases.Select(b => b.ToString())],
            EvidenceRecordsPawnshop: settings.State.RecordsEvidencePawnshopFlag,
            EvidenceTakesStateTerms: settings.EvidenceDispositionLaws.Count > 0,
            OrganizationRequiredFields: OrganizationRequiredFields.FromSetting(settings.Effective(ConfigurationKeys.OrganizationRequiredFields)),
            ArrestNumberAsked: settings.Effective(ConfigurationKeys.ArrestReportDays) is not null,
            ArrestLimitsSet: ArrestsHeld.Limits(settings).HasAny || JuvenileCustody.Limits(settings).ProcessingHours is not null,
            ArrestMagistrateLimitSet: settings.Effective(ConfigurationKeys.ArrestMagistrateHours) is not null,
            JuvenileCustodyUnderAge: JuvenileCustody.UnderAge(settings),
            RecordsReviewOn: Incidents.RecordsChecks.RecordsReviewSetting.From(settings) is not null,
            IncidentReviewOn: ReportApprovalTypes.FromConfigValue(settings.Effective(ConfigurationKeys.ReportApprovalRequired))
                .Contains(ReportApprovalTypes.Incident),
            NibrsReportsCargoTheft: NibrsSettings.ReportsCargoTheft(settings.Effective(ConfigurationKeys.NibrsReportsCargoTheft)),
            AssignmentEndingNoticeDays: settings.EffectiveInt(ConfigurationKeys.AssignmentEndingNoticeDays));
    }
}

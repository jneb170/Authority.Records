using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.FamilyViolence;

/// <summary>
/// An incident's family violence section (post-MVP item 7, <c>Documents/specs/family-violence.md</c>), with the answers to choose from and
/// what follows from it. Null when the incident is not found; one nobody has answered for has empty fields.
/// </summary>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetFamilyViolenceQuery(Guid IncidentId) : IRequest<FamilyViolenceDto?>;

/// <summary>The section. It names nobody: a victim is the report's entry for the person, whose name the report's people give to whoever may see it.</summary>
/// <param name="Answer">Whether this is family violence, a code of <c>choices.answers</c>; null while nobody has said.</param>
/// <param name="Signaled">The report shows signs of family violence, so the section is put to the officer: a victim's relationship to an
/// offender, a charge that is family violence by its own statute, on the incident or on an arrest the reader may see, a charge marked as family
/// violence on such an arrest, or the state's indicator answered yes. It can be answered without one.</param>
/// <param name="EarlierViolence">Whether there was family violence between them before, as told or found; not a conviction.</param>
/// <param name="OrderRequestedBy">Who asked the magistrate for an emergency protective order.</param>
/// <param name="OrderMandatory">The section holds a fact that makes the order mandatory by the state's law: a deadly weapon, or serious
/// bodily injury. False where no such law is on file.</param>
/// <param name="FosterHome">Whether the address, or that of a person involved, is a foster home by the state's list.</param>
/// <param name="FosterHomeReportedAt">When the department that places the children was told.</param>
/// <param name="SuspectMilitary">Whether the suspect is in the state's military forces or on active duty.</param>
/// <param name="Victims">The victims listed, by the role they have on the report and its number.</param>
/// <param name="People">The people of the report who can be listed as a victim, those listed among them. Those listed alone for a reader who
/// may neither read the report's people nor save the section.</param>
/// <param name="Version">Names this section in a save; null while the incident has none.</param>
/// <param name="TimeZoneId">The zone the times are shown in, the incident's own: send it back as the save's entry zone.</param>
/// <param name="AsksByStateLaw">The foster home and the military are asked: the state's law asks them, or one is answered.</param>
/// <param name="AsksLethality">The agency records lethality assessments (setting FamilyViolenceLethality). One recorded before it was
/// switched off can be kept or cleared, and no other given.</param>
/// <param name="Points">What is still owed, and what follows from what is recorded. Nothing is refused for one.</param>
/// <param name="Law">The state's law beside each question, by the number it had on the day of the report; null where none is on file.</param>
public sealed record FamilyViolenceDto(
    string? Answer,
    bool Signaled,
    bool? ChildrenPresent,
    bool? DeadlyWeapon,
    string? EarlierViolence,
    string? OrderRequestedBy,
    bool OrderMandatory,
    bool? FosterHome,
    CustodyTimeDto? FosterHomeReportedAt,
    bool? SuspectMilitary,
    CustodyTimeDto? MilitaryNoticeAt,
    IReadOnlyList<FamilyViolenceVictimDto> Victims,
    IReadOnlyList<FamilyViolencePersonDto> People,
    Guid? Version,
    string TimeZoneId,
    bool AsksByStateLaw,
    bool AsksLethality,
    FamilyViolenceChoicesDto Choices,
    IReadOnlyList<FamilyViolencePointDto> Points,
    FamilyViolenceLawDto? Law);

/// <param name="InvolvementId">The person's entry on the incident, as the report's people give it (<c>involvementId</c>).</param>
/// <param name="RoleLabel">Their role on the report ("Victim"), with <paramref name="SequenceNumber"/>.</param>
/// <param name="NoticeGivenAt">When they were given the written notice.</param>
/// <param name="NoticeNotGiven">Why they were not, a code of <c>choices.noticeReasons</c>.</param>
public sealed record FamilyViolenceVictimDto(
    Guid InvolvementId,
    string? RoleLabel,
    int SequenceNumber,
    CustodyTimeDto? NoticeGivenAt,
    string? NoticeNotGiven,
    bool? BreathingImpeded,
    string? Injury,
    bool? InjuriesPhotographed,
    string? Lethality);

/// <param name="InvolvementId">The person's entry on the incident, as a victim is saved by.</param>
/// <param name="IsVictim">Their role on the report is victim, so a section begun now starts with them.</param>
public sealed record FamilyViolencePersonDto(Guid InvolvementId, string? RoleLabel, int SequenceNumber, bool IsVictim);

/// <summary>The answers each question takes, with what a screen calls them.</summary>
public sealed record FamilyViolenceChoicesDto(
    IReadOnlyList<CustodyChoiceDto> Answers,
    IReadOnlyList<CustodyChoiceDto> NoticeReasons,
    IReadOnlyList<CustodyChoiceDto> Injuries,
    IReadOnlyList<CustodyChoiceDto> EarlierViolence,
    IReadOnlyList<CustodyChoiceDto> OrderRequesters,
    IReadOnlyList<CustodyChoiceDto> LethalityResults);

/// <param name="Code"><c>answer</c>, <c>victims</c>, <c>notice</c>, <c>unlisted</c>, <c>relationship</c>, <c>breathing</c>,
/// <c>emergency-order</c>, <c>photos</c>, <c>lethality</c>, <c>foster-home</c> or <c>military-notice</c>.</param>
/// <param name="State"><c>missing</c>, <c>due</c>, <c>past</c> or <c>note</c>.</param>
/// <param name="InvolvementId">The victim it is about; null for the section.</param>
/// <param name="DueAt">When it is to be done by, where the law gives hours.</param>
public sealed record FamilyViolencePointDto(string Code, string State, string Text, string? Law, Guid? InvolvementId, CustodyTimeDto? DueAt);

/// <param name="Notice">The written notice to an adult victim.</param>
/// <param name="Report">The written report.</param>
/// <param name="FosterHome">The report to the Department of Family and Protective Services.</param>
/// <param name="Military">The notice to the military.</param>
/// <param name="EmergencyOrder">When a magistrate must issue an order for emergency protection.</param>
/// <param name="Breathing">Impeding breath or circulation.</param>
public sealed record FamilyViolenceLawDto(string Notice, string Report, string FosterHome, string Military, string EmergencyOrder, string Breathing)
{
    internal static FamilyViolenceLawDto? Of(FamilyViolenceLaw? law) =>
        law is null ? null : new(law.Notice, law.Report, law.FosterHome, law.Military, law.EmergencyOrder, law.Breathing);
}

/// <summary>
/// What the family violence section asks on a report that is not saved yet (roadmap 4.13, entry by type, E15): the choices of each question,
/// and what the agency's settings and its state's law add. It answers nothing and says of nobody whether it is owed.
/// </summary>
[ScopeCheckedInHandler("Names no record: it says what the agency's own section asks before there is a report.")]
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Reference)]
public sealed record GetFamilyViolenceForEntryQuery : IRequest<FamilyViolenceForEntryDto>;

/// <param name="TimeZoneId">The agency's zone, which the times are typed in: send it back as the section's entry zone.</param>
/// <param name="AsksByStateLaw">The foster home and the military are asked, because the state's law asks them.</param>
/// <param name="AsksLethality">The agency records lethality assessments (setting FamilyViolenceLethality).</param>
/// <param name="SignRelationships">The relationships of a victim to an offender (data element 35) that put the section to the officer, by the
/// same rule as a saved report's <c>signaled</c>.</param>
/// <param name="Law">The state's law beside each question, by the number it has today; null where none is on file.</param>
/// <param name="AssaultMilitaryLaw">The state's law that has every assault report say whether the suspect is in the military, which only this
/// section has a field for; null where none is on file.</param>
public sealed record FamilyViolenceForEntryDto(
    string TimeZoneId,
    bool AsksByStateLaw,
    bool AsksLethality,
    FamilyViolenceChoicesDto Choices,
    IReadOnlyList<string> SignRelationships,
    FamilyViolenceLawDto? Law,
    string? AssaultMilitaryLaw);

/// <summary>
/// Saves an incident's family violence section, all of it: a part left out is cleared, and no answer clears the whole section. It is part of
/// what the report says, so it is saved under the incident's lock and lifecycle rules, its amendment and its review freeze.
/// </summary>
/// <param name="ExpectedVersion">The version the section was read with; null when the incident had none.</param>
/// <param name="Section">Never kept in the audit log: it says whether the incident is family violence, and what was done to a victim.</param>
/// <param name="EntryTimeZoneId">The zone the times were typed in, as the read gave it; the incident's own when left out.</param>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SaveFamilyViolenceCommand(
    Guid IncidentId,
    Guid? ExpectedVersion,
    [property: AuditRedact(AuditMask.Omit)] FamilyViolenceInput Section,
    string? EntryTimeZoneId = null) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <param name="Victims">Every victim; one left out is taken off the section.</param>
public sealed record FamilyViolenceInput(
    string? Answer = null,
    bool? ChildrenPresent = null,
    bool? DeadlyWeapon = null,
    string? EarlierViolence = null,
    string? OrderRequestedBy = null,
    bool? FosterHome = null,
    CustodyTime? FosterHomeReportedAt = null,
    bool? SuspectMilitary = null,
    CustodyTime? MilitaryNoticeAt = null,
    IReadOnlyList<FamilyViolenceVictimInput>? Victims = null);

/// <param name="InvolvementId">The entry of a person on this incident, in any role but a suspect's or an arrestee's.</param>
public sealed record FamilyViolenceVictimInput(
    Guid InvolvementId,
    CustodyTime? NoticeGivenAt = null,
    string? NoticeNotGiven = null,
    bool? BreathingImpeded = null,
    string? Injury = null,
    bool? InjuriesPhotographed = null,
    string? Lethality = null);

public sealed class SaveFamilyViolenceValidator : AbstractValidator<SaveFamilyViolenceCommand>
{
    public SaveFamilyViolenceValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty().WithMessage("Incident is required.");
        RuleFor(x => x.EntryTimeZoneId).Must(EntryTimeZone.IsValid).WithMessage(EntryTimeZone.InvalidMessage);
        RuleFor(x => x.Section).NotNull().WithMessage("Send the section.");
        // A client that leaves the list out means none; refused here rather than read as taking every victim off.
        RuleFor(x => x.Section.Victims).NotNull().When(x => x.Section is not null)
            .OverridePropertyName(nameof(FamilyViolenceInput.Victims)).WithMessage("Send the victims as a list, empty for none.");
        RuleForEach(x => x.Section.Victims).NotNull().When(x => x.Section?.Victims is not null)
            .OverridePropertyName(nameof(FamilyViolenceInput.Victims)).WithMessage("Each victim needs the person's entry on the report.");
        // What each answer takes, and the order of the times, are the section's own rules (FamilyViolenceEntry.Problems), refused by field.
    }
}

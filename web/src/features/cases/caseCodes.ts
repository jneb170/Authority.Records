// The fixed code lists of cases, mirrored from the domain until the API offers them (Documents/specs/web-cases.md,
// decision 4 and API gap 1). Each list names its C# source; keep them in step, and delete this file once
// GET /api/v1/cases/choices (or labels on the DTOs) is on master. An unknown code is shown as itself, never hidden.
// Lists the API already labels (a filing's status, custody, method, checklist answers; a screening decline reason; an
// approval request's disposition and exceptional clearance) are read from the DTO, not from here.

export interface CodeLabel {
  code: string;
  label: string;
}

/** CaseStatus and CaseStatuses.Label (Modules.Records.Domain/Common/CaseStatus.cs). */
export const caseStatuses: readonly CodeLabel[] = [
  { code: 'Unassigned', label: 'Unassigned' },
  { code: 'Active', label: 'Active' },
  { code: 'PendingLab', label: 'Pending: lab' },
  { code: 'PendingWarrant', label: 'Pending: warrant' },
  { code: 'PendingProsecution', label: 'Pending: prosecution' },
  { code: 'Suspended', label: 'Suspended' },
  { code: 'Closed', label: 'Closed' },
];

/** CaseStatuses.Working: the statuses a worked case moves between (ChangeCaseStatusCommand). */
export const workingStatuses = ['Active', 'PendingLab', 'PendingWarrant', 'PendingProsecution'] as const;

/** CaseDispositions.Suspension (Modules.Records.Domain/Common/CaseDispositions.cs). */
export const suspensionReasons: readonly CodeLabel[] = [
  { code: 'LeadsExhausted', label: 'Leads exhausted' },
  { code: 'SuspectUnidentified', label: 'Suspect unidentified' },
  { code: 'VictimUncooperative', label: 'Victim uncooperative' },
  { code: 'VictimUnreachable', label: 'Victim cannot be reached' },
];

/** CaseDispositions.Closing. */
export const closingDispositions: readonly CodeLabel[] = [
  { code: 'ClearedByArrest', label: 'Cleared by arrest' },
  { code: 'ClearedExceptionally', label: 'Cleared by exceptional means' },
  { code: 'Unfounded', label: 'Unfounded' },
  { code: 'ProsecutionDeclined', label: 'Prosecution declined' },
  { code: 'ReferredToOtherAgency', label: 'Referred to another agency' },
  { code: 'NonCriminal', label: 'Non-criminal or civil matter' },
  { code: 'HandledByPatrol', label: 'Handled by patrol, no follow-up needed' },
  { code: 'ClosedAtIntake', label: 'Closed at intake, not assigned' },
];

export interface SolvabilityFactor extends CodeLabel {
  hint: string;
}

/** SolvabilityFactors.All, in form order (Modules.Records.Domain/Common/SolvabilityFactors.cs). */
export const solvabilityFactors: readonly SolvabilityFactor[] = [
  { code: 'WitnessExists', label: 'A witness to the offense', hint: 'Someone other than the victim saw or heard it.' },
  {
    code: 'SuspectNamed',
    label: 'Suspect named',
    hint: 'The victim or a witness knows who did it, or the suspect was arrested or cited.',
  },
  {
    code: 'SuspectLocated',
    label: 'Suspect can be located',
    hint: 'An address, workplace or place the suspect is known to be.',
  },
  {
    code: 'SuspectDescribed',
    label: 'Suspect can be described',
    hint: 'Enough description (sex, race, age, build, clothing, marks) to look for someone.',
  },
  {
    code: 'SuspectIdentifiable',
    label: 'Suspect could be identified',
    hint: 'The victim or a witness would recognise the suspect again.',
  },
  {
    code: 'SuspectVehicle',
    label: 'Suspect vehicle identified',
    hint: 'A plate, or a description specific enough to find the vehicle.',
  },
  {
    code: 'TraceableProperty',
    label: 'Stolen property is traceable',
    hint: 'Serial numbers, owner-applied numbers or unique marks.',
  },
  {
    code: 'ModusOperandi',
    label: 'Significant method of operation',
    hint: 'A method distinctive enough to link this to other offenses.',
  },
  {
    code: 'PhysicalEvidence',
    label: 'Significant physical evidence',
    hint: 'Prints, DNA, video or other evidence collected or available.',
  },
  {
    code: 'LimitedOpportunity',
    label: 'Limited number of possible offenders',
    hint: 'Only a few people had the access or opportunity.',
  },
];

const labelIn = (list: readonly CodeLabel[], code: string | null | undefined) =>
  code ? (list.find((x) => x.code === code)?.label ?? code) : '';

/** A status's label ("Pending: lab"); an unknown one as it came. */
export const statusLabel = (code: string) => labelIn(caseStatuses, code);

/** A disposition's or suspension reason's label (CaseDispositions.Label); an unknown one as it came. */
export const dispositionLabel = (code: string | null | undefined) =>
  labelIn([...suspensionReasons, ...closingDispositions], code);

/** A solvability factor's label (SolvabilityFactors.Label); an unknown one as it came. */
export const factorLabel = (code: string) => labelIn(solvabilityFactors, code);

/** The statuses in which a case is still open (CaseStatuses.IsOpen). */
export const isOpenStatus = (status: string) => status !== 'Suspended' && status !== 'Closed';

/** "under a day", "1 day", "12 days" (CasePanel.AgeText). */
export function ageText(days: number): string {
  if (days <= 0) return 'under a day';
  return days === 1 ? '1 day' : `${days} days`;
}

/** CaseScreening.DeclineReasons (Modules.Records.Domain/Common/SolvabilityFactors.cs): why a case is screened out. */
export const screeningDeclineReasons: readonly CodeLabel[] = [
  { code: 'NoSolvabilityFactors', label: 'No workable solvability factors' },
  { code: 'VictimDeclines', label: 'Victim declines prosecution' },
  { code: 'NonCriminal', label: 'Civil or non-criminal matter' },
  { code: 'HandledByPatrol', label: 'Handled by patrol, no follow-up needed' },
  { code: 'ReferredToOtherAgency', label: 'Referred to another agency' },
];

/** CaseScreening.VictimNotificationMethods: how the victim was told a case is not being assigned. */
export const victimNotificationMethods: readonly CodeLabel[] = [
  { code: 'Letter', label: 'Letter' },
  { code: 'Phone', label: 'Phone call' },
  { code: 'Email', label: 'Email' },
  { code: 'InPerson', label: 'In person' },
];

/** CaseDispositions.ClearedExceptionally: the one disposition that also clears the incident in NIBRS (DE 4 and DE 5). */
export const clearedExceptionally = 'ClearedExceptionally';

/** CaseDispositions.ProsecutionDeclined, which closes the case without clearing the incident. */
export const prosecutionDeclined = 'ProsecutionDeclined';

/**
 * The dispositions the Close step offers (the classic close form, CaseClosureChoices.For): not "closed at intake",
 * which only screening sets; "cleared by exceptional means" only where `offersClearance` says so
 * (caseActions.offersExceptionalClearance: who may clear the incident or ask for it, on an incident whose clearance may
 * still change); "cleared by arrest" only once an arrest is linked to the incident, as far as the reader can tell (null
 * when they cannot read arrests: then it is not offered, and the server would refuse it anyway without one).
 */
export function closeChoices(
  incidentHasLinkedArrest: boolean | null | undefined,
  offersClearance = false,
): CodeLabel[] {
  return closingDispositions.filter(
    (d) =>
      d.code !== 'ClosedAtIntake' &&
      (d.code !== clearedExceptionally || offersClearance) &&
      (d.code !== 'ClearedByArrest' || incidentHasLinkedArrest === true),
  );
}

/** CaseFilings.CustodyStatuses (Modules.Records.Domain/Common/CaseFilings.cs). */
export const custodyStatuses: readonly CodeLabel[] = [
  { code: 'InCustody', label: 'In custody' },
  { code: 'OnBond', label: 'Released on bond' },
  { code: 'AtLargeWarrant', label: 'At large, warrant issued' },
  { code: 'AtLargeNoWarrant', label: 'At large, no warrant' },
];

/** CaseFilings.Methods: how a filing was sent. */
export const filingMethods: readonly CodeLabel[] = [
  { code: 'Portal', label: "Prosecutor's intake portal" },
  { code: 'Email', label: 'Email' },
  { code: 'HandDelivery', label: 'Hand delivery' },
  { code: 'Other', label: 'Other' },
];

/** CaseFilings.Decisions, as the classic decision form words them. */
export const filingDecisions: readonly CodeLabel[] = [
  { code: 'Accepted', label: 'Accepted' },
  { code: 'Returned', label: 'Returned for more work' },
  { code: 'Declined', label: 'Declined' },
];

/** CaseFilings.DeclineReasons: why a prosecutor declined. */
export const filingDeclineReasons: readonly CodeLabel[] = [
  { code: 'InsufficientEvidence', label: 'Insufficient evidence' },
  { code: 'VictimDeclines', label: 'Victim does not want to prosecute' },
  { code: 'WitnessUnavailable', label: 'Witness unavailable or uncooperative' },
  { code: 'SearchOrSeizure', label: 'Problem with a search or seizure' },
  { code: 'StatementIssue', label: 'Problem with a statement or identification' },
  { code: 'InterestOfJustice', label: 'In the interest of justice' },
  { code: 'OtherJurisdiction', label: 'Belongs to another jurisdiction or court' },
  { code: 'Other', label: 'Other' },
];

/** CaseFilings.ChecklistAnswers: an item of the packet checklist. */
export const checklistAnswers: readonly CodeLabel[] = [
  { code: 'Included', label: 'Included' },
  { code: 'Pending', label: 'Pending, to follow' },
  { code: 'NotApplicable', label: 'Not applicable' },
  { code: 'Missing', label: 'Not answered' },
];

/** CaseFiling's limits (Modules.Records.Domain/Entities/CaseFiling.cs). */
export const filingLimits = {
  caseNumber: 50,
  note: 1000,
  charges: 25,
  counts: 99,
  checklistNote: 300,
} as const;
